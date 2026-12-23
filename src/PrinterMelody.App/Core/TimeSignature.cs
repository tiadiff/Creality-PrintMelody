using System.Globalization;
using System.Text.RegularExpressions;

namespace PrinterMelody.Core;

/// <summary>
/// A time signature such as 3/4 or 6/8: the beats of a bar and the note value of each. In 6/8, 9/8, 12/8 and 3/8 the
/// beat is a dotted quarter, three eighths, which is how their notes are grouped and beamed.
/// </summary>
public readonly record struct TimeSignature(int Beats, int BeatType)
{
    /// <summary>4/4, which a melody has unless it names another.</summary>
    public static readonly TimeSignature Common = new(4, 4);

    /// <summary>The signatures offered in the studio; a file can bring any other valid one.</summary>
    public static readonly IReadOnlyList<TimeSignature> Choices =
        [new(2, 4), new(3, 4), new(4, 4), new(5, 4), new(6, 8), new(9, 8), new(12, 8), new(3, 8), new(2, 2)];

    private static readonly Regex Written = new(@"^\s*([0-9]{1,2})\s*/\s*([0-9]{1,2})\s*$", RegexOptions.CultureInvariant);

    /// <summary>The length of a bar in 1/960 of a quarter note.</summary>
    public int BarTicks => Beats * 3840 / BeatType;

    /// <summary>The length of a bar in quarter notes, the beats of the editor.</summary>
    public double BarBeats => Beats * 4.0 / BeatType;

    /// <summary>Compound time, whose beat is a dotted value of three written ones, as in 6/8.</summary>
    public bool Compound => BeatType >= 8 && Beats % 3 == 0;

    /// <summary>The span whose eighths and shorter notes share a beam: a dotted quarter in 6/8, otherwise a quarter.</summary>
    public int GroupTicks => Compound ? 3 * 3840 / BeatType : 960;

    /// <summary>From 1 to 32 beats of a whole, half, quarter, eighth, 16th or 32nd note, in bars of at most 16 quarters.</summary>
    public static bool IsValid(int beats, int beatType) =>
        beats is >= 1 and <= 32 && beatType is 1 or 2 or 4 or 8 or 16 or 32 && beats * 4 <= 16 * beatType;

    /// <summary>Reads a signature written as "3/4"; null, an empty text or anything else is not one.</summary>
    public static bool TryParse(string? text, out TimeSignature signature)
    {
        signature = Common;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var match = Written.Match(text);
        if (!match.Success) return false;
        int beats = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        int beatType = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        if (!IsValid(beats, beatType)) return false;
        signature = new TimeSignature(beats, beatType);
        return true;
    }

    /// <summary>
    /// The same bars after every length was multiplied by a power of two, as an import does to keep a tempo between 30
    /// and 300 BPM: 3/4 becomes 3/2 when the lengths double. Null when no valid signature fits.
    /// </summary>
    public TimeSignature? Scaled(double factor)
    {
        double beatType = BeatType / factor;
        int rounded = (int)Math.Round(beatType);
        return Math.Abs(beatType - rounded) < 1e-9 && IsValid(Beats, rounded) ? new TimeSignature(Beats, rounded) : null;
    }

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Beats}/{BeatType}");
}

/// <summary>
/// Where the bars of a melody fall, in 1/960 of a quarter note: its time signature and the pickup before the first
/// full bar. A pickup bar is written as the end of a full bar, so its notes keep their place in the beat.
/// </summary>
internal readonly record struct ScoreTime(TimeSignature Signature, int PickupTicks)
{
    public static ScoreTime Of(Melody melody)
    {
        var signature = melody.TimeSignature;
        int pickup = (int)Math.Round(melody.Pickup * 960);
        return new ScoreTime(signature, pickup > 0 && pickup < signature.BarTicks ? pickup : 0);
    }

    /// <summary>Where a bar starts, from the start of the melody.</summary>
    public long BarStart(int bar) =>
        bar == 0 ? 0 : PickupTicks > 0 ? PickupTicks + (long)(bar - 1) * Signature.BarTicks : (long)bar * Signature.BarTicks;

    /// <summary>The part of a bar before its first note: what a pickup leaves out of a full bar, otherwise none.</summary>
    public int Lead(int bar) => bar == 0 && PickupTicks > 0 ? Signature.BarTicks - PickupTicks : 0;

    /// <summary>The number shown for a bar: a pickup is bar 0, so the first full bar is always bar 1.</summary>
    public int Number(int bar) => PickupTicks > 0 ? bar : bar + 1;
}
