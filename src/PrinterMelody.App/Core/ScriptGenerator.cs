using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PrinterMelody.Core;

/// <summary>
/// Builds the shell code that plays a melody on the printer buzzer (PWM) and patches it into
/// the stock /usr/bin/beep_sound.sh, which exposes mode1/mode2/mode3 functions.
/// </summary>
public static class ScriptGenerator
{
    /// <summary>Silence inserted after every note so repeated notes can be told apart.</summary>
    public const double GapSeconds = 0.03;

    public const double MinimumToneSeconds = 0.010;

    public static double GapFor(double seconds) => Math.Min(GapSeconds, Math.Max(0, seconds - MinimumToneSeconds));

    private static string Sec(double s) => s.ToString("0.000", CultureInfo.InvariantCulture);

    /// <summary>Marks a function written by this app. sh ignores the comment; the here-document is quoted.</summary>
    public const string MetadataPrefix = "# printmelody ";

    /// <summary>Carries on a score that is too long for one line (score format 2).</summary>
    public const string ContinuationPrefix = "# printmelody+ ";

    /// <summary>
    /// Marks the quiet hours of a function: "# printmelody quiet 22 7 1" is 22:00 to 07:00 by the PC's clock,
    /// with 1 hour added to the printer's clock to reach it. It follows the score, which older versions read first.
    /// </summary>
    public const string QuietPrefix = "# printmelody quiet ";

    /// <summary>
    /// Marks the time signature of a score that is not plain 4/4: "# printmelody time 3/4 1" is 3/4 with one beat
    /// before the first bar. It follows the score lines, so a reader that looks only for the score still finds it first.
    /// </summary>
    public const string TimePrefix = "# printmelody time ";

    /// <summary>Set by Test: the installed sound plays even during the quiet hours.</summary>
    public const string TestVariable = "PRINTMELODY_TEST";

    /// <summary>
    /// Longest score comment. Upload commands carry whole lines, and the printer's SSH server (Dropbear)
    /// refuses a command over about 9 KB, so no line may come near that.
    /// </summary>
    internal const int ScoreLineLength = 2000;

    /// <summary>
    /// Returns the body (shell statements) of a mode function. With <paramref name="quiet"/> the function
    /// first checks the printer's clock, moved by <paramref name="clockOffset"/> hours to the PC's time.
    /// </summary>
    public static string BuildBody(Melody melody, QuietHours? quiet = null, int clockOffset = 0)
    {
        melody.Validate();
        var sb = new StringBuilder();
        // The exact score travels with the sound, so it can be read back from the printer later.
        foreach (string line in ScoreLines(melody))
            sb.AppendLine("    " + line);
        if (TimeLine(melody) is { } time)
            sb.AppendLine("    " + time);
        if (quiet != null)
            foreach (string line in QuietGuard(quiet, clockOffset))
                sb.AppendLine("    " + line);
        foreach (var note in melody.Notes)
        {
            double seconds = note.Beats * melody.BeatSeconds;
            if (note.IsRest)
            {
                sb.AppendLine($"    echo 0 > \"$PWM_PATH/enable\"; sleep {Sec(seconds)}");
                continue;
            }

            long period = (long)Math.Round(1e9 / Melody.Frequency(note.Name, note.Octave));
            if (seconds < MinimumToneSeconds - 1e-9)
                throw new InvalidDataException(Localizer.T("Amber notes are too short for the buzzer. Slow down or lengthen them (10 ms minimum)."));
            double gap = GapFor(seconds);
            double play = seconds - gap;
            sb.AppendLine($"    play {period} {period / 2} {Sec(play)}");
            sb.AppendLine($"    echo 0 > \"$PWM_PATH/enable\"; sleep {Sec(gap)}");
        }
        return sb.ToString();
    }

    // Compact so long packs stay small: "1 150 C5/480 R/960 A#4/320", in 960ths of a beat,
    // or "~beats" when a length is not a whole number of ticks.
    internal static string EncodeScore(Melody melody) => "1 " + melody.Bpm.ToString(CultureInfo.InvariantCulture) + " " +
        string.Join(" ", melody.Notes.Select(n =>
        {
            string pitch = n.IsRest ? "R" : n.Name.ToUpperInvariant() + n.Octave.ToString(CultureInfo.InvariantCulture);
            double ticks = n.Beats * 960;
            return Math.Abs(ticks - Math.Round(ticks)) < 1e-6
                ? $"{pitch}/{Math.Round(ticks).ToString(CultureInfo.InvariantCulture)}"
                : $"{pitch}~{n.Beats.ToString("R", CultureInfo.InvariantCulture)}";
        }));

    /// <summary>
    /// The score as comment lines: one line when it fits, otherwise format 2 spread over continuation lines.
    /// Versions before 1.7 do not know format 2 and rebuild such a sound from its timings instead.
    /// </summary>
    internal static IReadOnlyList<string> ScoreLines(Melody melody)
    {
        string score = EncodeScore(melody);
        if (MetadataPrefix.Length + score.Length <= ScoreLineLength) return [MetadataPrefix + score];

        string[] parts = score.Split(' ');
        var lines = new List<string>();
        var line = new StringBuilder(MetadataPrefix).Append("2 ").Append(parts[1]);
        foreach (string token in parts.Skip(2))
        {
            if (line.Length + 1 + token.Length > ScoreLineLength)
            {
                lines.Add(line.ToString());
                line.Clear().Append(ContinuationPrefix.TrimEnd());
            }
            line.Append(' ').Append(token);
        }
        lines.Add(line.ToString());
        return lines;
    }

    /// <summary>The time line of a score, or null in 4/4 without a pickup, so such a sound is written as before.</summary>
    internal static string? TimeLine(Melody melody) =>
        melody.TimeSignature == TimeSignature.Common && melody.Pickup <= 0 ? null
            : TimePrefix + melody.TimeSignature + " " + melody.Pickup.ToString("R", CultureInfo.InvariantCulture);

    private static readonly Regex TimeText = new(@"^# printmelody time ([0-9]{1,2}/[0-9]{1,2}) ([0-9.Ee+-]+)$", RegexOptions.Compiled);

    /// <summary>Gives a score the time signature and pickup of its time line; a line that does not fit is ignored.</summary>
    private static void ReadTime(Melody melody, string[] lines)
    {
        var match = lines.Select(l => TimeText.Match(l)).FirstOrDefault(m => m.Success);
        if (match == null || !TimeSignature.TryParse(match.Groups[1].Value, out var signature)
            || !double.TryParse(match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double pickup)
            || !double.IsFinite(pickup) || pickup < 0 || pickup >= signature.BarBeats - 1e-9)
            return;
        melody.TimeSignature = signature;
        melody.Pickup = pickup;
    }

    /// <summary>
    /// Ends the function at once during the quiet hours. The printer's hour plus the offset is the PC's hour;
    /// a clock that cannot be read lets the sound play, as does <see cref="TestVariable"/>.
    /// </summary>
    internal static IReadOnlyList<string> QuietGuard(QuietHours quiet, int clockOffset)
    {
        quiet.Validate();
        string shift = (((clockOffset % 24) + 24) % 24).ToString(CultureInfo.InvariantCulture);
        string start = quiet.Start.ToString(CultureInfo.InvariantCulture);
        string end = quiet.End.ToString(CultureInfo.InvariantCulture);
        // 22 to 7 spans midnight: quiet from 22 on or before 7. 13 to 15 is quiet from 13 and before 15.
        string join = quiet.Start > quiet.End ? "||" : "&&";
        return
        [
            $"{QuietPrefix}{start} {end} {shift}",
            $"if [ -z \"${TestVariable}\" ]; then",
            "    printmelody_hour=$(date +%H 2>/dev/null) || printmelody_hour=",
            "    case \"$printmelody_hour\" in",
            "        [0-2][0-9])",
            // ${x#0}: "08" would be an invalid octal number in sh arithmetic.
            $"            printmelody_hour=$(( (${{printmelody_hour#0}} + {shift}) % 24 ))",
            $"            if [ \"$printmelody_hour\" -ge {start} ] {join} [ \"$printmelody_hour\" -lt {end} ]; then return 0; fi",
            "            ;;",
            "    esac",
            "fi",
        ];
    }

    private static readonly Regex QuietLine = new(@"^# printmelody quiet (\d{1,2}) (\d{1,2}) (\d{1,2})$", RegexOptions.Compiled);

    /// <summary>The quiet hours of a body, when its guard is there exactly as this version writes it.</summary>
    private static (QuietHours? Quiet, string[] Lines) ReadQuiet(string[] lines)
    {
        int at = Array.FindIndex(lines, l => l.StartsWith(QuietPrefix, StringComparison.Ordinal));
        if (at < 0) return (null, lines);
        var match = QuietLine.Match(lines[at]);
        if (!match.Success) return (null, lines);
        int Number(int group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
        var quiet = new QuietHours(Number(1), Number(2));
        int shift = Number(3);
        if (!quiet.IsValid || shift > 23) return (null, lines);
        string[] guard = QuietGuard(quiet, shift).Select(l => l.Trim()).ToArray();
        if (at + guard.Length > lines.Length || !lines.Skip(at).Take(guard.Length).SequenceEqual(guard)) return (null, lines);
        return (quiet, lines.Take(at).Concat(lines.Skip(at + guard.Length)).ToArray());
    }

    private static readonly Regex ScoreToken = new(@"^(R|[A-G]#?)([4-7])?([/~])([0-9.Ee+-]+)$", RegexOptions.Compiled);

    internal static Melody DecodeScore(string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3 || parts[0] != "1" || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int bpm))
            throw new InvalidDataException("Unknown PrintMelody score format.");
        var melody = new Melody { Bpm = bpm };
        foreach (string token in parts.Skip(2))
        {
            var m = ScoreToken.Match(token);
            if (!m.Success || (m.Groups[1].Value == "R") == m.Groups[2].Success)
                throw new InvalidDataException("Damaged PrintMelody score.");
            if (!double.TryParse(m.Groups[4].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                throw new InvalidDataException("Damaged PrintMelody score.");
            double beats = m.Groups[3].Value == "/" ? value / 960.0 : value;
            melody.Notes.Add(new Note(m.Groups[1].Value, m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 0, beats));
        }
        melody.Validate(allowEmpty: false);
        return melody;
    }

    /// <summary>Reads what each mode plays. Never throws for an unknown or stock function.</summary>
    internal static InstalledSound[] ReadInstalled(string script)
    {
        script = script.Replace("\r\n", "\n");
        var result = new InstalledSound[3];
        for (int mode = 1; mode <= 3; mode++)
        {
            var match = Regex.Match(script, Regex.Escape($"mode{mode}_sequence") + @"\(\)\n\{(.*?)\n\}\n", RegexOptions.Singleline);
            result[mode - 1] = match.Success ? ReadBody(mode, match.Groups[1].Value) : new(mode, InstalledKind.Missing, null);
        }
        return result;
    }

    private static readonly Regex PlayLine = new(@"^\s*play (\d+) (\d+) (\d+(?:\.\d+)?)\s*$", RegexOptions.Compiled);
    private static readonly Regex SleepLine = new(@"^\s*echo 0 > ""\$PWM_PATH/enable""; sleep (\d+(?:\.\d+)?)\s*$", RegexOptions.Compiled);

    private static InstalledSound ReadBody(int mode, string body)
    {
        var (quiet, lines) = ReadQuiet(body.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray());
        string? meta = lines.FirstOrDefault(l => l.StartsWith(MetadataPrefix, StringComparison.Ordinal)
            && !l.StartsWith(QuietPrefix, StringComparison.Ordinal) && !l.StartsWith(TimePrefix, StringComparison.Ordinal));
        if (meta != null)
        {
            string score = meta[MetadataPrefix.Length..];
            if (score.StartsWith("2 ", StringComparison.Ordinal))
            {
                // Format 2 is format 1 spread over continuation lines.
                score = "1 " + score[2..] + string.Concat(lines
                    .Where(l => l.StartsWith(ContinuationPrefix, StringComparison.Ordinal))
                    .Select(l => " " + l[ContinuationPrefix.Length..]));
            }
            try
            {
                var exact = DecodeScore(score);
                ReadTime(exact, lines);
                return new(mode, InstalledKind.Exact, exact, quiet);
            }
            catch (InvalidDataException) { }
        }

        // Older installs: rebuild the score from the commands at 120 BPM (one beat = 0.5 s).
        var notes = new List<Note>();
        bool afterTone = false;
        foreach (string line in lines.Where(l => !l.StartsWith('#')))
        {
            var play = PlayLine.Match(line);
            var sleep = SleepLine.Match(line);
            double Seconds(Group g) => double.Parse(g.Value, CultureInfo.InvariantCulture);
            if (play.Success)
            {
                double hz = 1e9 / long.Parse(play.Groups[1].Value, CultureInfo.InvariantCulture);
                int midi = (int)Math.Round(69 + 12 * Math.Log2(hz / 440));
                if (midi is < 60 or > 96) return new(mode, InstalledKind.Stock, null);
                notes.Add(new Note(Melody.NoteNames[midi % 12], midi / 12 - 1, Seconds(play.Groups[3]) * 2));
                afterTone = true;
            }
            else if (sleep.Success && afterTone)
            {
                notes[^1] = notes[^1] with { Beats = Math.Round(notes[^1].Beats + Seconds(sleep.Groups[1]) * 2, 6) };
                afterTone = false;
            }
            else if (sleep.Success)
                notes.Add(new Note("R", 0, Seconds(sleep.Groups[1]) * 2));
            else
                return new(mode, InstalledKind.Stock, null);
        }
        if (!notes.Any(n => !n.IsRest)) return new(mode, InstalledKind.Stock, null);
        var rebuilt = new Melody { Bpm = 120, Notes = notes };
        try { rebuilt.Validate(allowEmpty: false); }
        catch (InvalidDataException) { return new(mode, InstalledKind.Stock, null); }
        return new(mode, InstalledKind.Reconstructed, rebuilt, quiet);
    }

    /// <summary>Replaces the body of the given modes (1..3) in the original script.</summary>
    public static string Patch(string originalScript, Melody melody, IEnumerable<int> modes, QuietHours? quiet = null, int clockOffset = 0)
    {
        string script = originalScript.Replace("\r\n", "\n");
        string body = BuildBody(melody, quiet, clockOffset);

        foreach (int mode in modes.Distinct())
        {
            if (mode is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(modes));
            string name = $"mode{mode}_sequence";
            var regex = new Regex(Regex.Escape(name) + @"\(\)\n\{.*?\n\}\n", RegexOptions.Singleline);
            if (!regex.IsMatch(script))
                throw new InvalidOperationException(Localizer.F("Function {0} not found in the printer script.", name));
            string replacement = $"{name}()\n{{\n{body}}}\n";
            script = regex.Replace(script, _ => replacement, 1);
        }
        return script;
    }
}

