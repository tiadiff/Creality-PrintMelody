using System.Text.Json;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.Core;

internal enum FindingLevel { Info, Warning, Blocking }

internal sealed record Finding(FindingLevel Level, string Text)
{
    public override string ToString() => (Level switch
    {
        FindingLevel.Blocking => "✖ ",
        FindingLevel.Warning => "▲ ",
        _ => "• ",
    }) + Text;
}

/// <summary>Checks a melody against the buzzer and the installer before anything is sent.</summary>
internal static class MelodyCheck
{
    /// <summary>C5–C6: the loudest octave of the estimated buzzer, used until a calibration measures another.</summary>
    public const int SweetLow = 72, SweetHigh = 84;

    /// <summary>A note this far below the loudest note of a measured buzzer may be hard to hear.</summary>
    public const double QuietDb = 10;

    /// <summary>Checks against the measured buzzer when there is a calibration, otherwise against the estimate.</summary>
    public static IReadOnlyList<Finding> Analyze(Melody melody, BuzzerProfile? buzzer = null)
    {
        var found = new List<Finding>();
        var tones = melody.Notes.Where(n => !n.IsRest).ToArray();
        if (tones.Length == 0)
        {
            found.Add(new(FindingLevel.Info, T("Empty · the installed sound stays unchanged.")));
            return found;
        }
        double Seconds(Note n) => n.Beats * melody.BeatSeconds;
        int blocked = tones.Count(n => Seconds(n) < ScriptGenerator.MinimumToneSeconds - 1e-9);
        if (blocked > 0) found.Add(new(FindingLevel.Blocking, F("{0} note(s) under 10 ms cannot be installed. Slow down or lengthen them.", blocked)));
        int clicks = tones.Count(n => Seconds(n) is >= ScriptGenerator.MinimumToneSeconds - 1e-9 and < 0.04);
        if (clicks > 0) found.Add(new(FindingLevel.Warning, F("{0} note(s) under 40 ms may sound like clicks.", clicks)));
        var profile = buzzer ?? BuzzerProfile.Estimated;
        var (low, high) = profile.LoudestOctave();
        int outside = tones.Count(n => Midi(n) < low || Midi(n) > high);
        if (outside * 2 > tones.Length)
            found.Add(new(FindingLevel.Warning, F("{0} of {1} notes are outside {2}–{3}, the buzzer's loudest range. Try Centre in sweet spot.",
                outside, tones.Length, NoteNaming.Of(low), NoteNaming.Of(high))));
        if (profile.Measured)
        {
            double loudest = Enumerable.Range(PitchRange.Lowest, PitchRange.Highest - PitchRange.Lowest + 1)
                .Max(midi => profile.GainDb(CalibrationPlan.Frequency(midi)));
            int quiet = tones.Count(n => profile.GainDb(CalibrationPlan.Frequency(Midi(n))) < loudest - QuietDb);
            if (quiet > 0)
                found.Add(new(FindingLevel.Warning, F("{0} note(s) play more than 10 dB below the loudest note of your buzzer, as measured.", quiet)));
        }
        double total = melody.TotalSeconds;
        if (total > 15) found.Add(new(FindingLevel.Warning, F("Long sound · {0:0.0} s. Printer sounds over 15 s can become tiring.", total)));
        found.Add(new(FindingLevel.Info, F("{0} notes · {1:0.0} s · {2} BPM.", tones.Length, total, melody.Bpm)));
        return found;
    }

    public static int Midi(Note n) => 12 * (n.Octave + 1) + Array.IndexOf(Melody.NoteNames, n.Name.ToUpperInvariant());
}

internal enum InstalledKind { Missing, Stock, Exact, Reconstructed }

/// <param name="Quiet">The quiet hours the sound keeps on the printer, if any.</param>
internal sealed record InstalledSound(int Mode, InstalledKind Kind, Melody? Melody, QuietHours? Quiet = null)
{
    public string Describe() => (Kind switch
    {
        InstalledKind.Exact => F("PrintMelody · {0} notes · {1:0.0} s · {2} BPM", Melody!.Notes.Count(n => !n.IsRest), Melody.TotalSeconds, Melody.Bpm),
        InstalledKind.Reconstructed => F("Older PrintMelody install · rebuilt from timings at 120 BPM · {0:0.0} s", Melody!.TotalSeconds),
        InstalledKind.Stock => T("Creality stock sound (not editable)"),
        _ => T("Function not found in the printer script"),
    }) + (Quiet is { } quiet ? " · " + F("silent {0}", quiet) : "");
}
