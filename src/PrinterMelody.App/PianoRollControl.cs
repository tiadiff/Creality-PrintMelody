using System.Drawing.Drawing2D;
using PrinterMelody.Core;

namespace PrinterMelody.App;

public enum ScaleType
{
    Off,
    Major,
    Minor,
    PentatonicMajor,
    PentatonicMinor
}

/// <summary>
/// Studio-grade monophonic Piano Roll DAW control tailored for 3D printer PWM buzzers.
/// Features: draggable scrollbars, multi-select marquee, undo/redo, copy/paste/duplicate,
/// scale guide highlighting, step-recording, piezo sweet-spot marker, fit-to-view, reverse, stretch, and live Hz/period readout.
/// </summary>
internal sealed class PianoRollControl : Control
{
    public sealed class RollNote
    {
        public int Midi { get; set; }
        public double StartBeat { get; set; }
        public double DurationBeats { get; set; }

        public double EndBeat => StartBeat + DurationBeats;
        public string Name => Melody.NoteNames[Midi % 12];
        public int Octave => (Midi / 12) - 1;
        public string Label => $"{Name}{Octave}";

        public RollNote Clone() => new() { Midi = Midi, StartBeat = StartBeat, DurationBeats = DurationBeats };
    }

    private const int MinMidi = 60; // C4
    private const int MaxMidi = 96; // C7
    private const int PitchCount = MaxMidi - MinMidi + 1;

    private const int SweetSpotMinMidi = 72; // C5
    private const int SweetSpotMaxMidi = 84; // C6

    private const int KeyWidth = 64;
    private const int RulerHeight = 28;
    private const int ScrollBarSize = 11;
    private const int ResizeHandlePx = 8;

    private readonly int _rowHeight = 19;
    private double _beatWidth = 62.0;
    private double _snapBeats = 0.5;
    private int _totalBeats = 24;
    private int _bpm = 150;

    private int _scrollX;
    private int _scrollY;

    private ScaleType _scaleType = ScaleType.Off;
    private int _scaleRoot; // 0 = C ... 11 = B

    private readonly List<RollNote> _notes = new();
    private readonly List<RollNote> _selected = new();
    private readonly List<RollNote> _clipboard = new();
    private readonly Stack<List<RollNote>> _undoStack = new();
    private readonly Stack<List<RollNote>> _redoStack = new();

    private double _playheadBeat = -1;
    private double _stepCursorBeat;
    private int _pressedKeyMidi = -1;
    private int _hoverMidi = -1;
    private double _hoverBeat = -1;
    private bool _stepRecordEnabled;

    private enum DragMode { None, Move, Resize, KeyPress, RulerScrub, Marquee, Pan, ScrollH, ScrollV }
    private DragMode _dragMode = DragMode.None;
    private RollNote? _dragNote;
    private double _dragStartOffsetBeats;
    private int _dragOriginMidi;
    private double _dragOriginStart;
    private Dictionary<RollNote, (int Midi, double Start)>? _dragGroupOrigins;
    private int _dragLastAuditionMidi = -1;
    private List<RollNote>? _dragSnapshot;
    private Point _panStartMouse;
    private int _panStartScrollX;
    private int _panStartScrollY;
    private Point _marqueeStart;
    private Rectangle _marqueeRect;
    private int _scrollDragOffset;

    public event Action? NotesChanged;
    public event Action<string, int>? NoteAudition;
    public event Action<string>? HoverInfoChanged;
    public event Action<double>? PlayheadSeek;

    public double SnapBeats
    {
        get => _snapBeats;
        set { _snapBeats = Math.Clamp(value, 0.25, 2.0); Invalidate(); }
    }

    public int Bpm
    {
        get => _bpm;
        set { _bpm = Math.Clamp(value, 30, 300); Invalidate(); }
    }

    public ScaleType ScaleType
    {
        get => _scaleType;
        set { _scaleType = value; Invalidate(); }
    }

    public int ScaleRoot
    {
        get => _scaleRoot;
        set { _scaleRoot = ((value % 12) + 12) % 12; Invalidate(); }
    }

    public bool StepRecordEnabled
    {
        get => _stepRecordEnabled;
        set
        {
            _stepRecordEnabled = value;
            if (value)
                _stepCursorBeat = _notes.Count > 0 ? _notes.Max(n => n.EndBeat) : 0;
            Invalidate();
        }
    }

    public int NoteCount => _notes.Count;
    public double TotalBeats => _notes.Count > 0 ? _notes.Max(n => n.EndBeat) : 0;
    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;
    public bool HasSelection => _selected.Count > 0;

    public double PlayheadBeat
    {
        get => _playheadBeat;
        set
        {
            if (Math.Abs(_playheadBeat - value) < 0.001) return;
            _playheadBeat = value;
            if (value >= 0)
            {
                int viewW = GridViewport.Width;
                int px = (int)(value * _beatWidth);
                if (px > _scrollX + viewW - 48)
                    _scrollX = Math.Max(0, px - 90);
                else if (px < _scrollX)
                    _scrollX = Math.Max(0, px - 24);
                ClampScroll();
            }
            Invalidate();
        }
    }

    public PianoRollControl()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.Selectable,
            true);

        BackColor = Theme.BgCanvas;
        TabStop = true;
        _scrollY = Math.Max(0, (MaxMidi - 83) * _rowHeight);
    }

    private Rectangle GridViewport => new(
        KeyWidth,
        RulerHeight,
        Math.Max(1, Width - KeyWidth - ScrollBarSize),
        Math.Max(1, Height - RulerHeight - ScrollBarSize));

    private Rectangle HScrollTrack => new(KeyWidth, Height - ScrollBarSize, Math.Max(1, Width - KeyWidth - ScrollBarSize), ScrollBarSize);
    private Rectangle VScrollTrack => new(Width - ScrollBarSize, RulerHeight, ScrollBarSize, Math.Max(1, Height - RulerHeight - ScrollBarSize));

    private int ContentWidth => (int)Math.Ceiling(_totalBeats * _beatWidth);
    private int ContentHeight => PitchCount * _rowHeight;

    private Rectangle HScrollThumb()
    {
        var track = HScrollTrack;
        if (ContentWidth <= track.Width) return Rectangle.Empty;
        double ratio = track.Width / (double)ContentWidth;
        int w = Math.Max(30, (int)(track.Width * ratio));
        int x = track.Left + (int)((_scrollX / (double)(ContentWidth - track.Width)) * (track.Width - w));
        return new Rectangle(x, track.Top + 2, w, ScrollBarSize - 4);
    }

    private Rectangle VScrollThumb()
    {
        var track = VScrollTrack;
        if (ContentHeight <= track.Height) return Rectangle.Empty;
        double ratio = track.Height / (double)ContentHeight;
        int h = Math.Max(30, (int)(track.Height * ratio));
        int y = track.Top + (int)((_scrollY / (double)(ContentHeight - track.Height)) * (track.Height - h));
        return new Rectangle(track.Left + 2, y, ScrollBarSize - 4, h);
    }

    private static bool IsBlackKey(int midi) => (midi % 12) is 1 or 3 or 6 or 8 or 10;

    private bool IsInScale(int midi)
    {
        if (_scaleType == ScaleType.Off) return true;
        int interval = ((midi % 12) - _scaleRoot + 12) % 12;
        return _scaleType switch
        {
            ScaleType.Major => interval is 0 or 2 or 4 or 5 or 7 or 9 or 11,
            ScaleType.Minor => interval is 0 or 2 or 3 or 5 or 7 or 8 or 10,
            ScaleType.PentatonicMajor => interval is 0 or 2 or 4 or 7 or 9,
            ScaleType.PentatonicMinor => interval is 0 or 3 or 5 or 7 or 10,
            _ => true,
        };
    }

    private void PushUndo()
    {
        _undoStack.Push(_notes.Select(n => n.Clone()).ToList());
        _redoStack.Clear();
        if (_undoStack.Count > 80)
        {
            var kept = _undoStack.Take(65).Reverse().ToList();
            _undoStack.Clear();
            foreach (var s in kept) _undoStack.Push(s);
        }
    }

    public void Undo()
    {
        if (_undoStack.Count == 0) return;
        _redoStack.Push(_notes.Select(n => n.Clone()).ToList());
        _notes.Clear();
        _notes.AddRange(_undoStack.Pop());
        _selected.Clear();
        EnsureGridCapacity();
        Invalidate();
        NotesChanged?.Invoke();
    }

    public void Redo()
    {
        if (_redoStack.Count == 0) return;
        _undoStack.Push(_notes.Select(n => n.Clone()).ToList());
        _notes.Clear();
        _notes.AddRange(_redoStack.Pop());
        _selected.Clear();
        EnsureGridCapacity();
        Invalidate();
        NotesChanged?.Invoke();
    }

    public void SelectAll()
    {
        _selected.Clear();
        _selected.AddRange(_notes);
        Invalidate();
    }

    public void CopySelected()
    {
        if (_selected.Count == 0) return;
        double minStart = _selected.Min(n => n.StartBeat);
        _clipboard.Clear();
        foreach (var n in _selected.OrderBy(n => n.StartBeat))
        {
            _clipboard.Add(new RollNote
            {
                Midi = n.Midi,
                StartBeat = n.StartBeat - minStart,
                DurationBeats = n.DurationBeats,
            });
        }
    }

    public void PasteAtEnd()
    {
        if (_clipboard.Count == 0) return;
        PushUndo();
        double anchor = _selected.Count > 0 ? _selected.Max(n => n.EndBeat) : (_notes.Count > 0 ? _notes.Max(n => n.EndBeat) : 0);
        _selected.Clear();
        foreach (var c in _clipboard)
        {
            var added = new RollNote
            {
                Midi = c.Midi,
                StartBeat = anchor + c.StartBeat,
                DurationBeats = c.DurationBeats,
            };
            _notes.Add(added);
            EnforceMonophonic(added);
            _selected.Add(added);
        }
        EnsureGridCapacity();
        Invalidate();
        NotesChanged?.Invoke();
    }

    public void DuplicateSelected()
    {
        if (_selected.Count == 0) return;
        CopySelected();
        PasteAtEnd();
    }

    public void DeleteSelected()
    {
        if (_selected.Count == 0) return;
        PushUndo();
        foreach (var n in _selected)
            _notes.Remove(n);
        _selected.Clear();
        Invalidate();
        NotesChanged?.Invoke();
    }

    public void ClearAll()
    {
        if (_notes.Count == 0) return;
        PushUndo();
        _notes.Clear();
        _selected.Clear();
        _scrollX = 0;
        _stepCursorBeat = 0;
        Invalidate();
        NotesChanged?.Invoke();
    }

    public void Transpose(int semitones, bool selectedOnly)
    {
        var targets = selectedOnly && _selected.Count > 0 ? _selected.ToArray() : _notes.ToArray();
        if (targets.Length == 0) return;

        PushUndo();
        foreach (var n in targets)
            n.Midi = Math.Clamp(n.Midi + semitones, MinMidi, MaxMidi);

        if (targets.Length == 1)
            NoteAudition?.Invoke(targets[0].Name, targets[0].Octave);

        Invalidate();
        NotesChanged?.Invoke();
    }

    public void NudgeSelected(double deltaBeats)
    {
        if (_selected.Count == 0) return;
        PushUndo();
        foreach (var n in _selected)
            n.StartBeat = Math.Max(0, n.StartBeat + deltaBeats);
        foreach (var n in _selected.ToList())
            EnforceMonophonic(n);
        EnsureGridCapacity();
        Invalidate();
        NotesChanged?.Invoke();
    }

    public void ReverseMelody()
    {
        if (_notes.Count < 2) return;
        PushUndo();
        double maxEnd = _notes.Max(n => n.EndBeat);
        foreach (var n in _notes)
            n.StartBeat = Math.Max(0, maxEnd - n.EndBeat);
        Invalidate();
        NotesChanged?.Invoke();
    }

    public void StretchMelody(double factor)
    {
        if (_notes.Count == 0) return;
        PushUndo();
        foreach (var n in _notes)
        {
            n.StartBeat = Math.Max(0, Math.Round((n.StartBeat * factor) / 0.25) * 0.25);
            n.DurationBeats = Math.Max(0.25, Math.Round((n.DurationBeats * factor) / 0.25) * 0.25);
        }
        foreach (var n in _notes.OrderBy(x => x.StartBeat).ToList())
            EnforceMonophonic(n);
        EnsureGridCapacity();
        FitToMelody();
        NotesChanged?.Invoke();
    }

    public void InsertStepNote(int midi)
    {
        midi = Math.Clamp(midi, MinMidi, MaxMidi);
        NoteAudition?.Invoke(Melody.NoteNames[midi % 12], (midi / 12) - 1);
        if (!_stepRecordEnabled) return;

        PushUndo();
        var note = new RollNote
        {
            Midi = midi,
            StartBeat = _stepCursorBeat,
            DurationBeats = _snapBeats,
        };
        _notes.Add(note);
        EnforceMonophonic(note);
        _selected.Clear();
        _selected.Add(note);
        _stepCursorBeat += _snapBeats;
        EnsureGridCapacity();

        int viewW = GridViewport.Width;
        int px = (int)(_stepCursorBeat * _beatWidth);
        if (px > _scrollX + viewW - 60)
            _scrollX = Math.Max(0, px - viewW + 120);
        ClampScroll();

        Invalidate();
        NotesChanged?.Invoke();
    }

    public void InsertStepRest()
    {
        if (!_stepRecordEnabled) return;
        _stepCursorBeat += _snapBeats;
        EnsureGridCapacity();
        Invalidate();
    }

    public void FitToMelody()
    {
        var vp = GridViewport;
        if (_notes.Count == 0)
        {
            _beatWidth = 62.0;
            _scrollX = 0;
            _scrollY = Math.Max(0, (MaxMidi - 83) * _rowHeight);
            ClampScroll();
            Invalidate();
            return;
        }

        double maxEnd = Math.Max(4.0, _notes.Max(n => n.EndBeat) + 1.0);
        _beatWidth = Math.Clamp((vp.Width - 20) / maxEnd, 24.0, 110.0);
        _scrollX = 0;

        double avgMidi = _notes.Average(n => n.Midi);
        int targetRow = MaxMidi - (int)Math.Round(avgMidi);
        _scrollY = Math.Max(0, (targetRow * _rowHeight) - (vp.Height / 2));

        EnsureGridCapacity();
        ClampScroll();
        Invalidate();
    }

    public void LoadFromMelody(Melody melody)
    {
        _notes.Clear();
        _selected.Clear();
        _undoStack.Clear();
        _redoStack.Clear();
        _bpm = Math.Clamp(melody.Bpm, 30, 300);

        double cursor = 0;
        foreach (var n in melody.Notes)
        {
            double dur = Math.Max(0.25, n.Beats);
            if (!n.IsRest)
            {
                int semitone = Array.IndexOf(Melody.NoteNames, n.Name.ToUpperInvariant());
                if (semitone >= 0)
                {
                    int midi = Math.Clamp(12 * (n.Octave + 1) + semitone, MinMidi, MaxMidi);
                    _notes.Add(new RollNote { Midi = midi, StartBeat = cursor, DurationBeats = dur });
                }
            }
            cursor += dur;
        }

        _stepCursorBeat = cursor;
        EnsureGridCapacity();
        FitToMelody();
        NotesChanged?.Invoke();
    }

    public Melody ExportToMelody(int bpm)
    {
        var melody = new Melody { Bpm = bpm };
        var ordered = _notes.OrderBy(n => n.StartBeat).ToList();
        double cursor = 0;

        foreach (var n in ordered)
        {
            double start = Math.Max(0, n.StartBeat);
            double end = Math.Max(start + 0.25, n.EndBeat);
            if (start < cursor)
            {
                start = cursor;
                if (end <= start) continue;
            }

            double gap = start - cursor;
            if (gap >= 0.05)
                melody.Notes.Add(new Note("R", 0, Math.Round(gap, 4)));

            melody.Notes.Add(new Note(n.Name, n.Octave, Math.Round(end - start, 4)));
            cursor = end;
        }

        return melody;
    }

    public void EnsureGridCapacity()
    {
        double maxEnd = Math.Max(TotalBeats, _stepCursorBeat);
        int needed = Math.Max(16, (int)Math.Ceiling((maxEnd + 8) / 4.0) * 4);
        _totalBeats = needed;
        ClampScroll();
    }

    private void EnforceMonophonic(RollNote active)
    {
        for (int i = _notes.Count - 1; i >= 0; i--)
        {
            var other = _notes[i];
            if (ReferenceEquals(other, active)) continue;
            if (other.EndBeat <= active.StartBeat + 0.001 || other.StartBeat >= active.EndBeat - 0.001)
                continue;

            if (other.StartBeat >= active.StartBeat - 0.001 && other.EndBeat <= active.EndBeat + 0.001)
            {
                _notes.RemoveAt(i);
                _selected.Remove(other);
            }
            else if (other.StartBeat < active.StartBeat && other.EndBeat > active.StartBeat)
            {
                other.DurationBeats = active.StartBeat - other.StartBeat;
                if (other.DurationBeats < 0.24) { _notes.RemoveAt(i); _selected.Remove(other); }
            }
            else
            {
                double newStart = active.EndBeat;
                other.DurationBeats = other.EndBeat - newStart;
                other.StartBeat = newStart;
                if (other.DurationBeats < 0.24) { _notes.RemoveAt(i); _selected.Remove(other); }
            }
        }
    }

    private void ClampScroll()
    {
        var vp = GridViewport;
        int maxX = Math.Max(0, ContentWidth - vp.Width);
        int maxY = Math.Max(0, ContentHeight - vp.Height);
        _scrollX = Math.Clamp(_scrollX, 0, maxX);
        _scrollY = Math.Clamp(_scrollY, 0, maxY);
    }

    private double SnapFloor(double beat) => Math.Max(0, Math.Floor(beat / _snapBeats) * _snapBeats);
    private double SnapRound(double beat) => Math.Max(0, Math.Round(beat / _snapBeats) * _snapBeats);

    private int MidiFromY(int y)
    {
        int row = (y - RulerHeight + _scrollY) / _rowHeight;
        return Math.Clamp(MaxMidi - row, MinMidi, MaxMidi);
    }

    private double BeatFromX(int x) => Math.Max(0, (x - KeyWidth + _scrollX) / _beatWidth);

    private Rectangle NoteRect(RollNote note)
    {
        int x = KeyWidth + (int)Math.Round(note.StartBeat * _beatWidth) - _scrollX;
        int w = Math.Max(8, (int)Math.Round(note.DurationBeats * _beatWidth) - 1);
        int row = MaxMidi - note.Midi;
        int y = RulerHeight + (row * _rowHeight) - _scrollY + 1;
        return new Rectangle(x, y, w, _rowHeight - 2);
    }

    private RollNote? HitTestNote(Point pt, out bool isResizeEdge)
    {
        isResizeEdge = false;
        if (!GridViewport.Contains(pt)) return null;
        for (int i = _notes.Count - 1; i >= 0; i--)
        {
            var r = NoteRect(_notes[i]);
            if (r.Contains(pt))
            {
                isResizeEdge = pt.X >= r.Right - ResizeHandlePx && r.Width >= 16;
                return _notes[i];
            }
        }
        return null;
    }

    private string FormatNoteInfo(int midi, double beat)
    {
        string name = Melody.NoteNames[midi % 12];
        int oct = (midi / 12) - 1;
        double hz = Melody.Frequency(name, oct);
        long periodNs = (long)Math.Round(1e9 / hz);
        return $"{name}{oct} · {hz:0.0} Hz · {periodNs:N0} ns · Beat {beat + 1:0.##}";
    }

    protected override bool IsInputKey(Keys keyData) =>
        keyData is Keys.Up or Keys.Down or Keys.Left or Keys.Right or Keys.Delete or Keys.Back or Keys.Space
        || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Delete or Keys.Back)
        {
            DeleteSelected();
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Up && _selected.Count > 0)
        {
            Transpose(e.Shift ? 12 : 1, selectedOnly: true);
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Down && _selected.Count > 0)
        {
            Transpose(e.Shift ? -12 : -1, selectedOnly: true);
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Left && _selected.Count > 0)
        {
            NudgeSelected(-_snapBeats);
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Right && _selected.Count > 0)
        {
            NudgeSelected(_snapBeats);
            e.Handled = true;
        }
        else if (e.Control && e.KeyCode == Keys.A)
        {
            SelectAll();
            e.Handled = true;
        }
        else if (e.Control && e.KeyCode == Keys.C)
        {
            CopySelected();
            e.Handled = true;
        }
        else if (e.Control && e.KeyCode == Keys.V)
        {
            PasteAtEnd();
            e.Handled = true;
        }
        else if (e.Control && e.KeyCode == Keys.D)
        {
            DuplicateSelected();
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && GridViewport.Contains(e.Location))
        {
            var hit = HitTestNote(e.Location, out _);
            if (hit != null)
            {
                PushUndo();
                _notes.Remove(hit);
                _selected.Remove(hit);
                Invalidate();
                NotesChanged?.Invoke();
            }
        }
        base.OnMouseDoubleClick(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        var vp = GridViewport;

        // 0. Scrollbar dragging
        if (e.Button == MouseButtons.Left)
        {
            var hThumb = HScrollThumb();
            if (!hThumb.IsEmpty && HScrollTrack.Contains(e.Location))
            {
                if (hThumb.Contains(e.Location))
                    _scrollDragOffset = e.X - hThumb.Left;
                else
                {
                    int maxScroll = Math.Max(1, ContentWidth - vp.Width);
                    double ratio = (e.X - HScrollTrack.Left - hThumb.Width / 2.0) / Math.Max(1, HScrollTrack.Width - hThumb.Width);
                    _scrollX = (int)Math.Clamp(ratio * maxScroll, 0, maxScroll);
                    _scrollDragOffset = hThumb.Width / 2;
                    Invalidate();
                }
                _dragMode = DragMode.ScrollH;
                return;
            }

            var vThumb = VScrollThumb();
            if (!vThumb.IsEmpty && VScrollTrack.Contains(e.Location))
            {
                if (vThumb.Contains(e.Location))
                    _scrollDragOffset = e.Y - vThumb.Top;
                else
                {
                    int maxScroll = Math.Max(1, ContentHeight - vp.Height);
                    double ratio = (e.Y - VScrollTrack.Top - vThumb.Height / 2.0) / Math.Max(1, VScrollTrack.Height - vThumb.Height);
                    _scrollY = (int)Math.Clamp(ratio * maxScroll, 0, maxScroll);
                    _scrollDragOffset = vThumb.Height / 2;
                    Invalidate();
                }
                _dragMode = DragMode.ScrollV;
                return;
            }
        }

        // 1. Middle-mouse or Alt+Left pan
        if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && ModifierKeys.HasFlag(Keys.Alt)))
        {
            _dragMode = DragMode.Pan;
            _panStartMouse = e.Location;
            _panStartScrollX = _scrollX;
            _panStartScrollY = _scrollY;
            Cursor = Cursors.SizeAll;
            return;
        }

        // 2. Piano key audition / step record
        if (e.X < KeyWidth && e.Y >= RulerHeight && e.Y < Height - ScrollBarSize && e.Button == MouseButtons.Left)
        {
            int midi = MidiFromY(e.Y);
            _pressedKeyMidi = midi;
            _dragMode = DragMode.KeyPress;
            InsertStepNote(midi);
            Invalidate();
            return;
        }

        // 3. Ruler scrub
        if (e.X >= KeyWidth && e.Y < RulerHeight && e.Button == MouseButtons.Left)
        {
            double beat = SnapRound(BeatFromX(e.X));
            _dragMode = DragMode.RulerScrub;
            PlayheadSeek?.Invoke(beat);
            Invalidate();
            return;
        }

        if (!vp.Contains(e.Location)) return;

        var hit = HitTestNote(e.Location, out bool isResize);
        if (e.Button == MouseButtons.Right)
        {
            if (hit != null)
            {
                PushUndo();
                if (_selected.Contains(hit) && _selected.Count > 1)
                {
                    foreach (var n in _selected) _notes.Remove(n);
                    _selected.Clear();
                }
                else
                {
                    _notes.Remove(hit);
                    _selected.Remove(hit);
                }
                Invalidate();
                NotesChanged?.Invoke();
            }
            return;
        }

        if (e.Button != MouseButtons.Left) return;

        if (hit != null)
        {
            if (ModifierKeys.HasFlag(Keys.Shift))
            {
                if (_selected.Contains(hit)) _selected.Remove(hit);
                else _selected.Add(hit);
                Invalidate();
                return;
            }

            if (!_selected.Contains(hit))
            {
                _selected.Clear();
                _selected.Add(hit);
            }

            _dragNote = hit;
            _dragSnapshot = _notes.Select(n => n.Clone()).ToList();
            _dragLastAuditionMidi = hit.Midi;

            if (isResize)
            {
                _dragMode = DragMode.Resize;
            }
            else
            {
                _dragMode = DragMode.Move;
                _dragStartOffsetBeats = BeatFromX(e.X) - hit.StartBeat;
                _dragOriginMidi = hit.Midi;
                _dragOriginStart = hit.StartBeat;
                _dragGroupOrigins = _selected.ToDictionary(n => n, n => (n.Midi, n.StartBeat));
                NoteAudition?.Invoke(hit.Name, hit.Octave);
            }
            Invalidate();
            return;
        }

        // Shift+Drag empty grid = marquee multi-select
        if (ModifierKeys.HasFlag(Keys.Shift))
        {
            _dragMode = DragMode.Marquee;
            _marqueeStart = e.Location;
            _marqueeRect = Rectangle.Empty;
            _selected.Clear();
            Invalidate();
            return;
        }

        // Place new note immediately
        PushUndo();
        double start = SnapFloor(BeatFromX(e.X));
        int newMidi = MidiFromY(e.Y);
        var created = new RollNote
        {
            Midi = newMidi,
            StartBeat = start,
            DurationBeats = _snapBeats,
        };
        _notes.Add(created);
        EnforceMonophonic(created);
        _selected.Clear();
        _selected.Add(created);
        _dragNote = created;
        _dragMode = DragMode.Resize;
        _dragSnapshot = null;
        _dragLastAuditionMidi = newMidi;
        _stepCursorBeat = created.EndBeat;
        EnsureGridCapacity();
        NoteAudition?.Invoke(created.Name, created.Octave);
        Invalidate();
        NotesChanged?.Invoke();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var vp = GridViewport;

        if (_dragMode == DragMode.ScrollH)
        {
            var thumb = HScrollThumb();
            int avail = Math.Max(1, HScrollTrack.Width - thumb.Width);
            double ratio = (e.X - HScrollTrack.Left - _scrollDragOffset) / (double)avail;
            _scrollX = (int)Math.Clamp(ratio * Math.Max(0, ContentWidth - vp.Width), 0, Math.Max(0, ContentWidth - vp.Width));
            Invalidate();
            return;
        }

        if (_dragMode == DragMode.ScrollV)
        {
            var thumb = VScrollThumb();
            int avail = Math.Max(1, VScrollTrack.Height - thumb.Height);
            double ratio = (e.Y - VScrollTrack.Top - _scrollDragOffset) / (double)avail;
            _scrollY = (int)Math.Clamp(ratio * Math.Max(0, ContentHeight - vp.Height), 0, Math.Max(0, ContentHeight - vp.Height));
            Invalidate();
            return;
        }

        if (_dragMode == DragMode.Pan)
        {
            _scrollX = _panStartScrollX - (e.X - _panStartMouse.X);
            _scrollY = _panStartScrollY - (e.Y - _panStartMouse.Y);
            ClampScroll();
            Invalidate();
            return;
        }

        if (_dragMode == DragMode.Marquee)
        {
            int x1 = Math.Min(_marqueeStart.X, e.X);
            int y1 = Math.Min(_marqueeStart.Y, e.Y);
            int x2 = Math.Max(_marqueeStart.X, e.X);
            int y2 = Math.Max(_marqueeStart.Y, e.Y);
            _marqueeRect = new Rectangle(x1, y1, x2 - x1, y2 - y1);
            _selected.Clear();
            foreach (var n in _notes)
            {
                if (NoteRect(n).IntersectsWith(_marqueeRect))
                    _selected.Add(n);
            }
            Invalidate();
            return;
        }

        if (_dragMode == DragMode.KeyPress)
        {
            int midi = MidiFromY(e.Y);
            if (midi != _pressedKeyMidi)
            {
                _pressedKeyMidi = midi;
                NoteAudition?.Invoke(Melody.NoteNames[midi % 12], (midi / 12) - 1);
                Invalidate();
            }
            return;
        }

        if (_dragMode == DragMode.RulerScrub)
        {
            PlayheadSeek?.Invoke(SnapRound(BeatFromX(e.X)));
            return;
        }

        if (_dragMode == DragMode.Move && _dragNote != null && _dragGroupOrigins != null)
        {
            double newStart = SnapRound(BeatFromX(e.X) - _dragStartOffsetBeats);
            int newMidi = MidiFromY(e.Y);
            double dBeat = newStart - _dragOriginStart;
            int dMidi = newMidi - _dragOriginMidi;

            if (Math.Abs(newStart - _dragNote.StartBeat) > 0.001 || newMidi != _dragNote.Midi)
            {
                if (_dragSnapshot != null)
                {
                    _undoStack.Push(_dragSnapshot);
                    _redoStack.Clear();
                    _dragSnapshot = null;
                }

                foreach (var kv in _dragGroupOrigins)
                {
                    kv.Key.StartBeat = Math.Max(0, kv.Value.Start + dBeat);
                    kv.Key.Midi = Math.Clamp(kv.Value.Midi + dMidi, MinMidi, MaxMidi);
                }

                if (newMidi != _dragLastAuditionMidi)
                {
                    _dragLastAuditionMidi = newMidi;
                    NoteAudition?.Invoke(_dragNote.Name, _dragNote.Octave);
                }
                HoverInfoChanged?.Invoke(FormatNoteInfo(_dragNote.Midi, _dragNote.StartBeat));
                Invalidate();
            }
            return;
        }

        if (_dragMode == DragMode.Resize && _dragNote != null)
        {
            double rawEnd = BeatFromX(e.X);
            double snappedEnd = Math.Max(_dragNote.StartBeat + _snapBeats, Math.Ceiling(rawEnd / _snapBeats) * _snapBeats);
            double newDur = Math.Max(0.25, snappedEnd - _dragNote.StartBeat);
            if (Math.Abs(newDur - _dragNote.DurationBeats) > 0.001)
            {
                if (_dragSnapshot != null)
                {
                    _undoStack.Push(_dragSnapshot);
                    _redoStack.Clear();
                    _dragSnapshot = null;
                }
                _dragNote.DurationBeats = newDur;
                HoverInfoChanged?.Invoke($"{_dragNote.Label} · {newDur:0.##} beat(s) · {newDur * (60.0 / _bpm):0.00} s");
                Invalidate();
            }
            return;
        }

        // Hover readout
        if (vp.Contains(e.Location))
        {
            int midi = MidiFromY(e.Y);
            double beat = SnapFloor(BeatFromX(e.X));
            if (midi != _hoverMidi || Math.Abs(beat - _hoverBeat) > 0.001)
            {
                _hoverMidi = midi;
                _hoverBeat = beat;
                HoverInfoChanged?.Invoke(FormatNoteInfo(midi, beat));
                Invalidate();
            }

            var hit = HitTestNote(e.Location, out bool isResize);
            Cursor = hit == null ? (ModifierKeys.HasFlag(Keys.Shift) ? Cursors.Arrow : Cursors.Cross)
                                 : (isResize ? Cursors.SizeWE : Cursors.Hand);
        }
        else if (e.X < KeyWidth && e.Y >= RulerHeight && e.Y < Height - ScrollBarSize)
        {
            Cursor = Cursors.Hand;
            int midi = MidiFromY(e.Y);
            if (midi != _hoverMidi)
            {
                _hoverMidi = midi;
                double hz = Melody.Frequency(Melody.NoteNames[midi % 12], (midi / 12) - 1);
                HoverInfoChanged?.Invoke($"{Melody.NoteNames[midi % 12]}{(midi / 12) - 1} · {hz:0.0} Hz");
                Invalidate();
            }
        }
        else if (e.X >= KeyWidth && e.Y < RulerHeight)
        {
            Cursor = Cursors.HSplit;
        }
        else
        {
            Cursor = Cursors.Default;
            if (_hoverMidi != -1)
            {
                _hoverMidi = -1;
                HoverInfoChanged?.Invoke(string.Empty);
                Invalidate();
            }
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_dragMode is DragMode.Move or DragMode.Resize && _dragNote != null)
        {
            foreach (var n in _selected.ToList())
                EnforceMonophonic(n);
            EnsureGridCapacity();
            NotesChanged?.Invoke();
        }
        _dragMode = DragMode.None;
        _dragNote = null;
        _dragGroupOrigins = null;
        _dragSnapshot = null;
        _marqueeRect = Rectangle.Empty;
        _pressedKeyMidi = -1;
        Cursor = Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hoverMidi = -1;
        HoverInfoChanged?.Invoke(string.Empty);
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        int step = e.Delta > 0 ? -1 : 1;
        if (ModifierKeys.HasFlag(Keys.Control))
        {
            double anchorBeat = BeatFromX(e.X);
            _beatWidth = Math.Clamp(_beatWidth + (step < 0 ? 12 : -12), 24, 140);
            _scrollX = (int)Math.Max(0, anchorBeat * _beatWidth - (e.X - KeyWidth));
            ClampScroll();
        }
        else if (ModifierKeys.HasFlag(Keys.Shift))
        {
            _scrollX += step * 96;
            ClampScroll();
        }
        else
        {
            _scrollY += step * _rowHeight * 2;
            ClampScroll();
        }
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        ClampScroll();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.BgCanvas);

        var vp = GridViewport;

        // 1. Piano Roll Background Grid
        g.SetClip(vp);
        for (int row = 0; row < PitchCount; row++)
        {
            int midi = MaxMidi - row;
            int y = RulerHeight + row * _rowHeight - _scrollY;
            if (y + _rowHeight < vp.Top || y > vp.Bottom) continue;

            bool inScale = IsInScale(midi);
            bool black = IsBlackKey(midi);

            Color rowColor;
            if (midi == _hoverMidi)
                rowColor = Color.FromArgb(32, 32, 32);
            else if (_scaleType != ScaleType.Off && !inScale)
                rowColor = Color.FromArgb(13, 13, 13);
            else if (black)
                rowColor = Theme.BgCanvasAlt;
            else if (_scaleType != ScaleType.Off && midi % 12 == _scaleRoot)
                rowColor = Color.FromArgb(28, 28, 28);
            else
                rowColor = Theme.BgCanvas;

            using var rowBrush = new SolidBrush(rowColor);
            g.FillRectangle(rowBrush, vp.Left, y, vp.Width, _rowHeight);

            using var linePen = new Pen(midi % 12 == 0 ? Theme.BorderStrong : Theme.GridSub, 1f);
            g.DrawLine(linePen, vp.Left, y + _rowHeight - 1, vp.Right, y + _rowHeight - 1);
        }

        // Vertical beat lines
        double subStep = _snapBeats;
        double startBeat = Math.Floor(_scrollX / _beatWidth / subStep) * subStep;
        double endBeat = Math.Ceiling((_scrollX + vp.Width) / _beatWidth);
        for (double b = startBeat; b <= endBeat; b += subStep)
        {
            int x = KeyWidth + (int)Math.Round(b * _beatWidth) - _scrollX;
            if (x < vp.Left || x > vp.Right) continue;

            bool isBar = Math.Abs(b % 4.0) < 0.001;
            bool isBeat = Math.Abs(b % 1.0) < 0.001;
            using var vPen = new Pen(isBar ? Theme.GridBar : (isBeat ? Theme.GridBeat : Theme.GridSub), 1f);
            g.DrawLine(vPen, x, vp.Top, x, vp.Bottom);
        }

        // Melody end marker line
        if (_notes.Count > 0)
        {
            int endX = KeyWidth + (int)Math.Round(TotalBeats * _beatWidth) - _scrollX;
            if (endX >= vp.Left && endX <= vp.Right)
            {
                using var endPen = new Pen(Theme.BorderStrong, 1.2f) { DashStyle = DashStyle.Dash };
                g.DrawLine(endPen, endX, vp.Top, endX, vp.Bottom);
            }
        }

        // Step record cursor
        if (_stepRecordEnabled)
        {
            int sx = KeyWidth + (int)Math.Round(_stepCursorBeat * _beatWidth) - _scrollX;
            if (sx >= vp.Left && sx <= vp.Right)
            {
                using var stepPen = new Pen(Theme.Accent, 2f) { DashStyle = DashStyle.Dot };
                g.DrawLine(stepPen, sx, vp.Top, sx, vp.Bottom);
            }
        }

        // 2. Ghost placement preview under mouse cursor (when hovering empty cell)
        if (_dragMode == DragMode.None && _hoverMidi >= MinMidi && _hoverBeat >= 0 && !ModifierKeys.HasFlag(Keys.Shift))
        {
            bool occupied = _notes.Any(n => n.Midi == _hoverMidi && _hoverBeat >= n.StartBeat && _hoverBeat < n.EndBeat);
            if (!occupied)
            {
                var ghost = NoteRect(new RollNote { Midi = _hoverMidi, StartBeat = _hoverBeat, DurationBeats = _snapBeats });
                if (ghost.Right >= vp.Left && ghost.Left <= vp.Right && ghost.Bottom >= vp.Top && ghost.Top <= vp.Bottom)
                {
                    using var gp = Theme.RoundedRect(ghost, 4);
                    using var gb = new SolidBrush(Color.FromArgb(42, 16, 185, 129));
                    using var gpen = new Pen(Color.FromArgb(120, 16, 185, 129), 1f) { DashStyle = DashStyle.Dot };
                    g.FillPath(gb, gp);
                    g.DrawPath(gpen, gp);
                }
            }
        }

        // 3. Notes
        foreach (var note in _notes)
        {
            var r = NoteRect(note);
            if (r.Right < vp.Left || r.Left > vp.Right || r.Bottom < vp.Top || r.Top > vp.Bottom) continue;

            bool isPlayingNow = _playheadBeat >= note.StartBeat && _playheadBeat < note.EndBeat;
            bool isSelected = _selected.Contains(note);

            var fill = isPlayingNow
                ? Theme.AccentHover
                : (isSelected ? Color.FromArgb(26, 206, 146) : Theme.Accent);
            var border = (isSelected || isPlayingNow) ? Theme.TextPrimary : Theme.AccentDark;

            using var path = Theme.RoundedRect(r, 4);
            using var brush = new SolidBrush(fill);
            using var pen = new Pen(border, isSelected ? 1.5f : 1f);
            g.FillPath(brush, path);
            g.DrawPath(pen, path);

            if (r.Width >= 20)
            {
                using var gripPen = new Pen(Color.FromArgb(90, 0, 0, 0), 1f);
                g.DrawLine(gripPen, r.Right - 4, r.Top + 4, r.Right - 4, r.Bottom - 4);
            }

            if (r.Width >= 24)
            {
                TextRenderer.DrawText(
                    g,
                    note.Label,
                    Theme.UiSmallBold,
                    new Rectangle(r.Left + 4, r.Top, r.Width - 8, r.Height),
                    Theme.AccentText,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
            }
        }

        // 3. Marquee Selection Box
        if (_dragMode == DragMode.Marquee && !_marqueeRect.IsEmpty)
        {
            using var mFill = new SolidBrush(Color.FromArgb(36, 16, 185, 129));
            using var mPen = new Pen(Theme.Accent, 1f) { DashStyle = DashStyle.Dash };
            g.FillRectangle(mFill, _marqueeRect);
            g.DrawRectangle(mPen, _marqueeRect);
        }

        // 4. Playhead Line
        if (_playheadBeat >= 0)
        {
            int px = KeyWidth + (int)Math.Round(_playheadBeat * _beatWidth) - _scrollX;
            if (px >= vp.Left && px <= vp.Right)
            {
                using var phPen = new Pen(Theme.TextPrimary, 1.5f);
                g.DrawLine(phPen, px, vp.Top, px, vp.Bottom);
            }
        }

        g.ResetClip();

        // 5. Top Ruler (bars + beats + seconds + END badge)
        var rulerRect = new Rectangle(KeyWidth, 0, Width - KeyWidth - ScrollBarSize, RulerHeight);
        using (var rb = new SolidBrush(Theme.BgSurface))
            g.FillRectangle(rb, rulerRect);
        using (var bp = new Pen(Theme.Border, 1f))
            g.DrawLine(bp, 0, RulerHeight - 1, Width, RulerHeight - 1);

        g.SetClip(rulerRect);
        int firstBeat = (int)Math.Floor(_scrollX / _beatWidth);
        int lastBeat = (int)Math.Ceiling((_scrollX + rulerRect.Width) / _beatWidth);
        for (int b = firstBeat; b <= lastBeat; b++)
        {
            int x = KeyWidth + (int)Math.Round(b * _beatWidth) - _scrollX;
            bool isBar = b % 4 == 0;
            using var tickPen = new Pen(isBar ? Theme.GridBar : Theme.GridBeat, 1f);
            g.DrawLine(tickPen, x, isBar ? 3 : 16, x, RulerHeight - 1);

            if (isBar)
            {
                int barNum = (b / 4) + 1;
                double sec = b * (60.0 / _bpm);
                TextRenderer.DrawText(g, $"{barNum}", Theme.UiSmallBold,
                    new Rectangle(x + 4, 2, 24, 14), Theme.TextSecondary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                if (_beatWidth >= 32)
                {
                    TextRenderer.DrawText(g, $"{sec:0.0}s", new Font("Consolas", 6.75f),
                        new Rectangle(x + 4, 14, 38, 12), Theme.TextHint,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                }
            }
            else if (_beatWidth >= 50)
            {
                TextRenderer.DrawText(g, $"{(b % 4) + 1}", Theme.UiSmall,
                    new Rectangle(x + 3, 12, 18, 14), Theme.TextHint,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            }
        }

        // End marker pill on ruler
        if (_notes.Count > 0)
        {
            int endX = KeyWidth + (int)Math.Round(TotalBeats * _beatWidth) - _scrollX;
            if (endX >= rulerRect.Left && endX <= rulerRect.Right)
            {
                var badge = new Rectangle(endX - 1, 2, 28, 13);
                using var eb = new SolidBrush(Theme.BgControl);
                using var ep = new Pen(Theme.BorderStrong, 1f);
                g.FillRectangle(eb, badge);
                g.DrawRectangle(ep, badge);
                TextRenderer.DrawText(g, "END", new Font("Segoe UI", 6.25f, FontStyle.Bold),
                    badge, Theme.TextSecondary,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }

        // Playhead triangle
        if (_playheadBeat >= 0)
        {
            int px = KeyWidth + (int)Math.Round(_playheadBeat * _beatWidth) - _scrollX;
            Point[] tri = { new(px - 5, RulerHeight - 9), new(px + 5, RulerHeight - 9), new(px, RulerHeight - 1) };
            using var tb = new SolidBrush(Theme.Accent);
            g.FillPolygon(tb, tri);
        }
        g.ResetClip();

        // 6. Left Piano Keyboard + Piezo Sweet-Spot Indicator
        var keyArea = new Rectangle(0, RulerHeight, KeyWidth, vp.Height);
        g.SetClip(keyArea);
        for (int row = 0; row < PitchCount; row++)
        {
            int midi = MaxMidi - row;
            int y = RulerHeight + row * _rowHeight - _scrollY;
            if (y + _rowHeight < keyArea.Top || y > keyArea.Bottom) continue;

            bool black = IsBlackKey(midi);
            bool active = midi == _pressedKeyMidi || (_playheadBeat >= 0 && _notes.Any(n => n.Midi == midi && _playheadBeat >= n.StartBeat && _playheadBeat < n.EndBeat));
            bool isC = midi % 12 == 0;
            bool inScale = IsInScale(midi);
            bool inSweetSpot = midi is >= SweetSpotMinMidi and <= SweetSpotMaxMidi;

            var keyFill = active
                ? Theme.Accent
                : (black ? Color.FromArgb(24, 24, 24) : (midi == _hoverMidi ? Color.FromArgb(234, 234, 234) : Color.FromArgb(206, 206, 206)));

            var rect = new Rectangle(0, y, KeyWidth - 1, _rowHeight - 1);
            using (var kb = new SolidBrush(keyFill))
                g.FillRectangle(kb, rect);

            if (black)
            {
                using var inset = new SolidBrush(Color.FromArgb(40, 40, 40));
                g.FillRectangle(inset, 0, y, KeyWidth - 19, _rowHeight - 1);
            }

            // Piezo sweet-spot stripe (C5–C6)
            if (inSweetSpot && !active)
            {
                using var sw = new SolidBrush(Theme.Accent);
                g.FillRectangle(sw, 0, y, 3, _rowHeight - 1);
            }

            // Scale root dot cue
            if (_scaleType != ScaleType.Off && inScale && !active)
            {
                int dotSize = midi % 12 == _scaleRoot ? 5 : 3;
                var dotColor = midi % 12 == _scaleRoot ? Theme.Accent : Theme.TextHint;
                using var db = new SolidBrush(dotColor);
                g.FillEllipse(db, 7, y + (_rowHeight - dotSize) / 2, dotSize, dotSize);
            }

            if (isC || active || midi == _hoverMidi)
            {
                string label = $"{Melody.NoteNames[midi % 12]}{(midi / 12) - 1}";
                var fg = active ? Theme.AccentText : (black ? Theme.TextSecondary : Color.FromArgb(24, 24, 24));
                TextRenderer.DrawText(g, label, isC ? Theme.UiSmallBold : Theme.UiSmall,
                    new Rectangle(12, y, KeyWidth - 16, _rowHeight), fg,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }
        g.ResetClip();

        // Top-left header cell
        using (var topLeftBrush = new SolidBrush(Theme.BgSurface))
            g.FillRectangle(topLeftBrush, 0, 0, KeyWidth, RulerHeight);
        TextRenderer.DrawText(g, "PIANO", Theme.UiSmallBold, new Rectangle(0, 0, KeyWidth, RulerHeight),
            Theme.TextHint, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        using var borderPen = new Pen(Theme.Border, 1f);
        g.DrawLine(borderPen, KeyWidth - 1, 0, KeyWidth - 1, Height);
        g.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);

        // 7. Interactive Scrollbars
        DrawScrollBars(g);

        // 8. Empty-State Guidance
        if (_notes.Count == 0)
        {
            string hint = "Click to add notes  ·  Drag edge to resize  ·  Right-click / double-click to delete  ·  Shift+drag to multi-select\nPC keyboard (Z-M, Q-I) plays notes live  ·  Enable STEP to record note by note";
            TextRenderer.DrawText(g, hint, Theme.UiFont, vp, Theme.TextHint,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
        }
    }

    private void DrawScrollBars(Graphics g)
    {
        var vp = GridViewport;
        using (var bg = new SolidBrush(Theme.BgSurface))
        {
            g.FillRectangle(bg, HScrollTrack);
            g.FillRectangle(bg, VScrollTrack);
            g.FillRectangle(bg, vp.Right, vp.Bottom, ScrollBarSize, ScrollBarSize);
        }

        var hThumb = HScrollThumb();
        if (!hThumb.IsEmpty)
        {
            using var path = Theme.RoundedRect(hThumb, 3);
            using var tb = new SolidBrush(_dragMode == DragMode.ScrollH ? Theme.Accent : Theme.BorderStrong);
            g.FillPath(tb, path);
        }

        var vThumb = VScrollThumb();
        if (!vThumb.IsEmpty)
        {
            using var path = Theme.RoundedRect(vThumb, 3);
            using var tb = new SolidBrush(_dragMode == DragMode.ScrollV ? Theme.Accent : Theme.BorderStrong);
            g.FillPath(tb, path);
        }
    }
}
