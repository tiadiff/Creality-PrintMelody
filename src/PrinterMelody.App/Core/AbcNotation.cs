using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.Core;

/// <summary>One tune of an ABC text: its X: number, title and lines.</summary>
internal sealed record AbcTune(string Number, string Title, string Text)
{
    public override string ToString()
    {
        string title = Title.Length > 0 ? Title : T("ABC tune");
        return Number.Length > 0 ? $"{Number}  ·  {title}" : title;
    }
}

/// <summary>A tune read from ABC notation, and what had to change to play it on the buzzer.</summary>
internal sealed record AbcImport(
    Melody Melody, string? Title, int Notes, int Shift, int Folded, int Chords, int Graces,
    bool OtherVoices, int TempoChanges, string? UnknownKey)
{
    public string Report
    {
        get
        {
            var parts = new List<string> { F("{0} notes at {1} BPM.", Notes, Melody.Bpm) };
            if (Shift != 0) parts.Add(F("Tune moved {0:+0;-0} octave(s) to fit the buzzer.", Shift));
            if (Folded > 0) parts.Add(F("{0} note(s) moved by octaves into {1}.", Folded, NoteNaming.Range(PitchRange.Lowest, PitchRange.Highest)));
            if (Chords > 0) parts.Add(F("{0} chord(s) reduced to their top note.", Chords));
            if (Graces > 0) parts.Add(F("{0} grace note(s) left out.", Graces));
            if (OtherVoices) parts.Add(T("Only the first voice was imported."));
            if (TempoChanges > 0) parts.Add(F("{0} tempo change(s) kept as note lengths.", TempoChanges));
            if (UnknownKey != null) parts.Add(F("Key '{0}' not recognised: read without a key signature.", UnknownKey));
            return string.Join(" ", parts);
        }
    }
}

/// <summary>
/// ABC notation (abc standard 2.1), the text of folk-tune sites such as thesession.org: reads one tune as a single
/// buzzer line, with its key, lengths, tuplets, ties, repeats and endings, and writes a slot as a tune.
/// </summary>
internal static class AbcNotation
{
    private const string Letters = "CDEFGAB";
    private const string NoteLetters = "ABCDEFGabcdefg";
    private static readonly int[] Steps = [0, 2, 4, 5, 7, 9, 11];

    private static readonly Regex KeyLine = new(@"^[ \t]*K:", RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex TuneLine = new(@"^[ \t]*[XT]:", RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex Quoted = new("\"[^\"]*\"", RegexOptions.Compiled);
    private static readonly Regex Tonic = new(@"^([A-G])([#b]?)(.*)$", RegexOptions.Compiled);
    private static readonly Regex KeyAccidental = new(@"^(\^\^|\^|__|_|=)([A-Ga-g])$", RegexOptions.Compiled);
    private static readonly Regex MeterValue = new(@"^\(?([\d+ ]+)\)?\s*/\s*(\d+)", RegexOptions.Compiled);
    private static readonly Regex ChordInside = new(@"^[\^_=A-Ga-g',\d/]+$", RegexOptions.Compiled);
    private static readonly Regex DecorationName = new(@"^[A-Za-z0-9.()<>+\-/]{1,30}$", RegexOptions.Compiled);

    private static string NoNotes => T("No ABC notes found. A tune needs a K: line followed by notes such as  GABc dedB|.");

    /// <summary>True for text with a K: line and an X: or T: line, such as a tune copied from a website.</summary>
    public static bool LooksLikeAbc(string text) => text.Length < 2_000_000 && KeyLine.IsMatch(text) && TuneLine.IsMatch(text);

    /// <summary>
    /// The tunes of an ABC text. Each starts at an X: line and ends at an empty line after its music; text without
    /// X: lines is one tune.
    /// </summary>
    public static IReadOnlyList<AbcTune> Tunes(string text)
    {
        string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        if (!lines.Any(line => line.TrimStart().StartsWith("X:", StringComparison.Ordinal)))
            return lines.Any(line => line.Trim().Length > 0) ? [Describe("", lines)] : [];

        var tunes = new List<AbcTune>();
        List<string>? current = null;
        string number = "";
        bool key = false, music = false;
        foreach (string line in lines)
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith("X:", StringComparison.Ordinal))
            {
                if (current != null) tunes.Add(Describe(number, current));
                current = [line];
                number = StripComment(trimmed[2..]).Trim();
                key = false;
                music = false;
                continue;
            }
            if (current == null) continue;
            if (trimmed.Length == 0)
            {
                if (music)
                {
                    tunes.Add(Describe(number, current));
                    current = null;
                }
                continue;
            }
            current.Add(line);
            if (trimmed.StartsWith('%')) continue;
            if (IsField(trimmed)) key |= trimmed[0] == 'K';
            else music |= key;
        }
        if (current != null) tunes.Add(Describe(number, current));
        return tunes;
    }

    private static AbcTune Describe(string number, IReadOnlyCollection<string> lines)
    {
        string title = lines.Select(line => line.Trim()).FirstOrDefault(line => line.StartsWith("T:", StringComparison.Ordinal)) is { } field
            ? StripComment(field[2..]).Trim()
            : "";
        return new AbcTune(number, title, string.Join("\n", lines));
    }

    /// <summary>
    /// Reads the first tune of the text. Without repeats it plays once through, taking the last ending of each
    /// repeated part; with repeats every part and ending plays as written.
    /// </summary>
    public static AbcImport Import(string text, bool repeats = false)
    {
        var tune = Tunes(text).FirstOrDefault() ?? throw new FormatException(NoNotes);
        string[] lines = tune.Text.Split('\n');
        bool hasKey = lines.Any(line => IsField(line.TrimStart()) && line.TrimStart()[0] == 'K');
        // Without a K: line only text with bar lines is read as music, so that ordinary prose is not.
        if (!hasKey && !tune.Text.Contains('|')) throw new FormatException(NoNotes);
        var reader = new Reader();
        reader.Read(lines, hasKey);

        // Tied notes become one; rests next to each other become one.
        var merged = new List<(int? Pitch, double Beats)>();
        bool tied = false;
        foreach (var sound in Play(reader.Tokens, repeats))
        {
            bool join = merged.Count > 0 && (sound.Pitch == null
                ? merged[^1].Pitch == null
                : tied && merged[^1].Pitch == sound.Pitch);
            if (join) merged[^1] = (merged[^1].Pitch, merged[^1].Beats + sound.Beats);
            else merged.Add((sound.Pitch, sound.Beats));
            tied = sound.Tie && sound.Pitch != null;
        }
        int notes = merged.Count(sound => sound.Pitch != null);
        if (notes == 0) throw new FormatException(NoNotes);

        // The editor tempo is the first one; outside 30–300 BPM the lengths double or halve to keep the timing.
        double tempo = reader.Bpm ?? 120, scale = 1;
        while (tempo > 300)
        {
            tempo /= 2;
            scale /= 2;
        }
        while (tempo < 30)
        {
            tempo *= 2;
            scale *= 2;
        }
        int shift = PitchRange.BestShift(merged.Where(sound => sound.Pitch != null).Select(sound => sound.Pitch!.Value).ToList());
        var melody = new Melody { Bpm = (int)Math.Round(tempo) };
        int folded = 0;
        foreach (var (pitch, beats) in merged)
        {
            double length = Snap(beats * scale);
            if (pitch is not { } written)
            {
                melody.Notes.Add(new Note("R", 0, length));
                continue;
            }
            int placed = PitchRange.Fold(written + shift);
            if (placed != written + shift) folded++;
            melody.Notes.Add(PitchRange.ToNote(placed, length));
        }
        // The time signature carries over, scaled with the lengths; music before the first bar line is the pickup when
        // more follows, while a tune shorter than a bar is one short bar.
        if (reader.Time is { } signature && signature.Scaled(scale) is { } kept)
        {
            melody.TimeSignature = kept;
            double opening = Snap(reader.Tokens.TakeWhile(token => token is not Bar).OfType<Sound>().Sum(sound => sound.Beats) * scale);
            bool goesOn = reader.Tokens.SkipWhile(token => token is not Bar).OfType<Sound>().Any();
            if (goesOn && opening > 1e-9 && opening < kept.BarBeats - 1e-9) melody.Pickup = opening;
        }
        melody.Validate(allowEmpty: false);
        string? title = reader.Title ?? (tune.Title.Length > 0 ? tune.Title : null);
        return new AbcImport(melody, title, notes, shift / 12, folded, reader.Chords, reader.Graces,
            reader.OtherVoices, reader.TempoChanges, reader.UnknownKey);
    }

    /// <summary>Lengths on a 1/960-beat grid are stored exactly as the editor writes them.</summary>
    private static double Snap(double beats)
    {
        double snapped = Math.Round(beats * 960) / 960;
        return snapped > 0 && Math.Abs(snapped - beats) < 1e-7 ? snapped : beats;
    }

    private static bool IsField(string line) =>
        line.Length >= 2 && line[1] == ':' && (char.IsAsciiLetter(line[0]) || line[0] == '+')
        && !(line.Length > 2 && line[2] is '|' or ':');

    private static string StripComment(string line)
    {
        int percent = line.IndexOf('%');
        while (percent > 0 && line[percent - 1] == '\\') percent = line.IndexOf('%', percent + 1);
        return percent < 0 ? line : line[..percent];
    }

    private static double Fraction(string text)
    {
        string[] parts = text.Trim().Split('/');
        if (parts.Length is < 1 or > 2
            || !double.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out double top)) return 0;
        if (parts.Length == 1) return top;
        return double.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out double bottom) && bottom > 0 ? top / bottom : 0;
    }

    private abstract record Token;

    /// <summary>A note (MIDI pitch) or rest (null), in quarter-note beats at the tune's first tempo.</summary>
    private sealed record Sound(int? Pitch, double Beats, bool Tie) : Token;

    private sealed record Bar(bool EndRepeat, bool StartRepeat, bool Section) : Token;

    private sealed record Ending(int[] Passes) : Token;

    /// <summary>
    /// The order in which the music is heard, with or without its repeats. A repeat goes back to its |:, or else to
    /// the last double bar or the start; a double bar inside an open repeat does not move that point.
    /// </summary>
    private static List<Sound> Play(List<Token> tokens, bool repeats)
    {
        var played = new List<Sound>();
        int pass = 1, start = 0, steps = 0;
        bool skipping = false, open = false, closing = false;
        for (int i = 0; i < tokens.Count && steps++ < 1_000_000; i++)
        {
            switch (tokens[i])
            {
                case Sound sound when !skipping:
                    played.Add(sound);
                    break;
                case Ending ending:
                    skipping = repeats ? !ending.Passes.Contains(pass) : LaterEnding(tokens, i, null);
                    // The last ending finishes the repeated part.
                    closing |= !skipping && (!repeats || !LaterEnding(tokens, i, pass + 1));
                    break;
                case Bar { EndRepeat: true } bar:
                    if (skipping) skipping = false;
                    else if (repeats && (pass == 1 || LaterEnding(tokens, i, pass + 1)))
                    {
                        pass++;
                        i = start - 1;
                        continue;
                    }
                    else (pass, start, open, closing) = (1, i + 1, false, false);
                    if (bar.StartRepeat) (start, open) = (i + 1, true);
                    break;
                case Bar { StartRepeat: true }:
                    (pass, start, open, closing, skipping) = (1, i + 1, true, false, false);
                    break;
                case Bar { Section: true }:
                    skipping = false;
                    if (!open || closing) (pass, start, open, closing) = (1, i + 1, false, false);
                    break;
            }
        }
        return played;
    }

    /// <summary>Whether another ending of this part follows (for the given pass, if one is given).</summary>
    private static bool LaterEnding(List<Token> tokens, int from, int? pass)
    {
        for (int i = from + 1; i < tokens.Count; i++)
        {
            if (tokens[i] is Ending ending && (pass == null || ending.Passes.Contains(pass.Value))) return true;
            if (tokens[i] is Bar { StartRepeat: true } or Bar { Section: true, EndRepeat: false }) return false;
        }
        return false;
    }

    /// <summary>Reads the header and body of one tune into sounds, bar lines and endings.</summary>
    private sealed class Reader
    {
        public readonly List<Token> Tokens = [];
        public string? Title;
        public int Chords, Graces, TempoChanges;
        public bool OtherVoices;
        public string? UnknownKey;

        /// <summary>Quarter notes per minute at the first note: the editor tempo.</summary>
        public double? Bpm;

        /// <summary>The first time signature of the tune, when the studio can keep it.</summary>
        public TimeSignature? Time;

        private readonly int[] _key = new int[7];
        private readonly int?[] _bar = new int?[7];
        private double _unit;
        private double _meter = 1;
        private int _meterTop = 4;
        private double _tempo;
        private bool _tempoInUnits;
        private bool _body, _music;
        private string? _keptVoice, _voice;
        private int _last = -1;
        private double _nextFactor = 1;
        private int _tupletLeft;
        private double _tupletFactor = 1;
        private (char Letter, int Octave, int Pitch)? _lastNote, _tieFrom;

        private bool Skipping => _keptVoice != null && _voice != null && _voice != _keptVoice;

        private double Unit
        {
            get
            {
                // Without L:, a meter below 3/4 counts in sixteenths and any other in eighths.
                if (_unit <= 0) _unit = _meter is > 0 and < 0.75 ? 1.0 / 16 : 1.0 / 8;
                return _unit;
            }
        }

        private double CurrentTempo => _tempo <= 0 ? 120 : _tempoInUnits ? _tempo * Unit * 4 : _tempo;

        public void Read(IEnumerable<string> lines, bool hasKey)
        {
            // A tune without K: is all music, in C major.
            _body = !hasKey;
            foreach (string raw in lines)
            {
                string line = StripComment(raw).TrimEnd();
                string trimmed = line.TrimStart();
                if (trimmed.Length == 0) continue;
                if (IsField(trimmed))
                {
                    if (trimmed[0] == 'V' || !Skipping) Field(trimmed[0], trimmed[2..].Trim());
                    continue;
                }
                if (_body) Music(trimmed);
            }
        }

        private void Field(char name, string value)
        {
            switch (name)
            {
                case 'T' when !_body && Title == null && value.Length > 0:
                    Title = value;
                    break;
                case 'K':
                    _ = Unit;
                    Key(value);
                    _body = true;
                    break;
                case 'L' when Fraction(value) is > 0 and var unit:
                    _unit = unit;
                    break;
                case 'M':
                    Meter(value);
                    break;
                case 'Q':
                    Tempo(value);
                    break;
                case 'V':
                    Voice(value);
                    break;
            }
        }

        private void Key(string value)
        {
            Array.Clear(_key);
            Array.Clear(_bar);
            var words = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            int index = 0;
            if (words.Length > 0 && !words[0].Contains('=') && KeyAccidental.IsMatch(words[0]) == false)
            {
                string first = words[0];
                index = 1;
                if (first == "Hp")
                {
                    // Highland pipes: F and C sharp, G natural.
                    _key[Letters.IndexOf('F')] = 1;
                    _key[Letters.IndexOf('C')] = 1;
                }
                else if (first == "HP" || IsClef(first))
                {
                    // No key signature.
                }
                else if (Tonic.Match(first) is { Success: true } tonic)
                {
                    string mode = tonic.Groups[3].Value;
                    if (mode.Length == 0 && words.Length > 1 && Mode(words[1]) != null) mode = words[index++];
                    int fifths = "FCGDAEB".IndexOf(tonic.Groups[1].Value[0]) - 1
                        + tonic.Groups[2].Value switch { "#" => 7, "b" => -7, _ => 0 };
                    if (Mode(mode) is { } offset) Signature(fifths + offset);
                    else UnknownKey = value.Trim();
                }
                else UnknownKey = value.Trim();
            }
            for (; index < words.Length; index++)
            {
                if (words[index].Equals("exp", StringComparison.OrdinalIgnoreCase)) Array.Clear(_key);
                else if (KeyAccidental.Match(words[index]) is { Success: true } accidental)
                    _key[Letters.IndexOf(char.ToUpperInvariant(accidental.Groups[2].Value[0]))] = Alteration(accidental.Groups[1].Value);
            }
        }

        private static bool IsClef(string word) =>
            new[] { "none", "treble", "bass", "alto", "tenor", "perc" }.Any(clef => word.StartsWith(clef, StringComparison.OrdinalIgnoreCase));

        /// <summary>Fifths from the major key of the same tonic.</summary>
        private static int? Mode(string word)
        {
            string mode = word.ToLowerInvariant();
            if (mode.Length == 0) return 0;
            if (mode == "m") return -3;
            return (mode.Length >= 3 ? mode[..3] : mode) switch
            {
                "maj" or "ion" => 0,
                "min" or "aeo" => -3,
                "mix" => -1,
                "dor" => -2,
                "phr" => -4,
                "lyd" => 1,
                "loc" => -5,
                _ => null,
            };
        }

        private void Signature(int fifths)
        {
            fifths = Math.Clamp(fifths, -7, 7);
            for (int i = 0; i < Math.Abs(fifths); i++)
                _key[Letters.IndexOf(fifths > 0 ? "FCGDAEB"[i] : "BEADGCF"[i])] = Math.Sign(fifths);
        }

        private static int Alteration(string accidental) => accidental switch
        {
            "^^" => 2,
            "^" => 1,
            "__" => -2,
            "_" => -1,
            _ => 0,
        };

        private void Meter(string value)
        {
            value = value.Trim();
            if (value.Length == 0 || value.Equals("none", StringComparison.OrdinalIgnoreCase)) (_meter, _meterTop) = (0, 4);
            else if (value == "C")
            {
                (_meter, _meterTop) = (1, 4);
                Time ??= TimeSignature.Common;
            }
            else if (value == "C|")
            {
                (_meter, _meterTop) = (1, 2);
                Time ??= new TimeSignature(2, 2);
            }
            else if (MeterValue.Match(value) is { Success: true } meter)
            {
                int top = meter.Groups[1].Value.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Sum(part => int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int beats) ? Math.Min(beats, 64) : 0);
                if (int.TryParse(meter.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int bottom) && bottom is > 0 and <= 64 && top > 0)
                {
                    (_meter, _meterTop) = (top / (double)bottom, top);
                    if (TimeSignature.IsValid(top, bottom)) Time ??= new TimeSignature(top, bottom);
                }
            }
        }

        /// <summary>Q:1/4=120, Q:"Allegro" 3/8=80, Q:1/4 3/8=40, or the older Q:120 and Q:C=120 in unit notes.</summary>
        private void Tempo(string value)
        {
            string text = Quoted.Replace(value, " ").Trim();
            int equals = text.IndexOf('=');
            string number = (equals >= 0 ? text[(equals + 1)..] : text).Trim().Split(' ')[0];
            if (!double.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double rate) || rate <= 0) return;
            double before = CurrentTempo;
            if (equals < 0 || text[..equals].Trim() is "" or "C" or "L") (_tempo, _tempoInUnits) = (rate, true);
            else
            {
                double beat = text[..equals].Split(' ', StringSplitOptions.RemoveEmptyEntries).Sum(Fraction);
                if (beat <= 0) return;
                (_tempo, _tempoInUnits) = (rate * beat * 4, false);
            }
            if (_music && Math.Abs(CurrentTempo - before) > 1e-9) TempoChanges++;
        }

        private void Voice(string value)
        {
            string id = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            if (!_body)
            {
                // The header names the voices; the first one is imported.
                _keptVoice ??= id;
                _voice = _keptVoice;
                return;
            }
            _keptVoice ??= _music ? "" : id;
            _voice = id;
        }

        private void Music(string line)
        {
            int i = 0;
            while (i < line.Length)
            {
                char c = line[i];
                switch (c)
                {
                    case '"':
                        i = After(line, i, '"');
                        break;
                    case '!':
                        i = Decoration(line, i, '!');
                        break;
                    case '+':
                        i = Decoration(line, i, '+');
                        break;
                    case '{':
                        i = GraceNotes(line, i);
                        break;
                    case '(':
                        i = i + 1 < line.Length && char.IsAsciiDigit(line[i + 1]) ? Tuplet(line, i + 1) : i + 1;
                        break;
                    case '[' when i + 2 < line.Length && char.IsAsciiLetter(line[i + 1]) && line[i + 2] == ':':
                        i = InlineField(line, i);
                        break;
                    case '[' when i + 1 < line.Length && char.IsAsciiDigit(line[i + 1]):
                        i = EndingAt(line, i + 1);
                        break;
                    case '[' when i + 1 < line.Length && line[i + 1] == '|':
                        i = BarAt(line, i);
                        break;
                    case '[':
                        i = Chord(line, i, ']');
                        break;
                    case '|':
                        i = BarAt(line, i);
                        break;
                    case ':' when i + 1 < line.Length && line[i + 1] is '|' or ':':
                        i = BarAt(line, i);
                        break;
                    case '>' or '<':
                        i = Broken(line, i);
                        break;
                    case '-':
                        Tie();
                        i++;
                        break;
                    case '&':
                        // A voice overlay adds a second line to the bar: only the first is kept.
                        int bar = line.IndexOf('|', i);
                        i = bar < 0 ? line.Length : bar;
                        break;
                    case 'z' or 'x':
                        i = Rest(line, i + 1);
                        break;
                    case 'Z' or 'X':
                        i = BarsRest(line, i + 1);
                        break;
                    case var start when start is '^' or '_' or '=' || NoteLetters.Contains(start):
                        var note = ReadNote(line, i);
                        if (note.Pitch is { } pitch) AddSound(pitch, note.Multiplier, note.Letter, note.Octave);
                        i = note.Next;
                        break;
                    default:
                        // Spaces, beams, the decorations . ~ H L M O P S T u v, the spacer y and anything unknown.
                        i++;
                        break;
                }
            }
        }

        private static int After(string line, int i, char mark)
        {
            int end = line.IndexOf(mark, i + 1);
            return end < 0 ? line.Length : end + 1;
        }

        private int Decoration(string line, int i, char mark)
        {
            int end = line.IndexOf(mark, i + 1);
            if (end <= i + 1) return i + 1;
            string inside = line[(i + 1)..end];
            // ABC 1.6 wrote chords as +CEG+.
            if (mark == '+' && ChordInside.IsMatch(inside)) return Chord(line, i, '+');
            // A lone mark, such as an old line break, is skipped by itself.
            return DecorationName.IsMatch(inside) ? end + 1 : i + 1;
        }

        private int GraceNotes(string line, int i)
        {
            int end = line.IndexOf('}', i + 1);
            string inside = end < 0 ? line[(i + 1)..] : line[(i + 1)..end];
            if (!Skipping) Graces += inside.Count(ch => NoteLetters.Contains(ch));
            return end < 0 ? line.Length : end + 1;
        }

        private static int? Number(string line, ref int i)
        {
            int start = i;
            long value = 0;
            while (i < line.Length && char.IsAsciiDigit(line[i]))
            {
                if (value < 100_000) value = value * 10 + (line[i] - '0');
                i++;
            }
            return i > start ? (int)Math.Min(value, 100_000) : null;
        }

        private int Tuplet(string line, int i)
        {
            int p = Number(line, ref i) ?? 0;
            int? q = null, r = null;
            if (i < line.Length && line[i] == ':')
            {
                i++;
                q = Number(line, ref i);
                if (i < line.Length && line[i] == ':')
                {
                    i++;
                    r = Number(line, ref i);
                }
            }
            bool compound = _meterTop % 3 == 0 && _meterTop > 3;
            q ??= p switch { 2 => 3, 3 => 2, 4 => 3, 6 => 2, 8 => 3, _ => compound ? 3 : 2 };
            r ??= p;
            if (p is >= 2 and <= 64 && q > 0 && !Skipping)
            {
                _tupletFactor = q.Value / (double)p;
                _tupletLeft = Math.Min(r.Value, 64);
            }
            return i;
        }

        private int InlineField(string line, int i)
        {
            int end = line.IndexOf(']', i);
            string inside = end < 0 ? line[(i + 1)..] : line[(i + 1)..end];
            if (inside[0] == 'V' || !Skipping) Field(inside[0], inside[2..].Trim());
            return end < 0 ? line.Length : end + 1;
        }

        private int EndingAt(string line, int i)
        {
            var passes = new List<int>();
            while (Number(line, ref i) is { } first)
            {
                int last = first;
                if (i + 1 < line.Length && line[i] == '-' && char.IsAsciiDigit(line[i + 1]))
                {
                    i++;
                    last = Number(line, ref i) ?? first;
                }
                for (int pass = first; pass <= Math.Min(last, first + 16); pass++) passes.Add(pass);
                if (i + 1 < line.Length && line[i] == ',' && char.IsAsciiDigit(line[i + 1])) i++;
                else break;
            }
            if (passes.Count > 0 && !Skipping) Tokens.Add(new Ending([.. passes]));
            return i;
        }

        private int BarAt(string line, int i)
        {
            int start = i;
            if (line[i] == '[') i++;
            while (i < line.Length && line[i] is '|' or ':' or ']') i++;
            string bar = line[start..i];
            if (!Skipping)
            {
                // An accidental lasts until the end of its bar.
                Array.Clear(_bar);
                Tokens.Add(new Bar(bar.StartsWith(':'), bar.EndsWith(':'), bar.Contains("||") || bar.Contains('[') || bar.Contains(']')));
            }
            return i < line.Length && char.IsAsciiDigit(line[i]) ? EndingAt(line, i) : i;
        }

        private int Broken(string line, int i)
        {
            char mark = line[i];
            int count = 0;
            while (i < line.Length && line[i] == mark)
            {
                count++;
                i++;
            }
            if (!Skipping && _last >= 0 && Tokens[_last] is Sound sound)
            {
                double small = Math.Pow(0.5, Math.Min(count, 3)), large = 2 - small;
                Tokens[_last] = sound with { Beats = sound.Beats * (mark == '>' ? large : small) };
                _nextFactor = mark == '>' ? small : large;
            }
            return i;
        }

        private void Tie()
        {
            if (Skipping || _last < 0 || Tokens[_last] is not Sound { Pitch: not null } sound) return;
            Tokens[_last] = sound with { Tie = true };
            _tieFrom = _lastNote;
        }

        private int Rest(string line, int i)
        {
            var (next, multiplier) = Length(line, i);
            AddSound(null, multiplier, ' ', 0);
            return next;
        }

        private int BarsRest(string line, int i)
        {
            int bars = Math.Clamp(Number(line, ref i) ?? 1, 1, 1000);
            AddSound(null, (_meter > 0 ? _meter : 1) * bars / Unit, ' ', 0);
            return i;
        }

        private int Chord(string line, int i, char closing)
        {
            i++;
            int? top = null;
            double first = 0;
            int count = 0;
            (char Letter, int Octave) topNote = (' ', 0);
            while (i < line.Length && line[i] != closing)
            {
                char c = line[i];
                if (c is '^' or '_' or '=' || NoteLetters.Contains(c))
                {
                    var note = ReadNote(line, i);
                    i = note.Next;
                    if (note.Pitch is not { } pitch) continue;
                    if (count++ == 0) first = note.Multiplier;
                    if (top == null || pitch > top)
                    {
                        top = pitch;
                        topNote = (note.Letter, note.Octave);
                    }
                }
                else if (c == '"') i = After(line, i, '"');
                else if (c == '!') i = Decoration(line, i, '!');
                else i++;
            }
            if (i < line.Length) i++;
            var (next, outer) = Length(line, i);
            if (top is { } highest)
            {
                if (count > 1 && !Skipping) Chords++;
                AddSound(highest, first * outer, topNote.Letter, topNote.Octave);
            }
            return next;
        }

        /// <summary>One note: accidental, letter, octave marks and length.</summary>
        private (int Next, int? Pitch, double Multiplier, char Letter, int Octave) ReadNote(string line, int i)
        {
            int? alteration = null;
            if (line[i] is '^' or '_')
            {
                char mark = line[i++];
                alteration = mark == '^' ? 1 : -1;
                if (i < line.Length && line[i] == mark)
                {
                    alteration *= 2;
                    i++;
                }
            }
            else if (line[i] == '=')
            {
                alteration = 0;
                i++;
            }
            if (i >= line.Length || !NoteLetters.Contains(line[i])) return (i, null, 0, ' ', 0);
            char letter = char.ToUpperInvariant(line[i]);
            int octave = char.IsUpper(line[i]) ? 4 : 5;
            i++;
            while (i < line.Length && line[i] is '\'' or ',')
            {
                octave += line[i] == '\'' ? 1 : -1;
                i++;
            }
            int index = Letters.IndexOf(letter);
            int pitch;
            if (alteration == null && _tieFrom is { } tied && tied.Letter == letter && tied.Octave == octave)
            {
                // A tied note keeps its pitch across the bar line.
                pitch = tied.Pitch;
            }
            else
            {
                if (alteration is { } written && !Skipping) _bar[index] = written;
                pitch = 12 * (octave + 1) + Steps[index] + (alteration ?? _bar[index] ?? _key[index]);
            }
            var (next, multiplier) = Length(line, i);
            return (next, pitch, multiplier, letter, octave);
        }

        /// <summary>A length after a note: 2, 3/2, /2, / or //, in unit notes.</summary>
        private static (int Next, double Multiplier) Length(string line, int i)
        {
            double numerator = Number(line, ref i) ?? 1, denominator = 1;
            while (i < line.Length && line[i] == '/' && denominator < 1_000_000)
            {
                i++;
                denominator *= Number(line, ref i) is { } value and > 0 ? value : 2;
            }
            return (i, Math.Max(numerator, 1) / denominator);
        }

        private void AddSound(int? pitch, double multiplier, char letter, int octave)
        {
            if (Skipping)
            {
                OtherVoices = true;
                return;
            }
            Bpm ??= CurrentTempo;
            double beats = multiplier * Unit * 4 * Bpm.Value / CurrentTempo;
            if (_tupletLeft > 0)
            {
                beats *= _tupletFactor;
                _tupletLeft--;
            }
            beats *= _nextFactor;
            _nextFactor = 1;
            Tokens.Add(new Sound(pitch, beats, false));
            _last = Tokens.Count - 1;
            _lastNote = pitch is { } p ? (letter, octave, p) : null;
            _tieFrom = null;
            _music = true;
        }
    }

    /// <summary>
    /// The melody as an ABC tune in its time signature with eighth-note units, its pickup before the first bar line, in
    /// the key and with the spelling of the sheet music. Notes crossing a bar line are tied. A note outside the key
    /// signature always shows its accidental, and a note whose letter an earlier note of the bar altered, in any
    /// octave, shows the one it returns to, so every ABC reader hears the same pitches.
    /// </summary>
    public static string Export(Melody melody, string title)
    {
        melody.Validate(allowEmpty: false);
        string name = string.Join(" ", (title ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var text = new StringBuilder();
        text.Append("X:1\n");
        text.Append("T:").Append(name.Length > 0 ? name : "PrintMelody").Append('\n');
        var signature = melody.TimeSignature;
        text.Append("M:").Append(signature.ToString()).Append("\nL:1/8\n");
        text.Append(FormattableString.Invariant($"Q:1/4={melody.Bpm}\n"));
        var (key, flats) = ScoreLayout.Spelling(melody);
        text.Append("K:").Append(KeyName(key)).Append('\n');

        const double Epsilon = 1e-9;
        // Eighth-note units: a bar of 3/4 is six of them, and 6/8 groups them in threes.
        double BarUnits = signature.BarBeats * 2, BeatUnits = signature.GroupTicks / 480.0;
        var body = new StringBuilder();
        // The alteration each letter was last written with in the bar.
        var written = new Dictionary<char, int>();
        // A pickup is written as the end of a full bar, so the first bar line comes after it.
        double position = melody.Pickup > Epsilon ? BarUnits - melody.Pickup * 2 : 0;
        int bars = 0;
        for (int index = 0; index < melody.Notes.Count; index++)
        {
            var note = melody.Notes[index];
            double units = note.Beats * 2;
            while (units > Epsilon)
            {
                double take = Math.Min(units, BarUnits - position);
                if (position > Epsilon && Math.Abs(position / BeatUnits - Math.Round(position / BeatUnits)) < Epsilon) body.Append(' ');
                body.Append(Pitch(note, flats[index], key, written)).Append(Length(take));
                units -= take;
                position += take;
                if (units > Epsilon && !note.IsRest) body.Append('-');
                if (position >= BarUnits - Epsilon)
                {
                    bars++;
                    position = 0;
                    written.Clear();
                    body.Append(bars % 4 == 0 ? " |\n" : " | ");
                }
            }
        }
        string music = body.ToString().TrimEnd();
        if (music.EndsWith('|')) music = music[..^1].TrimEnd();
        text.Append(music).Append(" |]\n");
        return text.ToString();
    }

    /// <summary>The major key with this many fifths as ABC names it: F for one flat, Eb for three, F# for six sharps.</summary>
    private static string KeyName(int fifths)
    {
        const string Letters = "FCGDAEB";
        int index = fifths + 1;
        return index < 0 ? Letters[index + 7] + "b" : index > 6 ? Letters[index - 7] + "#" : Letters[index].ToString();
    }

    /// <summary>
    /// A note as ABC: its letter as the sheet music spells it, with the accidental it needs against the key signature
    /// and against the alteration an earlier note of the bar gave the same letter.
    /// </summary>
    private static string Pitch(Note note, bool flat, int key, Dictionary<char, int> written)
    {
        if (note.IsRest) return "z";
        int semitone = Array.IndexOf(Melody.NoteNames, note.Name.ToUpperInvariant());
        int alter = Melody.NoteNames[semitone].Length > 1 ? (flat ? -1 : 1) : 0;
        // The pitch of the written letter without its accidental: B for B-flat, C for C-sharp.
        int natural = 12 * (note.Octave + 1) + semitone - alter;
        char letter = Melody.NoteNames[natural % 12][0];
        int octave = natural / 12 - 1;
        string accidental = "";
        bool outsideKey = alter != ScoreLayout.Signature(letter, key);
        bool returns = written.TryGetValue(letter, out int earlier) && earlier != alter;
        if (outsideKey || returns)
        {
            accidental = alter switch { 1 => "^", -1 => "_", _ => "=" };
            written[letter] = alter;
        }
        string name = octave <= 4 ? letter.ToString() : char.ToLowerInvariant(letter) + new string('\'', octave - 5);
        return accidental + name;
    }

    private static string Length(double units)
    {
        foreach (long denominator in new long[] { 1, 2, 3, 4, 6, 8, 12, 16, 24, 32, 48, 64, 96, 192, 384, 960 })
        {
            double numerator = units * denominator;
            if (Math.Abs(numerator - Math.Round(numerator)) < 1e-6 && Math.Round(numerator) >= 1)
                return Ratio((long)Math.Round(numerator), denominator);
        }
        return Ratio(Math.Max(1, (long)Math.Round(units * 960)), 960);
    }

    private static string Ratio(long numerator, long denominator)
    {
        long divisor = (long)System.Numerics.BigInteger.GreatestCommonDivisor(numerator, denominator);
        numerator /= divisor;
        denominator /= divisor;
        string top = numerator == 1 ? "" : numerator.ToString(CultureInfo.InvariantCulture);
        return denominator switch
        {
            1 => top,
            2 => top + "/",
            _ => top + "/" + denominator.ToString(CultureInfo.InvariantCulture),
        };
    }
}
