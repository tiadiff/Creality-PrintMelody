namespace PrinterMelody.Core;

/// <summary>The editor's range, C4–C7 (MIDI 60–96), and how imported pitches are moved into it.</summary>
internal static class PitchRange
{
    public const int Lowest = 60, Highest = 96;

    /// <summary>
    /// The whole-octave shift that puts the most notes in range, the smallest one on a tie, so a tune keeps its
    /// shape instead of having single notes jump by octaves.
    /// </summary>
    public static int BestShift(IReadOnlyCollection<int> pitches) =>
        Enumerable.Range(-4, 9).Select(octave => octave * 12)
            .OrderByDescending(shift => pitches.Count(pitch => pitch + shift is >= Lowest and <= Highest))
            .ThenBy(Math.Abs)
            .First();

    /// <summary>A pitch still outside the range after the shift, moved by octaves to the nearest end.</summary>
    public static int Fold(int pitch)
    {
        while (pitch < Lowest) pitch += 12;
        while (pitch > Highest) pitch -= 12;
        return pitch;
    }

    /// <summary>A MIDI pitch written as the editor writes it, such as C5 or F#4.</summary>
    public static string Name(int pitch) => Melody.NoteNames[pitch % 12] + (pitch / 12 - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The editor's note for a MIDI pitch inside the range.</summary>
    public static Note ToNote(int pitch, double beats) => new(Melody.NoteNames[pitch % 12], pitch / 12 - 1, beats);
}
