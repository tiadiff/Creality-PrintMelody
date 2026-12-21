using PrinterMelody.Core;

namespace PrinterMelody.App;

/// <summary>
/// Interactive monophonic dark-theme Piano Roll DAW control tailored for 3D printer PWM buzzers.
/// Click keys to audition, click grid to place notes, drag body to move, drag right edge to resize, right-click to delete.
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

    private const int KeyWidth = 62;
    private const int RulerHeight = 26;
    private const int ScrollBarSize = 10;
    private const int ResizeHandlePx = 8;

    private int _rowHeight = 18;
    private double _beatWidth = 64.0;
    private double _snapBeats = 0.5;
    private int _totalBeats = 24;

    private int _scrollX;
    private int _scrollY;

    private readonly List<RollNote> _notes = new();
    private readonly Stack<List<RollNote>> _undoStack = new();
    private RollNote? _selected;

    private double _playheadBeat = -1;
    private int _pressedKeyMidi = -1;
    private int _hoverMidi = -1;
    private double _hoverBeat = -1;

    private enum DragMode { None, Move, Resize, KeyPress, RulerScrub }
    private DragMode _dragMode = DragMode.None;
    private RollNote? _dragNote;
    private double _dragStartOffsetBeats;
    private int _dragLastAuditionMidi = -1;
    private List<RollNote>? _dragSnapshot;

    public event Action? NotesChanged;
    public event Action<string, int>? NoteAudition;
    public event Action<string>? HoverInfoChanged;
    public event Action<double>? PlayheadSeek;

    public double SnapBeats
    {
        get => _snapBeats;
        set { _snapBeats = Math.Clamp(value, 0.25, 2.0); Invalidate(); }
    }

    public int NoteCount => _notes.Count;
    public bool CanUndo => _undoStack.Count > 0;
    public bool HasSelection => _selected != null;

    public double PlayheadBeat
    {
        get => _playheadBeat;
        set
        {
            if (Math.Abs(_playheadBeat - value) < 0.001) return;
            _playheadBeat = value;
            if (value >= 0)
            {
                // Auto-scroll gently to follow playhead
                int viewW = GridViewport.Width;
                int px = (int)(value * _beatWidth);
                if (px > _scrollX + viewW - 40)
                    _scrollX = Math.Max(0, px - 80);
                else if (px < _scrollX)
                    _scrollX = Math.Max(0, px - 20);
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

        // Center vertically around C5–G5 sweet spot on startup
        _scrollY = Math.Max(0, (MaxMidi - 82) * _rowHeight);
    }

    private Rectangle GridViewport => new(
        KeyWidth,
        RulerHeight,
        Math.Max(1, Width - KeyWidth - ScrollBarSize),
        Math.Max(1, Height - RulerHeight - ScrollBarSize));

    private int ContentWidth => (int)Math.Ceiling(_totalBeats * _beatWidth);
    private int ContentHeight => PitchCount * _rowHeight;

    private static bool IsBlackKey(int midi)
    {
        int n = midi % 12;
        return n is 1 or 3 or 6 or 8 or 10;
    }

    private void PushUndo()
    {
        _undoStack.Push(_notes.Select(n => n.Clone()).ToList());
        if (_undoStack.Count > 60)
        {
            var items = _undoStack.Take(50).Reverse().ToList();
            _undoStack.Clear();
            foreach (var item in items) _undoStack.Push(item);
        }
    }

    public void Undo()
    {
        if (_undoStack.Count == 0) return;
        _notes.Clear();
        _notes.AddRange(_undoStack.Pop());
        _selected = null;
        EnsureGridCapacity();
        Invalidate();
        NotesChanged?.Invoke();
    }

    public void ClearAll()
    {
        if (_notes.Count == 0) return;
        PushUndo();
        _notes.Clear();
        _selected = null;
        _scrollX = 0;
        Invalidate();
        NotesChanged?.Invoke();
    }

    public void DeleteSelected()
    {
        if (_selected == null) return;
        PushUndo();
        _notes.Remove(_selected);
        _selected = null;
        Invalidate();
        NotesChanged?.Invoke();
    }

    public void Transpose(int semitones, bool selectedOnly)
    {
        if (_notes.Count == 0) return;
        var targets = selectedOnly && _selected != null ? new[] { _selected } : _notes.ToArray();
        if (targets.Length == 0) return;

        PushUndo();
        foreach (var n in targets)
            n.Midi = Math.Clamp(n.Midi + semitones, MinMidi, MaxMidi);

        if (targets.Length == 1)
            NoteAudition?.Invoke(targets[0].Name, targets[0].Octave);

        Invalidate();
        NotesChanged?.Invoke();
    }

    public void LoadFromMelody(Melody melody)
    {
        _notes.Clear();
        _undoStack.Clear();
        _selected = null;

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
                    _notes.Add(new RollNote
                    {
                        Midi = midi,
                        StartBeat = cursor,
                        DurationBeats = dur,
                    });
                }
            }
            cursor += dur;
        }

        _scrollX = 0;
        EnsureGridCapacity();

        // Center vertically on loaded melody
        if (_notes.Count > 0)
        {
            double avgMidi = _notes.Average(n => n.Midi);
            int targetRow = MaxMidi - (int)Math.Round(avgMidi);
            _scrollY = Math.Max(0, (targetRow * _rowHeight) - (GridViewport.Height / 2));
        }

        ClampScroll();
        Invalidate();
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
        double maxEnd = _notes.Count > 0 ? _notes.Max(n => n.EndBeat) : 0;
        int needed = Math.Max(16, (int)Math.Ceiling((maxEnd + 8) / 4.0) * 4);
        _totalBeats = needed;
        ClampScroll();
    }

    /// <summary>Enforces monophonic buzzer rule by removing/trimming notes that overlap the given span.</summary>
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
            }
            else if (other.StartBeat < active.StartBeat && other.EndBeat > active.StartBeat)
            {
                other.DurationBeats = active.StartBeat - other.StartBeat;
                if (other.DurationBeats < 0.24) _notes.RemoveAt(i);
            }
            else
            {
                double newStart = active.EndBeat;
                other.DurationBeats = other.EndBeat - newStart;
                other.StartBeat = newStart;
                if (other.DurationBeats < 0.24) _notes.RemoveAt(i);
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
                isResizeEdge = pt.X >= r.Right - ResizeHandlePx && r.Width >= 18;
                return _notes[i];
            }
        }
        return null;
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
        else if (e.KeyCode == Keys.Up && _selected != null)
        {
            Transpose(1, selectedOnly: !e.Shift);
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Down && _selected != null)
        {
            Transpose(-1, selectedOnly: !e.Shift);
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        var vp = GridViewport;

        // 1. Piano key press
        if (e.X < KeyWidth && e.Y >= RulerHeight && e.Y < Height - ScrollBarSize && e.Button == MouseButtons.Left)
        {
            int midi = MidiFromY(e.Y);
            _pressedKeyMidi = midi;
            _dragMode = DragMode.KeyPress;
            NoteAudition?.Invoke(Melody.NoteNames[midi % 12], (midi / 12) - 1);
            Invalidate();
            return;
        }

        // 2. Ruler scrub
        if (e.X >= KeyWidth && e.Y < RulerHeight && e.Button == MouseButtons.Left)
        {
            double beat = SnapRound(BeatFromX(e.X));
            _dragMode = DragMode.RulerScrub;
            PlayheadSeek?.Invoke(beat);
            Invalidate();
            return;
        }

        // 3. Grid interaction
        if (!vp.Contains(e.Location)) return;

        var hit = HitTestNote(e.Location, out bool isResize);
        if (e.Button == MouseButtons.Right)
        {
            if (hit != null)
            {
                PushUndo();
                _notes.Remove(hit);
                if (ReferenceEquals(_selected, hit)) _selected = null;
                Invalidate();
                NotesChanged?.Invoke();
            }
            return;
        }

        if (e.Button != MouseButtons.Left) return;

        if (hit != null)
        {
            _selected = hit;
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
                NoteAudition?.Invoke(hit.Name, hit.Octave);
            }
            Invalidate();
            return;
        }

        // Place new note on empty cell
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
        _selected = created;
        _dragNote = created;
        _dragMode = DragMode.Resize;
        _dragSnapshot = null; // undo already pushed
        _dragLastAuditionMidi = newMidi;
        EnsureGridCapacity();
        NoteAudition?.Invoke(created.Name, created.Octave);
        Invalidate();
        NotesChanged?.Invoke();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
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

        if (_dragMode == DragMode.Move && _dragNote != null)
        {
            double newStart = SnapRound(BeatFromX(e.X) - _dragStartOffsetBeats);
            int newMidi = MidiFromY(e.Y);
            if (Math.Abs(newStart - _dragNote.StartBeat) > 0.001 || newMidi != _dragNote.Midi)
            {
                if (_dragSnapshot != null)
                {
                    _undoStack.Push(_dragSnapshot);
                    _dragSnapshot = null;
                }
                _dragNote.StartBeat = Math.Max(0, newStart);
                _dragNote.Midi = newMidi;
                if (newMidi != _dragLastAuditionMidi)
                {
                    _dragLastAuditionMidi = newMidi;
                    NoteAudition?.Invoke(_dragNote.Name, _dragNote.Octave);
                }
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
                    _dragSnapshot = null;
                }
                _dragNote.DurationBeats = newDur;
                Invalidate();
            }
            return;
        }

        // Hover feedback & cursor
        if (GridViewport.Contains(e.Location))
        {
            int midi = MidiFromY(e.Y);
            double beat = SnapFloor(BeatFromX(e.X));
            if (midi != _hoverMidi || Math.Abs(beat - _hoverBeat) > 0.001)
            {
                _hoverMidi = midi;
                _hoverBeat = beat;
                HoverInfoChanged?.Invoke($"{Melody.NoteNames[midi % 12]}{(midi / 12) - 1} · Beat {beat + 1:0.##}");
                Invalidate();
            }

            var hit = HitTestNote(e.Location, out bool isResize);
            Cursor = hit == null ? Cursors.Cross : (isResize ? Cursors.SizeWE : Cursors.Hand);
        }
        else if (e.X < KeyWidth && e.Y >= RulerHeight && e.Y < Height - ScrollBarSize)
        {
            Cursor = Cursors.Hand;
            int midi = MidiFromY(e.Y);
            if (midi != _hoverMidi)
            {
                _hoverMidi = midi;
                HoverInfoChanged?.Invoke($"{Melody.NoteNames[midi % 12]}{(midi / 12) - 1} · {Melody.Frequency(Melody.NoteNames[midi % 12], (midi / 12) - 1):0.0} Hz");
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
            EnforceMonophonic(_dragNote);
            EnsureGridCapacity();
            NotesChanged?.Invoke();
        }
        _dragMode = DragMode.None;
        _dragNote = null;
        _dragSnapshot = null;
        _pressedKeyMidi = -1;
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
            _beatWidth = Math.Clamp(_beatWidth + (step < 0 ? 12 : -12), 28, 128);
            ClampScroll();
        }
        else if (ModifierKeys.HasFlag(Keys.Shift))
        {
            _scrollX += step * 80;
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
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Theme.BgCanvas);

        var vp = GridViewport;

        // 1. Piano roll background rows & grid
        g.SetClip(vp);
        for (int row = 0; row < PitchCount; row++)
        {
            int midi = MaxMidi - row;
            int y = RulerHeight + row * _rowHeight - _scrollY;
            if (y + _rowHeight < vp.Top || y > vp.Bottom) continue;

            var rowColor = midi == _hoverMidi
                ? Color.FromArgb(30, 30, 30)
                : (IsBlackKey(midi) ? Theme.BgCanvasAlt : Theme.BgCanvas);
            using var rowBrush = new SolidBrush(rowColor);
            g.FillRectangle(rowBrush, vp.Left, y, vp.Width, _rowHeight);

            using var linePen = new Pen(midi % 12 == 0 ? Theme.BorderStrong : Theme.GridSub, 1f);
            g.DrawLine(linePen, vp.Left, y + _rowHeight - 1, vp.Right, y + _rowHeight - 1);
        }

        // Vertical beat / sub-beat / bar lines
        double subStep = _snapBeats;
        double startBeat = Math.Floor(_scrollX / _beatWidth / subStep) * subStep;
        double endBeat = Math.Ceiling((_scrollX + vp.Width) / _beatWidth);
        for (double b = startBeat; b <= endBeat; b += subStep)
        {
            int x = KeyWidth + (int)Math.Round(b * _beatWidth) - _scrollX;
            if (x < vp.Left || x > vp.Right) continue;

            bool isBar = Math.Abs(b % 4.0) < 0.001;
            bool isBeat = Math.Abs(b % 1.0) < 0.001;
            var penColor = isBar ? Theme.GridBar : (isBeat ? Theme.GridBeat : Theme.GridSub);
            using var vPen = new Pen(penColor, 1f);
            g.DrawLine(vPen, x, vp.Top, x, vp.Bottom);
        }

        // 2. Notes
        foreach (var note in _notes)
        {
            var r = NoteRect(note);
            if (r.Right < vp.Left || r.Left > vp.Right || r.Bottom < vp.Top || r.Top > vp.Bottom) continue;

            bool isPlayingNow = _playheadBeat >= note.StartBeat && _playheadBeat < note.EndBeat;
            bool isSelected = ReferenceEquals(note, _selected);

            var fill = isPlayingNow
                ? Theme.AccentHover
                : (isSelected ? Color.FromArgb(24, 210, 148) : Theme.Accent);
            var border = isSelected ? Theme.TextPrimary : (isPlayingNow ? Theme.TextPrimary : Theme.AccentDark);

            using var path = DarkButton.RoundedRect(r, 4);
            using var brush = new SolidBrush(fill);
            using var pen = new Pen(border, isSelected ? 1.5f : 1f);
            g.FillPath(brush, path);
            g.DrawPath(pen, path);

            // Resize grip cue on right edge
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

        // 3. Playhead line in grid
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

        // 4. Top Ruler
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
            g.DrawLine(tickPen, x, isBar ? 4 : 16, x, RulerHeight - 1);

            if (isBar)
            {
                int barNum = (b / 4) + 1;
                TextRenderer.DrawText(g, $"{barNum}", Theme.UiSmallBold,
                    new Rectangle(x + 4, 4, 30, 18), Theme.TextSecondary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            }
            else if (_beatWidth >= 44)
            {
                TextRenderer.DrawText(g, $"{(b % 4) + 1}", Theme.UiSmall,
                    new Rectangle(x + 3, 11, 20, 14), Theme.TextHint,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            }
        }

        // Playhead triangle on ruler
        if (_playheadBeat >= 0)
        {
            int px = KeyWidth + (int)Math.Round(_playheadBeat * _beatWidth) - _scrollX;
            Point[] tri = { new(px - 5, RulerHeight - 9), new(px + 5, RulerHeight - 9), new(px, RulerHeight - 1) };
            using var tb = new SolidBrush(Theme.Accent);
            g.FillPolygon(tb, tri);
        }
        g.ResetClip();

        // 5. Left Piano Keyboard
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

            var keyFill = active
                ? Theme.Accent
                : (black ? Color.FromArgb(24, 24, 24) : (midi == _hoverMidi ? Color.FromArgb(232, 232, 232) : Color.FromArgb(210, 210, 210)));

            var rect = new Rectangle(0, y, KeyWidth - 1, _rowHeight - 1);
            using (var kb = new SolidBrush(keyFill))
                g.FillRectangle(kb, rect);

            if (black)
            {
                using var inset = new SolidBrush(Color.FromArgb(40, 40, 40));
                g.FillRectangle(inset, 0, y, KeyWidth - 18, _rowHeight - 1);
            }

            if (isC || active || midi == _hoverMidi)
            {
                string label = $"{Melody.NoteNames[midi % 12]}{(midi / 12) - 1}";
                var fg = active ? Theme.AccentText : (black ? Theme.TextSecondary : Color.FromArgb(24, 24, 24));
                TextRenderer.DrawText(g, label, isC ? Theme.UiSmallBold : Theme.UiSmall,
                    new Rectangle(4, y, KeyWidth - 8, _rowHeight), fg,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }
        g.ResetClip();

        // Divider lines & top-left corner cell
        using (var topLeftBrush = new SolidBrush(Theme.BgSurface))
            g.FillRectangle(topLeftBrush, 0, 0, KeyWidth, RulerHeight);
        TextRenderer.DrawText(g, "PIANO", Theme.UiSmallBold, new Rectangle(0, 0, KeyWidth, RulerHeight),
            Theme.TextHint, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        using var borderPen = new Pen(Theme.Border, 1f);
        g.DrawLine(borderPen, KeyWidth - 1, 0, KeyWidth - 1, Height);
        g.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);

        // 6. Subtle Dark Scrollbar Tracks
        DrawScrollIndicators(g, vp);

        // 7. Empty-state onboarding hint right in the center
        if (_notes.Count == 0)
        {
            string hint = "Click on the grid to place notes  ·  Drag right edge to resize  ·  Right-click to delete  ·  Or pick a Preset above";
            TextRenderer.DrawText(g, hint, Theme.UiFont, vp, Theme.TextHint,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
        }
    }

    private void DrawScrollIndicators(Graphics g, Rectangle vp)
    {
        // Horizontal track
        var hTrack = new Rectangle(vp.Left, vp.Bottom, vp.Width, ScrollBarSize);
        using (var bg = new SolidBrush(Theme.BgSurface))
            g.FillRectangle(bg, hTrack);

        if (ContentWidth > vp.Width)
        {
            double ratio = vp.Width / (double)ContentWidth;
            int thumbW = Math.Max(28, (int)(hTrack.Width * ratio));
            int thumbX = hTrack.Left + (int)((_scrollX / (double)(ContentWidth - vp.Width)) * (hTrack.Width - thumbW));
            using var path = DarkButton.RoundedRect(new Rectangle(thumbX, hTrack.Top + 2, thumbW, ScrollBarSize - 4), 3);
            using var tb = new SolidBrush(Theme.BorderStrong);
            g.FillPath(tb, path);
        }

        // Vertical track
        var vTrack = new Rectangle(vp.Right, vp.Top, ScrollBarSize, vp.Height);
        using (var bg = new SolidBrush(Theme.BgSurface))
            g.FillRectangle(bg, vTrack);

        if (ContentHeight > vp.Height)
        {
            double ratio = vp.Height / (double)ContentHeight;
            int thumbH = Math.Max(28, (int)(vTrack.Height * ratio));
            int thumbY = vTrack.Top + (int)((_scrollY / (double)(ContentHeight - vp.Height)) * (vTrack.Height - thumbH));
            using var path = DarkButton.RoundedRect(new Rectangle(vTrack.Left + 2, thumbY, ScrollBarSize - 4, thumbH), 3);
            using var tb = new SolidBrush(Theme.BorderStrong);
            g.FillPath(tb, path);
        }

        // Bottom-right corner
        using var cb = new SolidBrush(Theme.BgSurface);
        g.FillRectangle(cb, vp.Right, vp.Bottom, ScrollBarSize, ScrollBarSize);
    }
}
