using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.Core;

/// <summary>A detected or played MIDI pitch with its unquantized start and end in seconds.</summary>
internal readonly record struct TimedPitch(int Pitch, double Start, double End);

/// <summary>Notes on a grid and a report of any octave shifts or dropped attacks.</summary>
internal sealed record QuantizedMelody(Melody? Melody, int Notes, int Shift, int Folded, int LeftOut, string? Problem)
{
    /// <summary>Where the first note landed, in beats from the origin of the timing; negative before it.</summary>
    public double StartBeats { get; init; }

    public static QuantizedMelody Missing(string reason) => new(null, 0, 0, 0, 0, reason);

    public string Report
    {
        get
        {
            if (Melody == null) return Problem ?? "";
            var parts = new List<string> { F("{0} notes at {1} BPM.", Notes, Melody.Bpm) };
            if (Shift != 0) parts.Add(F("Tune moved {0:+0;-0} octave(s) to fit the buzzer.", Shift));
            if (LeftOut > 0) parts.Add(F("{0} note(s) left out on shared steps. Try a finer grid.", LeftOut));
            if (Folded > 0) parts.Add(F("{0} note(s) moved by octaves into {1}.", Folded, NoteNaming.Range(PitchRange.Lowest, PitchRange.Highest)));
            return string.Join(" ", parts);
        }
    }
}

/// <summary>Shared grid for live keys, the microphone and WAV selections. Never changes the original timings.</summary>
internal static class NoteTiming
{
    /// <summary>
    /// Keys follow the click; a recorded voice or WAV starts on its first detected note. A coarser grid can
    /// put several attacks on one step. For a take that can be re-gridded we report the collision and keep the
    /// last attack. The microphone dialog has just one pass, so it keeps every note by moving it forward.
    /// </summary>
    public static QuantizedMelody Place(IReadOnlyList<TimedPitch> notes, int bpm, double gridBeats,
        double origin, bool fitRange, bool keepAll = false)
    {
        if (notes.Count == 0) throw new ArgumentException(null, nameof(notes));
        if (bpm is < 30 or > 300) throw new ArgumentOutOfRangeException(nameof(bpm));
        double grid = double.IsFinite(gridBeats) && gridBeats > 0 ? gridBeats : 0.25;
        double beat = 60.0 / bpm;
        var rounding = keepAll ? MidpointRounding.ToEven : MidpointRounding.AwayFromZero;
        long Step(double seconds) => (long)Math.Round((seconds - origin) / beat / grid, rounding);

        var placed = new List<(int Pitch, long Start, long End)>(notes.Count);
        foreach (var (pitch, start, end) in notes)
        {
            long from = Step(start);
            if (placed.Count > 0)
            {
                var previous = placed[^1];
                if (keepAll) from = Math.Max(from, previous.End);
                else if (from <= previous.Start) placed.RemoveAt(placed.Count - 1);
                else if (from < previous.End) placed[^1] = previous with { End = from };
            }
            placed.Add((pitch, from, Math.Max(Step(end), from + 1)));
        }

        // Choose the octave from the full phrase so changing the grid never changes its register.
        int shift = fitRange ? PitchRange.BestShift(notes.Select(n => n.Pitch).ToArray()) : 0;
        int folded = 0;
        var melody = new Melody { Bpm = bpm };
        long cursor = placed[0].Start;
        foreach (var (pitch, start, end) in placed)
        {
            if (start > cursor) melody.Notes.Add(new Note("R", 0, (start - cursor) * grid));
            int inRange = PitchRange.Fold(pitch + shift);
            if (inRange != pitch + shift) folded++;
            melody.Notes.Add(PitchRange.ToNote(inRange, (end - start) * grid));
            cursor = end;
        }
        melody.Validate(allowEmpty: false);
        return new QuantizedMelody(melody, placed.Count, shift / 12, folded, notes.Count - placed.Count, null)
        {
            StartBeats = placed[0].Start * grid,
        };
    }
}
