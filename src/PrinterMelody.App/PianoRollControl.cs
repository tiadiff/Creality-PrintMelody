using System.Drawing.Drawing2D;
using PrinterMelody.Core;

using static PrinterMelody.Core.Localizer;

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
internal sealed partial class PianoRollControl : Control
{
    public sealed class RollNote
    {
        public int Midi { get; set; }
        public double StartBeat { get; set; }
        public double DurationBeats { get; set; }

        public double EndBeat => StartBeat + DurationBeats;
        public string Name => Melody.NoteNames[Midi % 12];
        public int Octave => (Midi / 12) - 1;
        public string Label => NoteNaming.Of(Midi);

        public RollNote Clone() => new() { Midi = Midi, StartBeat = StartBeat, DurationBeats = DurationBeats };
    }

    private const int MinMidi = 60; // C4
    private const int MaxMidi = 96; // C7
    private const int PitchCount = MaxMidi - MinMidi + 1;


    private int KeyWidth => LogicalToDeviceUnits(64);
    private int RulerHeight => LogicalToDeviceUnits(28);
    private int ScrollBarSize => LogicalToDeviceUnits(11);
    private int ResizeHandlePx => LogicalToDeviceUnits(8);

    private int _rowHeight => LogicalToDeviceUnits(19);
    private double _beatWidth = 62.0;
    private double _snapBeats = 0.5;
    private int _totalBeats = 24;
    private int _bpm = 150;
    private TimeSignature _signature = TimeSignature.Common;
    private double _pickup;

    private int _scrollX;
    private int _scrollY;

    private ScaleType _scaleType = ScaleType.Off;
    private int _scaleRoot; // 0 = C ... 11 = B

    private readonly List<RollNote> _notes = new();
    private readonly List<RollNote> _selected = new();
    private readonly List<RollNote> _clipboard = new();
    private sealed record RollState(List<RollNote> Notes, double Tail, double StepCursor, int Bpm, TimeSignature Signature, double Pickup,
        string Label = "Edit");
    private sealed class SlotHistory
    {
        public readonly Stack<RollState> Undo = new();
        public readonly Stack<RollState> Redo = new();
    }
    private readonly SlotHistory[] _history = [new(), new(), new()];
    private int _slot;
    private Stack<RollState> _undoStack => _history[_slot].Undo;
    private Stack<RollState> _redoStack => _history[_slot].Redo;
    private RollNote[]? _transformPreview;

    private double _playheadBeat = -1;
    // An explicit rest is part of the melody; a stale edit cursor is not.
    private double _trailingRestBeats;
    private double _stepCursorBeat;
    private int _pressedKeyMidi = -1;
    private int _hoverMidi = -1;
    private double _hoverBeat = -1;
    private bool _stepRecordEnabled;

    private enum DragMode { None, Move, Resize, KeyPress, RulerScrub, Range, Marquee, Pan, ScrollH, ScrollV }
    private DragMode _dragMode = DragMode.None;
    private RollNote? _dragNote;
    private double _dragStartOffsetBeats;
    private int _dragOriginMidi;
    private double _dragOriginStart;
    private Dictionary<RollNote, (int Midi, double Start)>? _dragGroupOrigins;
    private int _dragLastAuditionMidi = -1;
    private RollState? _dragSnapshot;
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
        set { _snapBeats = Math.Clamp(value, 0.125, 2.0); Invalidate(); }
    }

    public int Bpm
    {
        get => _bpm;
        set
        {
            int bpm = Math.Clamp(value, 30, 300);
            if (bpm == _bpm) return;
            PushUndo(label: "Tempo");
            _bpm = bpm;
            Invalidate();
            NotesChanged?.Invoke();
        }
    }

    /// <summary>The time signature of the slot: the grid, the ruler, the sheet and the score exports follow it.</summary>
    public TimeSignature TimeSignature => _signature;

    /// <summary>Beats before the first full bar, when the tune starts on an upbeat.</summary>
    public double Pickup => _pickup;

    /// <summary>
    /// Changes the time signature and the pickup together, as one step that can be undone. A pickup is rounded to
    /// the 1/960-beat grid and dropped when it would fill a whole bar.
    /// </summary>
    public void SetTime(TimeSignature signature, double pickup)
    {
        pickup = double.IsFinite(pickup) ? Math.Round(Math.Max(0, pickup) * 960) / 960 : 0;
        if (pickup >= signature.BarBeats - 1e-9) pickup = 0;
        if (signature == _signature && Math.Abs(pickup - _pickup) < 1e-9) return;
        PushUndo(label: "Time signature");
        _signature = signature;
        _pickup = pickup;
        Invalidate();
        NotesChanged?.Invoke();
    }

    /// <summary>
    /// Where bars start between two beats, with their numbers as on the sheet: a pickup is bar 0 at the start, bar 1
    /// starts where the pickup ends and every bar lasts the length of the time signature.
    /// </summary>
    internal IEnumerable<(double Beat, int Number)> BarLines(double from, double to)
    {
        double length = _signature.BarBeats;
        if (_pickup > 0 && from <= 1e-9 && to >= -1e-9) yield return (0, 0);
        int k = Math.Max(0, (int)Math.Ceiling((from - _pickup) / length - 1e-9));
        for (double beat = _pickup + k * length; beat <= to + 1e-9; beat = _pickup + ++k * length)
            yield return (beat, k + 1);
    }

    private bool IsBarLine(double beat) => BarLines(beat - 1e-6, beat + 1e-6).Any();

    /// <summary>The beat of its bar a beat falls on, from 1: in a pickup of one beat in 3/4 the first note is on beat 3.</summary>
    internal int BeatInBar(double beat)
    {
        double length = _signature.BarBeats;
        double inBar = ((beat - _pickup) % length + length) % length;
        return (int)Math.Floor(inBar + 1e-6) + 1;
    }

    /// <summary>The bar and beat of a position, as the clock shows them: the pickup is bar 0.</summary>
    internal (int Bar, int Beat) PositionOf(double beat)
    {
        int bar = _pickup > 0 && beat < _pickup - 1e-9 ? 0 : (int)Math.Floor((beat - _pickup) / _signature.BarBeats + 1e-9) + 1;
        return (bar, BeatInBar(beat));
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
            if (value) _stepCursorBeat = TotalBeats;
            Invalidate();
        }
    }

    internal bool EndMarkerInView => TotalBeats * _beatWidth - _scrollX <= GridViewport.Width;
    public int NoteCount => _notes.Count;
    public int ShortNoteCount => _notes.Count(TooShort);
    private bool TooShort(RollNote note) => note.DurationBeats * 60 / _bpm < ScriptGenerator.MinimumToneSeconds - 1e-9;
    private double LastNoteEnd => _notes.Count > 0 ? _notes.Max(n => n.EndBeat) : 0;
    public double TotalBeats => LastNoteEnd + _trailingRestBeats;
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
            if (value >= 0 && Follow)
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

    private RollState Snapshot() => new(_notes.Select(n => n.Clone()).ToList(), _trailingRestBeats, _stepCursorBeat, _bpm, _signature, _pickup);

    private void PushUndo(RollState? snapshot = null, string label = "Edit")
    {
        _transformPreview = null;
        _undoStack.Push((snapshot ?? Snapshot()) with { Label = label });
        _redoStack.Clear();
        if (_undoStack.Count > 80)
        {
            var kept = _undoStack.Take(65).Reverse().ToList();
            _undoStack.Clear();
            foreach (var s in kept) _undoStack.Push(s);
        }
    }

    public void Undo() => RestoreState(_undoStack, _redoStack, notify: true);
    public void Redo() => RestoreState(_redoStack, _undoStack, notify: true);

    /// <summary>Newest first: the action each Undo would revert.</summary>
    // Labels stay English inside the history and are translated when shown.
    public IReadOnlyList<string> UndoHistory => _undoStack.Select(s => T(s.Label)).ToArray();
    public string? NextUndo => _undoStack.TryPeek(out var state) ? T(state.Label) : null;
    public string? NextRedo => _redoStack.TryPeek(out var state) ? T(state.Label) : null;

    /// <summary>Reverts several actions with a single re-render.</summary>
    public void UndoSteps(int count)
    {
        bool changed = false;
        for (int i = 0; i < count && RestoreState(_undoStack, _redoStack, notify: false); i++) changed = true;
        if (changed) NotesChanged?.Invoke();
    }

    private bool RestoreState(Stack<RollState> source, Stack<RollState> destination, bool notify)
    {
        if (!source.TryPop(out var state)) return false;
        // The opposite stack replays the same action, so it keeps the same name.
        destination.Push(Snapshot() with { Label = state.Label });
        _notes.Clear();
        _notes.AddRange(state.Notes);
        _trailingRestBeats = state.Tail;
        _stepCursorBeat = state.StepCursor;
        _bpm = state.Bpm;
        _signature = state.Signature;
        _pickup = state.Pickup;
        _transformPreview = null;
        _selected.Clear();
        EnsureGridCapacity();
        Invalidate();
        if (notify) NotesChanged?.Invoke();
        return true;
    }

    public void SelectAll()
    {
        _selected.Clear();
        _selected.AddRange(_notes);
        SelectionChanged?.Invoke();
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

    private void AddNote(RollNote note)
    {
        // Notes placed after a rest turn it into an interior gap, not a second rest at the end.
        if (_trailingRestBeats > 0 && note.EndBeat > LastNoteEnd)
            _trailingRestBeats = Math.Max(0, TotalBeats - note.EndBeat);
        _notes.Add(note);
        EnforceMonophonic(note);
    }

    public void PasteAtEnd() => InsertClipboard(Selection?.End ?? TotalBeats);

    public void DuplicateSelected()
    {
        if (_selected.Count == 0) return;
        CopySelected();
        PasteAtEnd();
    }

    public void DeleteSelected()
    {
        if (_selected.Count == 0) return;
        PushUndo(label: "Delete");
        foreach (var n in _selected)
            _notes.Remove(n);
        _selected.Clear();
        FinishDelete();
    }

    private void FinishDelete()
    {
        _stepCursorBeat = TotalBeats;
        EnsureGridCapacity();
        Invalidate();
        NotesChanged?.Invoke();
    }

    public void ClearAll()
    {
        if (TotalBeats == 0) return;
        PushUndo(label: "Clear");
        _notes.Clear();
        _selected.Clear();
        _scrollX = 0;
        _trailingRestBeats = 0;
        _stepCursorBeat = 0;
        Invalidate();
        NotesChanged?.Invoke();
    }

    public void Transpose(int semitones, bool selectedOnly)
    {
        var targets = selectedOnly && _selected.Count > 0 ? _selected.ToArray() : _notes.ToArray();
        if (targets.Length == 0) return;

        semitones = Math.Clamp(semitones, MinMidi - targets.Min(n => n.Midi), MaxMidi - targets.Max(n => n.Midi));
        if (semitones == 0) return;
        PushUndo(label: "Transpose");
        foreach (var n in targets) n.Midi += semitones;

        if (targets.Length == 1)
            NoteAudition?.Invoke(targets[0].Name, targets[0].Octave);

        Invalidate();
        NotesChanged?.Invoke();
    }

    public void NudgeSelected(double deltaBeats)
    {
        if (_selected.Count == 0) return;
        deltaBeats = Math.Max(-_selected.Min(n => n.StartBeat), deltaBeats);
        if (Math.Abs(deltaBeats) < 1e-9) return;
        PushUndo(label: "Nudge");
        foreach (var n in _selected) n.StartBeat += deltaBeats;
        foreach (var n in _selected.ToList())
            EnforceMonophonic(n);
        _stepCursorBeat = TotalBeats;
        EnsureGridCapacity();
        Invalidate();
        NotesChanged?.Invoke();
    }

    public void ReverseMelody()
    {
        if (_notes.Count == 0) return;
        PushUndo(label: "Reverse");
        double maxEnd = TotalBeats;
        _trailingRestBeats = _notes.Min(n => n.StartBeat);
        foreach (var n in _notes)
            n.StartBeat = Math.Max(0, maxEnd - n.EndBeat);
        _stepCursorBeat = maxEnd;
        Invalidate();
        NotesChanged?.Invoke();
    }

    public void StretchMelody(double factor)
    {
        if (TotalBeats == 0 || factor == 1 || !double.IsFinite(factor) || factor <= 0) return;
        if (TotalBeats * factor > 16384 || _notes.Any(n => n.DurationBeats * factor < 0.0001)) return;
        PushUndo(label: "Change speed");
        // Scale every boundary uniformly. Snap is an editing aid, not a time resolution.
        _trailingRestBeats *= factor;
        foreach (var n in _notes)
        {
            n.StartBeat *= factor;
            n.DurationBeats *= factor;
        }
        _stepCursorBeat = TotalBeats;
        EnsureGridCapacity();
        FitToMelody();
        NotesChanged?.Invoke();
    }

    public void EndTransformPreview()
    {
        _transformPreview = null;
        Invalidate();
    }

    public void InsertStepNote(int midi)
    {
        midi = InputPitch(Math.Clamp(midi, MinMidi, MaxMidi));
        NoteAudition?.Invoke(Melody.NoteNames[midi % 12], (midi / 12) - 1);
        if (!_stepRecordEnabled) return;

        PushUndo(label: "Step note");
        var note = new RollNote
        {
            Midi = midi,
            StartBeat = _stepCursorBeat,
            DurationBeats = _snapBeats,
        };
        AddNote(note);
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
        PushUndo(label: "Step rest");
        _stepCursorBeat += _snapBeats;
        _trailingRestBeats = Math.Max(_trailingRestBeats, _stepCursorBeat - LastNoteEnd);
        EnsureGridCapacity();
        Invalidate();
        NotesChanged?.Invoke();
    }

    public void FitToMelody()
    {
        var vp = GridViewport;
        if (TotalBeats == 0 || vp.Width < 40)
        {
            _beatWidth = 62.0;
            _scrollX = 0;
            _scrollY = Math.Max(0, (MaxMidi - 83) * _rowHeight);
            ClampScroll();
            Invalidate();
            return;
        }

        double maxEnd = Math.Max(4.0, TotalBeats + 1.0);
        _beatWidth = Math.Min(Math.Max(1, vp.Width - 16) / maxEnd, 110.0);
        _scrollX = 0;

        double avgMidi = _notes.Count == 0 ? 72 : _notes.Average(n => n.Midi);
        int targetRow = MaxMidi - (int)Math.Round(avgMidi);
        _scrollY = Math.Max(0, (targetRow * _rowHeight) - (vp.Height / 2));

        EnsureGridCapacity();
        ClampScroll();
        Invalidate();
    }

    public void LoadFromMelody(Melody melody) => Load(melody, clearHistory: true);

    public void SwitchSlot(int slot, Melody melody)
    {
        _slot = slot;
        Load(melody, clearHistory: false);
    }

    public void ResetHistory()
    {
        foreach (var history in _history)
        {
            history.Undo.Clear();
            history.Redo.Clear();
        }
    }

    public void ReplaceWith(Melody melody)
    {
        melody.Validate();
        PushUndo(label: "Replace melody");
        Load(melody, clearHistory: false);
    }

    private void Load(Melody melody, bool clearHistory)
    {
        melody.Validate();
        _transformPreview = null;
        _dragMode = DragMode.None;
        _loop = null;
        _dragSnapshot = null;
        _notes.Clear();
        _selected.Clear();
        if (clearHistory)
        {
            _undoStack.Clear();
            _redoStack.Clear();
        }
        _bpm = melody.Bpm;
        _signature = melody.TimeSignature;
        _pickup = melody.Pickup;

        double cursor = 0;
        foreach (var n in melody.Notes)
        {
            double dur = n.Beats;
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

        _trailingRestBeats = Math.Max(0, cursor - LastNoteEnd);
        _stepCursorBeat = cursor;
        EnsureGridCapacity();
        FitToMelody();
        NotesChanged?.Invoke();
    }

    public Melody ExportToMelody(int bpm)
    {
        var melody = new Melody { Bpm = bpm, TimeSignature = _signature, Pickup = _pickup };
        var ordered = _notes.OrderBy(n => n.StartBeat).ToList();
        double cursor = 0;

        foreach (var n in ordered)
        {
            double start = Math.Max(0, n.StartBeat);
            double end = n.EndBeat;
            if (start < cursor)
            {
                start = cursor;
                if (end <= start) continue;
            }

            double gap = start - cursor;
            if (gap > 1e-8)
                melody.Notes.Add(new Note("R", 0, Math.Round(gap, 8)));

            melody.Notes.Add(new Note(n.Name, n.Octave, Math.Round(end - start, 8)));
            cursor = end;
        }

        double tail = Math.Round(_trailingRestBeats, 8);
        if (tail > 0) melody.Notes.Add(new Note("R", 0, tail));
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
                if (other.DurationBeats < 0.0001) { _notes.RemoveAt(i); _selected.Remove(other); }
            }
            else
            {
                double newStart = active.EndBeat;
                other.DurationBeats = other.EndBeat - newStart;
                other.StartBeat = newStart;
                if (other.DurationBeats < 0.0001) { _notes.RemoveAt(i); _selected.Remove(other); }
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
        int w = Math.Max(2, (int)Math.Round(note.DurationBeats * _beatWidth) - 1);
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
        return F("{0} · {1:0.0} Hz · {2:N0} ns · Beat {3:0.##}", NoteNaming.Of(midi), hz, periodNs, beat + 1);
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
        if (Tool != RollTool.Slice && e.Button == MouseButtons.Left && HitTestNote(e.Location, out _) != null)
        {
            _dragMode = DragMode.None;
            _dragSnapshot = null;
            _dragNote = null;
            _dragGroupOrigins = null;
            if (SingleNote != null) EditNoteRequested?.Invoke();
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

        // Click/drag the ruler to seek on release. Shift-drag defines a playback region.
        if (e.X >= KeyWidth && e.Y < RulerHeight)
        {
            if (e.Button == MouseButtons.Right) { SetLoop(null); return; }
            if (e.Button != MouseButtons.Left) return;
            double beat = Math.Min(TotalBeats, SnapRound(BeatFromX(e.X)));
            if (ModifierKeys.HasFlag(Keys.Shift))
            {
                _dragMode = DragMode.Range;
                _loopAnchor = beat;
            }
            else
            {
                _dragMode = DragMode.RulerScrub;
                PlayheadBeat = beat;
            }
            Invalidate();
            return;
        }

        if (!vp.Contains(e.Location)) return;
        var hit = HitTestNote(e.Location, out bool isResize);
        if (e.Button == MouseButtons.Right)
        {
            if (hit != null && !_selected.Contains(hit))
            {
                _selected.Clear();
                _selected.Add(hit);
                SelectionChanged?.Invoke();
                Invalidate();
            }
            if (ModifierKeys.HasFlag(Keys.Control) && hit != null) DeleteSelected();
            else MenuRequested?.Invoke(e.Location);
            return;
        }
        if (e.Button == MouseButtons.Left && Tool == RollTool.Slice)
        {
            double beat = BeatFromX(e.X);
            if (hit != null) SliceAt(ModifierKeys.HasFlag(Keys.Control) ? beat : SnapRound(beat));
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
            _dragSnapshot = Snapshot();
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

        // Shift+drag also works without switching to the Select tool.
        if (Tool == RollTool.Select || ModifierKeys.HasFlag(Keys.Shift))
        {
            _dragMode = DragMode.Marquee;
            _marqueeStart = e.Location;
            _marqueeRect = Rectangle.Empty;
            _selected.Clear();
            Invalidate();
            return;
        }

        // Place new note immediately
        PushUndo(label: "Draw note");
        double start = SnapFloor(BeatFromX(e.X));
        int newMidi = InputPitch(MidiFromY(e.Y));
        var created = new RollNote
        {
            Midi = newMidi,
            StartBeat = start,
            DurationBeats = _snapBeats,
        };
        AddNote(created);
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
        if (_dragMode is DragMode.Move or DragMode.Resize or DragMode.Marquee)
            AutoScrollAt(e.Location, vp);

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

        if (_dragMode == DragMode.Range)
        {
            _loop = BeatRange.Between(_loopAnchor, SnapRound(BeatFromX(e.X)), TotalBeats);
            Invalidate();
            return;
        }
        if (_dragMode == DragMode.RulerScrub)
        {
            PlayheadBeat = Math.Min(TotalBeats, SnapRound(BeatFromX(e.X)));
            return;
        }

        if (_dragMode == DragMode.Move && _dragNote != null && _dragGroupOrigins != null)
        {
            double newStart = SnapRound(BeatFromX(e.X) - _dragStartOffsetBeats);
            int newMidi = InputPitch(MidiFromY(e.Y));
            var group = _dragGroupOrigins.Values;
            double dBeat = Math.Max(newStart - _dragOriginStart, -group.Min(n => n.Start));
            int dMidi = Math.Clamp(newMidi - _dragOriginMidi, MinMidi - group.Min(n => n.Midi), MaxMidi - group.Max(n => n.Midi));
            newStart = _dragOriginStart + dBeat;
            newMidi = _dragOriginMidi + dMidi;

            if (Math.Abs(newStart - _dragNote.StartBeat) > 0.001 || newMidi != _dragNote.Midi)
            {
                if (_dragSnapshot != null)
                {
                    PushUndo(_dragSnapshot, "Move");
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
            double newDur = Math.Max(_snapBeats, snappedEnd - _dragNote.StartBeat);
            if (Math.Abs(newDur - _dragNote.DurationBeats) > 0.001)
            {
                if (_dragSnapshot != null)
                {
                    PushUndo(_dragSnapshot, "Resize");
                    _dragSnapshot = null;
                }
                _dragNote.DurationBeats = newDur;
                HoverInfoChanged?.Invoke(F("{0} · {1:0.##} beat(s) · {2:0.00} s", _dragNote.Label, newDur, newDur * (60.0 / _bpm)));
                Invalidate();
            }
            return;
        }

        // Hover readout
        if (vp.Contains(e.Location))
        {
            int midi = MidiFromY(e.Y);
            double beat = SnapFloor(BeatFromX(e.X));
            if (Tool == RollTool.Draw) midi = InputPitch(midi);
            if (midi != _hoverMidi || Math.Abs(beat - _hoverBeat) > 0.001)
            {
                _hoverMidi = midi;
                _hoverBeat = beat;
                HoverInfoChanged?.Invoke(FormatNoteInfo(midi, beat));
                Invalidate();
            }

            var hit = HitTestNote(e.Location, out bool isResize);
            Cursor = Tool == RollTool.Slice ? Cursors.VSplit : hit == null ? (Tool == RollTool.Select ? Cursors.Arrow : Cursors.Cross)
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
                HoverInfoChanged?.Invoke($"{NoteNaming.Of(midi)} · {hz:0.0} Hz");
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
        if (_dragMode == DragMode.Range) SetLoop(BeatRange.Between(_loopAnchor, SnapRound(BeatFromX(e.X)), TotalBeats));
        if (_dragMode == DragMode.RulerScrub) PlayheadSeek?.Invoke(_playheadBeat);
        if (_dragMode is DragMode.Move or DragMode.Resize && _dragNote != null && _dragSnapshot == null)
        {
            foreach (var n in _selected.ToList())
                EnforceMonophonic(n);
            _stepCursorBeat = TotalBeats;
            EnsureGridCapacity();
            NotesChanged?.Invoke();
        }
        _dragMode = DragMode.None;
        _dragNote = null;
        _dragGroupOrigins = null;
        _dragSnapshot = null;
        _marqueeRect = Rectangle.Empty;
        _pressedKeyMidi = -1;
        SelectionChanged?.Invoke();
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
            double fit = Math.Max(1, GridViewport.Width - 16) / Math.Max(4, TotalBeats + 1);
            _beatWidth = Math.Clamp(_beatWidth * (step < 0 ? 1.2 : 1 / 1.2), Math.Min(8, fit), 160);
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
        while (subStep * _beatWidth < 4) subStep *= 2;
        double startBeat = Math.Floor(_scrollX / _beatWidth / subStep) * subStep;
        double endBeat = Math.Ceiling((_scrollX + vp.Width) / _beatWidth);
        for (double b = startBeat; b <= endBeat; b += subStep)
        {
            int x = KeyWidth + (int)Math.Round(b * _beatWidth) - _scrollX;
            if (x < vp.Left || x > vp.Right) continue;

            bool isBeat = Math.Abs(b % 1.0) < 0.001;
            using var vPen = new Pen(isBeat ? Theme.GridBeat : Theme.GridSub, 1f);
            g.DrawLine(vPen, x, vp.Top, x, vp.Bottom);
        }
        // Bar lines follow the time signature, after the pickup.
        using (var barPen = new Pen(Theme.GridBar, 1f))
        {
            foreach (var (barBeat, _) in BarLines(startBeat, endBeat))
            {
                int barX = KeyWidth + (int)Math.Round(barBeat * _beatWidth) - _scrollX;
                if (barX >= vp.Left && barX <= vp.Right) g.DrawLine(barPen, barX, vp.Top, barX, vp.Bottom);
            }
        }

        PaintPhraseLayers(g, vp);

        // Melody end marker line
        if (TotalBeats > 0)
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
        if (Tool == RollTool.Draw && _dragMode == DragMode.None && _hoverMidi >= MinMidi && _hoverBeat >= 0 && !ModifierKeys.HasFlag(Keys.Shift))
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
            if (TooShort(note)) fill = Color.FromArgb(251, 191, 36);
            else if (ColorByPitch && !isPlayingNow) fill = PitchColor(note.Midi, isSelected);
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

        if (_transformPreview != null)
        {
            using var previewPen = new Pen(Theme.TextPrimary, 1.5f) { DashStyle = DashStyle.Dash };
            foreach (var n in _transformPreview) g.DrawRectangle(previewPen, NoteRect(n));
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
        if (LoopRegion is { } loop)
        {
            int left = KeyWidth + (int)Math.Round(loop.Start * _beatWidth) - _scrollX;
            int span = Math.Max(1, (int)Math.Round(loop.Length * _beatWidth));
            using var band = new SolidBrush(Color.FromArgb(56, Theme.Accent));
            using var mark = new SolidBrush(Theme.Accent);
            g.FillRectangle(band, left, 0, span, RulerHeight);
            g.FillRectangle(mark, left, 0, span, 3);
        }
        int firstBeat = (int)Math.Floor(_scrollX / _beatWidth);
        int lastBeat = (int)Math.Ceiling((_scrollX + rulerRect.Width) / _beatWidth);
        int stride = 1;
        while (_beatWidth * stride < 9) stride *= 2;
        for (int b = firstBeat / stride * stride; b <= lastBeat; b += stride)
        {
            // Bar lines and their numbers follow below.
            if (IsBarLine(b)) continue;
            int x = KeyWidth + (int)Math.Round(b * _beatWidth) - _scrollX;
            using var tickPen = new Pen(Theme.GridBeat, 1f);
            g.DrawLine(tickPen, x, 16, x, RulerHeight - 1);
            if (_beatWidth >= 50)
            {
                TextRenderer.DrawText(g, $"{BeatInBar(b)}", Theme.UiSmall,
                    new Rectangle(x + 3, 12, 18, 14), Theme.TextHint,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            }
        }

        // Bars follow the time signature and are numbered as on the sheet: a pickup is bar 0, left unnumbered.
        int labelEvery = Math.Max(1, (int)Math.Ceiling(stride * 4 / _signature.BarBeats - 1e-9));
        using (var barTick = new Pen(Theme.GridBar, 1f))
        {
            foreach (var (barBeat, barNumber) in BarLines(firstBeat, lastBeat))
            {
                int x = KeyWidth + (int)Math.Round(barBeat * _beatWidth) - _scrollX;
                g.DrawLine(barTick, x, 3, x, RulerHeight - 1);
                if (barNumber == 0 || (barNumber - 1) % labelEvery != 0) continue;
                double sec = barBeat * (60.0 / _bpm);
                TextRenderer.DrawText(g, $"{barNumber}", Theme.UiSmallBold,
                    new Rectangle(x + 4, 2, 24, 14), Theme.TextSecondary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                if (_beatWidth >= 32)
                {
                    TextRenderer.DrawText(g, $"{sec:0.0}s", Theme.MonoCaption,
                        new Rectangle(x + 4, 14, 38, 12), Theme.TextHint,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                }
            }
        }

        // End marker pill on ruler
        if (TotalBeats > 0)
        {
            int endX = KeyWidth + (int)Math.Round(TotalBeats * _beatWidth) - _scrollX;
            if (endX >= rulerRect.Left && endX <= rulerRect.Right)
            {
                var badge = new Rectangle(endX - 1, 2, 28, 13);
                using var eb = new SolidBrush(Theme.BgControl);
                using var ep = new Pen(Theme.BorderStrong, 1f);
                g.FillRectangle(eb, badge);
                g.DrawRectangle(ep, badge);
                TextRenderer.DrawText(g, T("END"), Theme.SmallBadge,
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
            bool inSweetSpot = midi >= SweetSpotLow && midi <= SweetSpotHigh;

            var keyFill = active
                ? Theme.Accent
                : (black ? Color.FromArgb(24, 24, 24) : (midi == _hoverMidi ? Color.FromArgb(234, 234, 234) : Color.FromArgb(206, 206, 206)));

            var rect = new Rectangle(0, y, KeyWidth - 1, _rowHeight - 1);
            using (var kb = new SolidBrush(keyFill))
                g.FillRectangle(kb, rect);

            // An active black key is filled completely so its label stays legible.
            if (black && !active)
            {
                using var inset = new SolidBrush(Color.FromArgb(40, 40, 40));
                g.FillRectangle(inset, 0, y, KeyWidth - 19, _rowHeight - 1);
            }

            // Sweet-spot stripe: the buzzer's loudest octave, C5–C6 until a calibration measures another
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
                string label = NoteNaming.Of(midi);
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
        TextRenderer.DrawText(g, T("PIANO"), Theme.UiSmallBold, new Rectangle(0, 0, KeyWidth, RulerHeight),
            Theme.TextHint, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        using var borderPen = new Pen(Theme.Border, 1f);
        g.DrawLine(borderPen, KeyWidth - 1, 0, KeyWidth - 1, Height);
        g.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);

        // 7. Interactive Scrollbars
        DrawScrollBars(g);

        // 8. Empty-State Guidance
        if (_notes.Count == 0)
        {
            string hint = T("Draw a note  ·  Drag its edge to resize  ·  Double-click for details  ·  Shift+drag to select\nPC keyboard (Z-M, Q-I) plays notes live  ·  Enable STEP to record note by note");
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
