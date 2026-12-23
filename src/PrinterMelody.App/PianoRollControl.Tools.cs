using System.Drawing.Drawing2D;
using PrinterMelody.Core;

using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.App;

internal enum RollTool { Draw, Select, Slice }
internal enum PhraseEdit { Up, Down, OctaveUp, OctaveDown, Faster, Slower, Reverse, Quantize, Conform, Legato, Shorten, Invert, Swing, SweetSpot }

internal sealed partial class PianoRollControl
{
    private double _loopAnchor;
    private BeatRange? _loop;
    private List<RollNote> _reference = new();
    public event Action? SelectionChanged;
    public event Action<BeatRange?>? LoopChanged;
    public event Action<string>? Hint;
    public event Action? EditNoteRequested;
    public event Action<Point>? MenuRequested;
    public RollTool Tool { get; set; }

    private bool _colorByPitch = true;
    public bool ColorByPitch
    {
        get => _colorByPitch;
        set { _colorByPitch = value; Invalidate(); }
    }

    /// <summary>One hue per pitch class, light enough for the dark note labels.</summary>
    internal static Color PitchColor(int midi, bool bright)
    {
        double hue = (midi % 12) * 30.0 / 60.0, value = bright ? 1.0 : 0.86, saturation = 0.52;
        double chroma = value * saturation, x = chroma * (1 - Math.Abs(hue % 2 - 1)), m = value - chroma;
        (double r, double g, double b) = (int)hue switch
        {
            0 => (chroma, x, 0.0), 1 => (x, chroma, 0.0), 2 => (0.0, chroma, x),
            3 => (0.0, x, chroma), 4 => (x, 0.0, chroma), _ => (chroma, 0.0, x),
        };
        return Color.FromArgb((int)((r + m) * 255), (int)((g + m) * 255), (int)((b + m) * 255));
    }

    /// <summary>The English name, which is also the undo label; menus translate it when they show it.</summary>
    internal static string Describe(PhraseEdit edit) => edit switch
    {
        PhraseEdit.Up => "Semitone up", PhraseEdit.Down => "Semitone down",
        PhraseEdit.OctaveUp => "Octave up", PhraseEdit.OctaveDown => "Octave down",
        PhraseEdit.Faster => "Double speed", PhraseEdit.Slower => "Half speed",
        PhraseEdit.Conform => "Fit to scale", PhraseEdit.Shorten => "Staccato",
        PhraseEdit.Invert => "Invert pitches", PhraseEdit.SweetSpot => "Centre in sweet spot",
        PhraseEdit.Reverse => "Reverse", PhraseEdit.Quantize => "Snap to grid",
        PhraseEdit.Legato => "Legato", PhraseEdit.Swing => "Swing",
        _ => edit.ToString(),
    };
    public bool LockScale { get; set; }
    public bool Follow { get; set; } = true;
    public bool ShowReference { get; set; }
    public int SelectionCount => _selected.Count;
    public bool HasClipboard => _clipboard.Count > 0;
    public RollNote? SingleNote => _selected.Count == 1 ? _selected[0].Clone() : null;
    public BeatRange? Selection => _selected.Count == 0 ? null :
        new BeatRange(_selected.Min(n => n.StartBeat), _selected.Max(n => n.EndBeat));
    public BeatRange? LoopRegion => _loop is { } r ? BeatRange.Between(r.Start, r.End, TotalBeats) : null;
    public BeatRange ViewportBeats => new(_scrollX / _beatWidth, (_scrollX + GridViewport.Width) / _beatWidth);
    public IReadOnlyList<RollNote> Timeline => _notes;
    public bool IsScrubbing => _dragMode is DragMode.RulerScrub or DragMode.Range;

    /// <summary>Dragging near an edge scrolls the grid so notes can travel beyond the visible area.</summary>
    private void AutoScrollAt(Point point, Rectangle view)
    {
        int edge = LogicalToDeviceUnits(24);
        int dx = point.X > view.Right - edge ? LogicalToDeviceUnits(14) : point.X < view.Left + edge ? -LogicalToDeviceUnits(14) : 0;
        int dy = point.Y > view.Bottom - edge ? _rowHeight / 2 : point.Y < view.Top + edge ? -_rowHeight / 2 : 0;
        if (dx == 0 && dy == 0) return;
        if (dx > 0) EnsureGridCapacity();
        int x = _scrollX, y = _scrollY;
        _scrollX += dx;
        _scrollY += dy;
        ClampScroll();
        if (x != _scrollX || y != _scrollY) Invalidate();
    }

    public Rectangle RulerScreenBounds =>
        RectangleToScreen(new Rectangle(KeyWidth, 0, Math.Max(1, Width - KeyWidth - ScrollBarSize), RulerHeight));

    public void SelectPitch(int midi)
    {
        _selected.Clear();
        _selected.AddRange(_notes.Where(n => n.Midi == midi));
        SelectionChanged?.Invoke();
        Invalidate();
    }

    public void SelectNone()
    {
        _selected.Clear();
        SelectionChanged?.Invoke();
        Invalidate();
    }

    public void SelectSpan(BeatRange span)
    {
        _selected.Clear();
        _selected.AddRange(_notes.Where(n => n.StartBeat < span.End && n.EndBeat > span.Start));
        SelectionChanged?.Invoke();
        Invalidate();
    }

    public void SetLoop(BeatRange? span)
    {
        _loop = span is { } r ? BeatRange.Between(r.Start, r.End, TotalBeats) : null;
        LoopChanged?.Invoke(_loop);
        Invalidate();
    }

    public double BeatUnderPointer(int x) => SnapRound(BeatFromX(x));
    public void Seek(double beat) => PlayheadSeek?.Invoke(Math.Min(TotalBeats, SnapRound(beat)));

    public void PanTo(double beat)
    {
        _scrollX = (int)Math.Round(beat * _beatWidth - GridViewport.Width / 2.0);
        ClampScroll();
        Invalidate();
    }

    public void ZoomToSelection()
    {
        if (Selection is not { } span) { FitToMelody(); return; }
        _beatWidth = Math.Min(280, Math.Max(1, GridViewport.Width - 32) / span.Length);
        int center = (int)Math.Round(_selected.Average(n => n.Midi));
        _scrollY = (MaxMidi - center) * _rowHeight - GridViewport.Height / 2;
        PanTo((span.Start + span.End) * 0.5);
    }

    public void SetReference(Melody? melody)
    {
        _reference.Clear();
        double beat = 0;
        if (melody != null)
        {
            foreach (var n in melody.Notes)
            {
                if (!n.IsRest) _reference.Add(new RollNote
                {
                    Midi = (n.Octave + 1) * 12 + Array.IndexOf(Melody.NoteNames, n.Name.ToUpperInvariant()),
                    StartBeat = beat, DurationBeats = n.Beats,
                });
                beat += n.Beats;
            }
        }
        Invalidate();
    }

    private int NearestInScale(int midi)
    {
        for (int distance = 0; distance < 12; distance++)
        {
            if (midi + distance <= MaxMidi && IsInScale(midi + distance)) return midi + distance;
            if (midi - distance >= MinMidi && IsInScale(midi - distance)) return midi - distance;
        }
        return midi;
    }

    private int InputPitch(int midi) => LockScale ? NearestInScale(midi) : midi;

    /// <summary>The buzzer's loudest octave: marked on the keyboard and the target of Centre in sweet spot.</summary>
    internal int SweetSpotLow { get; private set; } = MelodyCheck.SweetLow;

    internal int SweetSpotHigh { get; private set; } = MelodyCheck.SweetHigh;

    internal void SetSweetSpot(int low, int high)
    {
        (SweetSpotLow, SweetSpotHigh) = (low, high);
        Invalidate();
    }

    private bool Reject(string reason)
    {
        Hint?.Invoke(reason);
        return false;
    }

    private bool ReplaceNotes(IEnumerable<RollNote> source, RollNote[] proposed, bool keepSelection, bool preview = false, string label = "Edit")
    {
        var removed = source.ToHashSet();
        var result = _notes.Where(n => !removed.Contains(n)).Concat(proposed).OrderBy(n => n.StartBeat).ToArray();
        double end = 0;
        foreach (var note in result)
        {
            if (note.Midi is < MinMidi or > MaxMidi || note.StartBeat < -1e-8 || note.DurationBeats < 0.0001 ||
                !double.IsFinite(note.EndBeat) || note.StartBeat < end - 1e-8 || note.EndBeat + _trailingRestBeats > 16384)
                return !preview && Reject("Unchanged · notes would overlap or exceed the editor range. Try a finer grid.");
            end = note.EndBeat;
        }
        if (preview)
        {
            _transformPreview = proposed;
            Invalidate();
            return true;
        }
        PushUndo(label: label);
        double previousTotal = TotalBeats;
        double previousEnd = LastNoteEnd;
        _notes.Clear();
        _notes.AddRange(result);
        // As with AddNote: music extended into a final rest consumes it instead of lengthening the slot.
        if (_trailingRestBeats > 0 && LastNoteEnd > previousEnd)
            _trailingRestBeats = Math.Max(0, previousTotal - LastNoteEnd);
        _selected.Clear();
        if (keepSelection) _selected.AddRange(proposed);
        _stepCursorBeat = TotalBeats;
        EnsureGridCapacity();
        Invalidate();
        NotesChanged?.Invoke();
        return true;
    }

    public bool EditSingle(int midi, double start, double duration)
    {
        if (_selected.Count != 1) return Reject("Select one note to edit its properties.");
        return ReplaceNotes(_selected, [new RollNote { Midi = midi, StartBeat = start, DurationBeats = duration }], true, label: "Note properties");
    }

    public bool SliceAt(double beat)
    {
        var note = _notes.FirstOrDefault(n => n.StartBeat + 0.0001 <= beat && n.EndBeat - 0.0001 >= beat);
        if (note == null) return Reject("Split inside a note. Use a finer grid or hold Ctrl for a free cut.");
        var left = note.Clone();
        var right = note.Clone();
        left.DurationBeats = beat - note.StartBeat;
        right.StartBeat = beat;
        right.DurationBeats = note.EndBeat - beat;
        return ReplaceNotes([note], [left, right], true, label: "Slice");
    }

    public bool JoinSelected()
    {
        if (_selected.Count < 2 || Selection is not { } span) return Reject("Select two or more notes of one pitch to tie.");
        if (_selected.Any(n => n.Midi != _selected[0].Midi)) return Reject("Only notes with the same pitch can be tied.");
        return ReplaceNotes(_selected, [new RollNote { Midi = _selected[0].Midi, StartBeat = span.Start, DurationBeats = span.Length }], true, label: "Tie");
    }

    public bool ApplyPhraseEdit(PhraseEdit edit, bool preview = false)
    {
        if (_notes.Count == 0) return !preview && Reject("Add a note first.");
        bool scoped = HasSelection;
        if (!scoped && !preview)
        {
            if (edit == PhraseEdit.Reverse) { ReverseMelody(); return true; }
            if (edit is PhraseEdit.Faster or PhraseEdit.Slower)
            {
                StretchMelody(edit == PhraseEdit.Faster ? 0.5 : 2);
                return true;
            }
        }
        if (edit == PhraseEdit.Conform && ScaleType == ScaleType.Off)
            return !preview && Reject("Choose a scale first.");
        var targets = (scoped ? _selected : _notes).OrderBy(n => n.StartBeat).ToArray();
        var next = targets.Select(n => n.Clone()).ToArray();
        double anchor = scoped ? targets[0].StartBeat : 0;
        double end = scoped ? targets[^1].EndBeat : TotalBeats;
        int pitchSum = targets.Min(n => n.Midi) + targets.Max(n => n.Midi);
        int sweet = 0;
        if (edit == PhraseEdit.SweetSpot)
        {
            // Whole octaves only, so the tune keeps its shape; prefer the smallest move.
            int lo = targets.Min(n => n.Midi), hi = targets.Max(n => n.Midi);
            sweet = new[] { -36, -24, -12, 0, 12, 24, 36 }.Where(s => lo + s >= MinMidi && hi + s <= MaxMidi)
                .OrderByDescending(s => targets.Count(n => n.Midi + s >= SweetSpotLow && n.Midi + s <= SweetSpotHigh))
                .ThenBy(Math.Abs).First();
            if (sweet == 0)
                return !preview && Reject(F("Already as close as possible to the buzzer's loudest range ({0}–{1}).",
                    NoteNaming.Of(SweetSpotLow), NoteNaming.Of(SweetSpotHigh)));
        }
        for (int i = 0; i < next.Length; i++)
        {
            var n = next[i];
            switch (edit)
            {
                case PhraseEdit.Up: n.Midi++; break;
                case PhraseEdit.Down: n.Midi--; break;
                case PhraseEdit.OctaveUp: n.Midi += 12; break;
                case PhraseEdit.OctaveDown: n.Midi -= 12; break;
                case PhraseEdit.Invert: n.Midi = pitchSum - n.Midi; break;
                case PhraseEdit.Conform: n.Midi = NearestInScale(n.Midi); break;
                case PhraseEdit.SweetSpot: n.Midi += sweet; break;
                case PhraseEdit.Reverse: n.StartBeat = Math.Max(0, anchor + end - n.EndBeat); break;
                case PhraseEdit.Faster:
                case PhraseEdit.Slower:
                    double rate = edit == PhraseEdit.Faster ? 0.5 : 2;
                    n.StartBeat = anchor + (n.StartBeat - anchor) * rate;
                    n.DurationBeats *= rate;
                    break;
                case PhraseEdit.Quantize:
                    double finish = SnapRound(n.EndBeat);
                    n.StartBeat = SnapRound(n.StartBeat);
                    n.DurationBeats = Math.Max(_snapBeats, finish - n.StartBeat);
                    break;
                case PhraseEdit.Legato:
                    if (i + 1 < next.Length) n.DurationBeats = next[i + 1].StartBeat - n.StartBeat;
                    break;
                case PhraseEdit.Shorten: n.DurationBeats *= 0.5; break;
                case PhraseEdit.Swing:
                    // A 2:1 shuffle moves an offbeat and the preceding release together.
                    double Swing(double beat) => Math.Abs(beat % 1 - 0.5) < 0.0001 ? Math.Floor(beat) + 2.0 / 3 : beat;
                    double release = Swing(n.EndBeat);
                    n.StartBeat = Swing(n.StartBeat);
                    n.DurationBeats = release - n.StartBeat;
                    break;
            }
        }
        return ReplaceNotes(targets, next, scoped, preview, Describe(edit));
    }

    public void InsertClipboard(double position)
    {
        if (_clipboard.Count == 0) { Hint?.Invoke("Copy some notes first."); return; }
        double length = _clipboard.Max(n => n.EndBeat);
        if (position < 0 || _notes.Any(n => n.StartBeat + 1e-8 < position && n.EndBeat > position + 1e-8))
        {
            Hint?.Invoke("Place the cursor between notes or split the note first.");
            return;
        }
        var following = _notes.Where(n => n.StartBeat >= position - 1e-8).ToList();
        double gap = following.Count == 0 ? 0 : Math.Max(0, following.Min(n => n.StartBeat) - position);
        double shift = Math.Max(0, length - gap);
        if (Math.Max(TotalBeats, position) + shift > 16384) { Hint?.Invoke("Clipboard exceeds timeline length."); return; }
        PushUndo(label: "Paste");
        foreach (var note in following) note.StartBeat += shift;
        _selected.Clear();
        foreach (var source in _clipboard)
        {
            var copy = source.Clone();
            copy.StartBeat += position;
            AddNote(copy);
            _selected.Add(copy);
        }
        _stepCursorBeat = TotalBeats;
        EnsureGridCapacity();
        Invalidate();
        NotesChanged?.Invoke();
    }

    private void PaintPhraseLayers(Graphics g, Rectangle bounds)
    {
        if (LoopRegion is { } region)
        {
            int x = KeyWidth + (int)Math.Round(region.Start * _beatWidth) - _scrollX;
            int width = Math.Max(1, (int)Math.Round(region.Length * _beatWidth));
            using var shade = new SolidBrush(Color.FromArgb(21, Theme.Accent));
            using var edge = new Pen(Color.FromArgb(165, Theme.Accent));
            g.FillRectangle(shade, x, bounds.Top, width, bounds.Height);
            g.DrawLine(edge, x, bounds.Top, x, bounds.Bottom);
            g.DrawLine(edge, x + width, bounds.Top, x + width, bounds.Bottom);
        }
        if (!ShowReference) return;
        using var guide = new Pen(Color.FromArgb(160, 171, 151, 254), 1.3f) { DashStyle = DashStyle.Dash };
        using var back = new SolidBrush(Color.FromArgb(36, 171, 151, 254));
        foreach (var note in _reference)
        {
            var r = NoteRect(note);
            if (!r.IntersectsWith(bounds)) continue;
            g.FillRectangle(back, r);
            g.DrawRectangle(guide, r);
        }
    }
}
