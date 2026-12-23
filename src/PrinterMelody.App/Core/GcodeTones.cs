using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.Core;

/// <summary>How another printer's G-code makes a pause between two tones.</summary>
internal enum GcodeFirmware
{
    /// <summary>Marlin plays M300 tones from a queue in the background, so a pause must be a silent tone: M300 S0.</summary>
    Marlin,

    /// <summary>Klipper's M300 is a macro that waits for each tone, so a pause is a dwell: G4.</summary>
    Klipper,
}

/// <summary>A tune read from G-code, and what had to change to fit the buzzer.</summary>
internal sealed record GcodeImport(Melody Melody, string? Name, int Tones, int Pauses, int Approximated, int Transposed, int LeftOut, int Shift = 0)
{
    public string Report
    {
        get
        {
            var parts = new List<string> { F("{0} tones and {1} pauses at {2} BPM.", Tones, Pauses, Melody.Bpm) };
            if (Approximated > 0) parts.Add(F("{0} pitch(es) rounded to the nearest note.", Approximated));
            if (Shift != 0) parts.Add(F("Tune moved {0:+0;-0} octave(s) to fit the buzzer.", Shift));
            if (Transposed > 0) parts.Add(F("{0} note(s) moved by octaves into {1}.", Transposed, NoteNaming.Range(PitchRange.Lowest, PitchRange.Highest)));
            if (LeftOut > 0) parts.Add(F("{0} tone(s) separated from the tune by other commands were left out.", LeftOut));
            return string.Join(" ", parts);
        }
    }
}

/// <summary>
/// The buzzer tunes of Marlin and Klipper printers, one M300 S&lt;Hz&gt; P&lt;ms&gt; command per tone: exports a
/// melody for another printer's start or end G-code, and imports the tunes shared online.
/// </summary>
internal static class GcodeTones
{
    /// <summary>Marlin's values when a parameter is left out (its source; the documentation page says 1 ms).</summary>
    private const double DefaultHz = 260, DefaultMs = 1000;

    /// <summary>Marlin plays at most 5 s per M300, so longer tones and silent tones are split.</summary>
    private const long MaxToneMs = 5000;

    private static readonly Regex CommandPattern = new(@"^(?:N\s*\d+\s*)?([GMT])\s*(\d+)(?:\.\d+)?(.*)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ParameterPattern = new(@"([A-Z])\s*([-+]?(?:\d+\.?\d*|\.\d+))",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ToneLine = new(@"^\s*(?:N\s*\d+\s*)?M\s*300(?!\d)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Multiline);
    private static readonly Regex Header = new(@"^\s*;\s*PrintMelody - (.+?) - (\d{2,3}) BPM\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Commands that take no time and move nothing: a tune may contain them.</summary>
    private static readonly HashSet<string> Instant = ["M400", "M117", "M118", "M73"];

    /// <summary>True for text with at least two M300 tones, such as a tune copied from a website.</summary>
    public static bool LooksLikeTones(string text) => text.Length < 1_000_000 && ToneLine.Matches(text).Count >= 2;

    /// <summary>
    /// The melody as M300 commands. Every note ends with the same short silence the printer script adds, so
    /// repeated notes stay apart; times are rounded to whole milliseconds without drifting.
    /// </summary>
    public static string Export(Melody melody, GcodeFirmware firmware, string title)
    {
        melody.Validate(allowEmpty: false);
        var text = new StringBuilder();
        string name = new(title.Where(c => c is >= ' ' and <= '~').ToArray());
        text.Append(FormattableString.Invariant($"; PrintMelody - {name.Trim()} - {melody.Bpm} BPM - {melody.TotalSeconds:0.0} s\n"));
        text.Append(firmware == GcodeFirmware.Marlin
            ? "; Marlin: paste into the start or end G-code. Pauses are silent tones (M300 S0).\n"
            : "; Klipper: needs an M300 macro, such as the one in Klipper's sample-macros.cfg. Pauses are G4 dwells.\n");

        static long Milliseconds(double seconds) => (long)Math.Round(seconds * 1000, MidpointRounding.AwayFromZero);
        void Tone(long hertz, long length)
        {
            for (long left = length; left > 0; left -= MaxToneMs)
                text.Append(FormattableString.Invariant($"M300 S{hertz} P{Math.Min(left, MaxToneMs)}\n"));
        }
        void Pause(double from, double to)
        {
            long length = Milliseconds(to) - Milliseconds(from);
            if (length <= 0) return;
            if (firmware == GcodeFirmware.Marlin) Tone(0, length);
            else text.Append(FormattableString.Invariant($"G4 P{length}\n"));
        }

        double time = 0;
        foreach (var note in melody.Notes)
        {
            double seconds = note.Beats * melody.BeatSeconds;
            if (!note.IsRest)
            {
                double sounding = seconds - ScriptGenerator.GapFor(seconds);
                long hertz = (long)Math.Round(Melody.Frequency(note.Name, note.Octave), MidpointRounding.AwayFromZero);
                long length = Milliseconds(time + sounding) - Milliseconds(time);
                if (length > 0) Tone(hertz, length);
                Pause(time + sounding, time + seconds);
            }
            else Pause(time, time + seconds);
            time += seconds;
        }
        return text.ToString();
    }

    private readonly record struct Sound(double Hertz, double Milliseconds);

    /// <summary>
    /// Reads the tones of a tune. In a whole print file, the longest run of M300 and G4 commands is the tune:
    /// moves and heating end a run, while M400, M117, M118 and M73 do not. Silence before the first tone is dropped.
    /// </summary>
    public static GcodeImport Import(IEnumerable<string> lines)
    {
        List<Sound> best = [], current = [];
        int bestTones = 0, currentTones = 0, allTones = 0, headerBpm = 0;
        string? firstComment = null, headerName = null, bestName = null, currentName = null;

        void EndRun()
        {
            if (currentTones > bestTones)
            {
                (best, bestTones, bestName) = (current, currentTones, currentName);
            }
            if (current.Count > 0) current = [];
            currentTones = 0;
            currentName = null;
        }

        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (line[0] == ';')
            {
                string comment = line.TrimStart(';').Trim();
                if (headerBpm == 0 && Header.Match(line) is { Success: true } header)
                {
                    headerName = header.Groups[1].Value.Trim();
                    headerBpm = int.Parse(header.Groups[2].Value, CultureInfo.InvariantCulture);
                }
                if (comment.Length > 0)
                {
                    firstComment ??= comment;
                    if (current.Count == 0) currentName ??= comment;
                }
                continue;
            }

            // Moves are almost all of a print file: G0, G1 and G10–G19 end a run without the full parser.
            if (line.Length > 1 && (line[0] | 0x20) == 'g' && line[1] is '0' or '1')
            {
                EndRun();
                continue;
            }

            var command = CommandPattern.Match(StripComments(line));
            if (!command.Success || !int.TryParse(command.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
            {
                EndRun();
                continue;
            }
            char letter = char.ToUpperInvariant(command.Groups[1].Value[0]);
            if (letter == 'M' && number == 300)
            {
                var values = Parameters(command.Groups[3].Value);
                double hertz = Math.Clamp(values.GetValueOrDefault('S', DefaultHz), 0, ushort.MaxValue);
                double length = values.GetValueOrDefault('P', DefaultMs);
                if (length <= 0 || (hertz == 0 && current.Count == 0)) continue;
                current.Add(new Sound(hertz, length));
                if (hertz > 0)
                {
                    currentTones++;
                    allTones++;
                }
            }
            else if (letter == 'G' && number == 4)
            {
                var values = Parameters(command.Groups[3].Value);
                double length = values.TryGetValue('P', out double p) ? p : values.GetValueOrDefault('S') * 1000;
                if (length > 0 && current.Count > 0) current.Add(new Sound(0, length));
            }
            else if (!Instant.Contains(string.Create(CultureInfo.InvariantCulture, $"{letter}{number}"))) EndRun();
        }
        EndRun();
        if (bestTones == 0) throw new FormatException(T("No M300 tones found. Paste lines such as M300 S440 P200."));
        return Convert(best, headerBpm, headerName ?? bestName ?? firstComment, allTones - bestTones);
    }

    public static GcodeImport Import(string text) => Import(text.Replace("\r\n", "\n").Split('\n'));

    /// <summary>The letters and values of a command; a repeated letter keeps its last value.</summary>
    private static Dictionary<char, double> Parameters(string text)
    {
        var values = new Dictionary<char, double>();
        foreach (Match match in ParameterPattern.Matches(text))
            values[char.ToUpperInvariant(match.Groups[1].Value[0])] = double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        return values;
    }

    private static string StripComments(string line)
    {
        int semicolon = line.IndexOf(';');
        if (semicolon >= 0) line = line[..semicolon];
        if (line.Contains('(')) line = Regex.Replace(line, @"\([^)]*\)", " ");
        int checksum = line.IndexOf('*');
        if (checksum >= 0) line = line[..checksum];
        return line.Trim();
    }

    private static GcodeImport Convert(List<Sound> sounds, int headerBpm, string? name, int leftOut)
    {
        // A short silence right after a tone is articulation (PrintMelody's own gap is 30 ms): it belongs to the note.
        var merged = new List<Sound>();
        foreach (var sound in sounds)
        {
            if (merged.Count > 0)
            {
                var last = merged[^1];
                bool pause = sound.Hertz == 0;
                // A tone longer than Marlin's limit arrives in 5 s pieces of the same pitch.
                if (!pause && sound.Hertz == last.Hertz && last.Milliseconds >= MaxToneMs && last.Milliseconds % MaxToneMs == 0)
                {
                    merged[^1] = last with { Milliseconds = last.Milliseconds + sound.Milliseconds };
                    continue;
                }
                if (pause && last.Hertz > 0 && sound.Milliseconds <= ScriptGenerator.GapSeconds * 1000 + 0.5)
                {
                    merged[^1] = last with { Milliseconds = last.Milliseconds + sound.Milliseconds };
                    continue;
                }
                if (pause && last.Hertz == 0)
                {
                    merged[^1] = last with { Milliseconds = last.Milliseconds + sound.Milliseconds };
                    continue;
                }
            }
            merged.Add(sound);
        }

        int bpm = headerBpm is >= 30 and <= 300 ? headerBpm : EstimateBpm(merged);
        static double Exact(double hertz) => 69 + 12 * Math.Log2(hertz / 440);
        static int Nearest(double hertz) => (int)Math.Round(Exact(hertz), MidpointRounding.AwayFromZero);
        int shift = PitchRange.BestShift(merged.Where(s => s.Hertz > 0).Select(s => Nearest(s.Hertz)).ToList());
        var melody = new Melody { Bpm = bpm };
        int approximated = 0, transposed = 0;
        foreach (var sound in merged)
        {
            // Whole milliseconds blur musical lengths a little: snap to 1/96 of a beat when that is within 1.5 ms.
            double beats = sound.Milliseconds * bpm / 60000.0;
            double snapped = Math.Round(beats * 96) / 96;
            beats = snapped > 0 && Math.Abs(snapped - beats) * 60000.0 / bpm <= 1.5
                ? snapped
                : Math.Max(1, Math.Round(beats * 960)) / 960;
            if (sound.Hertz == 0)
            {
                melody.Notes.Add(new Note("R", 0, beats));
                continue;
            }
            int midi = Nearest(sound.Hertz);
            if (Math.Abs(Exact(sound.Hertz) - midi) * 100 > 25) approximated++;
            int placed = PitchRange.Fold(midi + shift);
            if (placed != midi + shift) transposed++;
            melody.Notes.Add(PitchRange.ToNote(placed, beats));
        }
        melody.Validate(allowEmpty: false);
        int tones = merged.Count(s => s.Hertz > 0);
        return new GcodeImport(melody, name, tones, merged.Count - tones, approximated, transposed, leftOut, shift / 12);
    }

    /// <summary>The most common tone length becomes an eighth note, between 30 and 300 BPM.</summary>
    private static int EstimateBpm(List<Sound> sounds)
    {
        var common = sounds.Where(s => s.Hertz > 0)
            .GroupBy(s => Math.Round(s.Milliseconds / 5) * 5)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
            .First().Key;
        return (int)Math.Clamp(Math.Round(30000 / Math.Max(common, 1)), 30, 300);
    }
}
