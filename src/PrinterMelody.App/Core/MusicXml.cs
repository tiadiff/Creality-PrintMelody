using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.Core;

/// <summary>One part (instrument) of a MusicXML score, as the import lists it.</summary>
internal sealed record MusicXmlPart(int Index, string Name, int Notes, int Lowest, int Highest)
{
    public override string ToString() => Notes == 0
        ? $"{Index + 1}   {Name}   ·   {T("no notes")}"
        : $"{Index + 1}   {Name}   ·   {F("{0} notes", Notes)}   ·   {NoteNaming.Range(Lowest, Highest)}";
}

/// <summary>A part read from MusicXML, and what had to change to play it on the buzzer.</summary>
internal sealed record MusicXmlImport(
    Melody Melody, string? Title, string Part, int Parts, int Notes, int Shift, int Folded, int Chords, int Graces,
    bool OtherVoices, int TempoChanges, int SilentBars)
{
    public string Report
    {
        get
        {
            var parts = new List<string>();
            if (Parts > 1) parts.Add(F("Part: {0}.", Part));
            parts.Add(F("{0} notes at {1} BPM.", Notes, Melody.Bpm));
            if (Shift != 0) parts.Add(F("Tune moved {0:+0;-0} octave(s) to fit the buzzer.", Shift));
            if (Folded > 0) parts.Add(F("{0} note(s) moved by octaves into {1}.", Folded, NoteNaming.Range(PitchRange.Lowest, PitchRange.Highest)));
            if (Chords > 0) parts.Add(F("{0} chord(s) reduced to their top note.", Chords));
            if (Graces > 0) parts.Add(F("{0} grace note(s) left out.", Graces));
            if (OtherVoices) parts.Add(T("Only the first voice was imported."));
            if (TempoChanges > 0) parts.Add(F("{0} tempo change(s) kept as note lengths.", TempoChanges));
            if (SilentBars > 0) parts.Add(F("{0} silent bar(s) at the start or end left out.", SilentBars));
            return string.Join(" ", parts);
        }
    }
}

/// <summary>
/// MusicXML, the score format of MuseScore, Finale, Sibelius and Dorico. The import reads the first voice of one part
/// as the buzzer line, with ties, chords, tempo marks, transposing instruments, repeats and endings; the export writes
/// a slot as a one-part score in 4/4. Plain (.musicxml, .xml) and compressed (.mxl) files are read, and a score never
/// makes the studio fetch its DTD or expand entities.
/// </summary>
internal static class MusicXml
{
    private const int MaxBytes = 64 * 1024 * 1024;
    private const int MaxPlayedBars = 20_000;
    private const double Epsilon = 1e-6;
    private static readonly Regex FirstNumber = new(@"\d+(?:\.\d+)?", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private const string ContainerXml =
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<container>\n  <rootfiles>\n" +
        "    <rootfile full-path=\"score.musicxml\" media-type=\"application/vnd.recordare.musicxml+xml\"/>\n" +
        "  </rootfiles>\n</container>\n";

    public static XDocument Load(string path)
    {
        if (new FileInfo(path).Length > MaxBytes) throw new FormatException(T("The MusicXML file is too large."));
        return Load(File.ReadAllBytes(path));
    }

    /// <summary>A partwise score from a plain MusicXML file or a compressed .mxl archive.</summary>
    public static XDocument Load(byte[] data)
    {
        if (data.Length > MaxBytes) throw new FormatException(T("The MusicXML file is too large."));
        bool zipped = data.Length >= 4 && data[0] == (byte)'P' && data[1] == (byte)'K' && data[2] == 3 && data[3] == 4;
        var document = Read(zipped ? Unzip(data) : data);
        string root = document.Root?.Name.LocalName ?? "";
        if (root == "score-timewise")
            throw new FormatException(T("This MusicXML file is written bar by bar (timewise). Export it again as standard MusicXML."));
        if (root != "score-partwise") throw new FormatException(T("Not a MusicXML score."));
        return document;
    }

    /// <summary>XML without its DTD: nothing is downloaded and no entity is expanded.</summary>
    private static XDocument Read(byte[] data)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersInDocument = MaxBytes,
        };
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(data, writable: false), settings);
            return XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new FormatException(F("Not a readable MusicXML file: {0}", ex.Message));
        }
    }

    /// <summary>The score named by META-INF/container.xml, or else the first MusicXML file of the archive.</summary>
    private static byte[] Unzip(byte[] data)
    {
        try
        {
            using var archive = new ZipArchive(new MemoryStream(data, writable: false), ZipArchiveMode.Read);
            string? path = null;
            if (archive.GetEntry("META-INF/container.xml") is { } container)
            {
                path = Read(Contents(container)).Descendants()
                    .Where(element => element.Name.LocalName == "rootfile")
                    .Where(rootfile => rootfile.Attribute("media-type")?.Value is not { } type
                        || type.Contains("musicxml", StringComparison.OrdinalIgnoreCase))
                    .Select(rootfile => rootfile.Attribute("full-path")?.Value)
                    .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
            }
            var entry = (path != null ? archive.GetEntry(path) : null)
                ?? archive.Entries.FirstOrDefault(candidate =>
                    !candidate.FullName.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase)
                    && (candidate.FullName.EndsWith(".musicxml", StringComparison.OrdinalIgnoreCase)
                        || candidate.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
                ?? throw new FormatException(T("The MXL archive holds no MusicXML score."));
            return Contents(entry);
        }
        catch (InvalidDataException)
        {
            throw new FormatException(T("The MXL archive is damaged."));
        }
    }

    /// <summary>An archive entry, never more than the size limit once unpacked, whatever its header claims.</summary>
    private static byte[] Contents(ZipArchiveEntry entry)
    {
        using var source = entry.Open();
        using var target = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (target.Length + read > MaxBytes) throw new FormatException(T("The MusicXML file is too large."));
            target.Write(buffer, 0, read);
        }
        return target.ToArray();
    }

    private static IEnumerable<XElement> All(XElement element, string name) =>
        element.Elements().Where(child => child.Name.LocalName == name);

    private static XElement? One(XElement element, string name) =>
        element.Elements().FirstOrDefault(child => child.Name.LocalName == name);

    private static string? Value(XElement element, string name) => One(element, name)?.Value.Trim();

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : null;

    private static string Clean(string? text) => string.Join(" ", (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The parts of the score in their order, with the notes their first voice would give.</summary>
    public static IReadOnlyList<MusicXmlPart> Parts(XDocument score)
    {
        var root = score.Root ?? throw new FormatException(T("Not a MusicXML score."));
        var names = PartNames(root);
        return All(root, "part").Select((part, index) =>
        {
            var pitches = ReadPart(part).Bars.SelectMany(bar => bar.Events)
                .Where(sound => sound.Pitch != null).Select(sound => sound.Pitch!.Value).ToList();
            return new MusicXmlPart(index, PartName(names, part, index), pitches.Count,
                pitches.Count > 0 ? pitches.Min() : 0, pitches.Count > 0 ? pitches.Max() : 0);
        }).ToList();
    }

    private static Dictionary<string, string> PartNames(XElement root)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        if (One(root, "part-list") is not { } list) return names;
        foreach (var scorePart in list.Descendants().Where(element => element.Name.LocalName == "score-part"))
        {
            string id = scorePart.Attribute("id")?.Value ?? "";
            string name = Clean(Value(scorePart, "part-name"));
            if (name.Length == 0) name = Clean(Value(scorePart, "part-abbreviation"));
            if (id.Length > 0 && name.Length > 0) names.TryAdd(id, name.Length > 40 ? name[..40] : name);
        }
        return names;
    }

    private static string PartName(Dictionary<string, string> names, XElement part, int index) =>
        names.TryGetValue(part.Attribute("id")?.Value ?? "", out string? name) ? name : F("Part {0}", index + 1);

    private static string? Title(XElement root)
    {
        string title = Clean(Value(root, "movement-title"));
        if (title.Length == 0 && One(root, "work") is { } work) title = Clean(Value(work, "work-title"));
        if (title.Length == 0)
        {
            title = Clean(All(root, "credit")
                .Where(credit => All(credit, "credit-type").Any(type => type.Value.Trim() == "title"))
                .SelectMany(credit => All(credit, "credit-words"))
                .Select(words => words.Value)
                .FirstOrDefault());
        }
        return title.Length > 0 ? title : null;
    }

    /// <summary>
    /// Reads one part. Without repeats it plays once through, taking the last ending of each repeated section; with
    /// repeats every section and ending plays as written. Whole bars of silence at the start and end are left out.
    /// </summary>
    public static MusicXmlImport Import(XDocument score, int part = 0, bool repeats = false)
    {
        var root = score.Root ?? throw new FormatException(T("Not a MusicXML score."));
        var parts = All(root, "part").ToList();
        if (parts.Count == 0) throw new FormatException(T("Not a MusicXML score."));
        if (part < 0 || part >= parts.Count) throw new ArgumentOutOfRangeException(nameof(part));
        // Most scores mark the tempo above the top staff only, so every part lends its marks.
        var readings = parts.Select(ReadPart).ToList();
        var reading = readings[part];
        var bars = reading.Bars;

        var played = new List<List<Sound>>();
        double tempo = 120;
        foreach (int index in Order(bars, repeats))
        {
            var bar = bars[index];
            var marks = readings.Where(other => index < other.Bars.Count)
                .SelectMany(other => other.Bars[index].Tempi).OrderBy(mark => mark.At).ToList();
            int next = 0;
            void Until(double position)
            {
                while (next < marks.Count && marks[next].At <= position + Epsilon) tempo = marks[next++].Bpm;
            }

            var sounds = new List<Sound>();
            double at = 0;
            foreach (var sound in bar.Events)
            {
                if (sound.Start > at + Epsilon)
                {
                    Until(at);
                    sounds.Add(new Sound(null, sound.Start - at, false, tempo));
                }
                Until(sound.Start);
                sounds.Add(new Sound(sound.Pitch, sound.Beats, sound.TieStart, tempo));
                at = sound.Start + sound.Beats;
            }
            if (bar.Length > at + Epsilon)
            {
                Until(at);
                sounds.Add(new Sound(null, bar.Length - at, false, tempo));
            }
            Until(bar.Length);
            played.Add(sounds);
        }

        int first = played.FindIndex(bar => bar.Any(sound => sound.Pitch != null));
        if (first < 0) throw new FormatException(T("No notes found in this part."));
        int last = played.FindLastIndex(bar => bar.Any(sound => sound.Pitch != null));
        var heard = played.Skip(first).Take(last - first + 1).SelectMany(bar => bar).ToList();
        int silentBars = played.Count - (last - first + 1);

        // The editor tempo is the first one; later marks change note lengths so the timing stays as written.
        double bpm = heard[0].Bpm;
        int changes = heard.Zip(heard.Skip(1)).Count(pair => Math.Abs(pair.First.Bpm - pair.Second.Bpm) > 0.01);
        var merged = new List<(int? Pitch, double Beats)>();
        bool tied = false;
        foreach (var sound in heard)
        {
            double beats = sound.Beats * bpm / sound.Bpm;
            bool join = merged.Count > 0 && (sound.Pitch == null ? merged[^1].Pitch == null : tied && merged[^1].Pitch == sound.Pitch);
            if (join) merged[^1] = (merged[^1].Pitch, merged[^1].Beats + beats);
            else merged.Add((sound.Pitch, beats));
            tied = sound.Tie && sound.Pitch != null;
        }

        // Outside 30–300 BPM the lengths double or halve to keep the timing.
        double scale = 1;
        while (bpm > 300)
        {
            bpm /= 2;
            scale /= 2;
        }
        while (bpm < 30)
        {
            bpm *= 2;
            scale *= 2;
        }
        int shift = PitchRange.BestShift(merged.Where(sound => sound.Pitch != null).Select(sound => sound.Pitch!.Value).ToList());
        var melody = new Melody { Bpm = (int)Math.Round(bpm) };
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
        // The time signature carries over, scaled with the lengths, and a short first bar becomes the pickup when more
        // bars follow it: a tune shorter than a bar is one short bar.
        if (reading.Signature is { } signature && signature.Scaled(scale) is { } kept)
        {
            melody.TimeSignature = kept;
            double opening = Snap(played[first].Sum(sound => sound.Beats) * scale);
            if (last > first && opening > Epsilon && opening < kept.BarBeats - Epsilon) melody.Pickup = opening;
        }
        melody.Validate(allowEmpty: false);
        return new MusicXmlImport(melody, Title(root), PartName(PartNames(root), parts[part], part), parts.Count,
            merged.Count(sound => sound.Pitch != null), shift / 12, folded, reading.Chords, reading.Graces,
            reading.OtherVoices, changes, silentBars);
    }

    /// <summary>Lengths on a 1/960-beat grid are stored exactly as the editor writes them.</summary>
    private static double Snap(double beats)
    {
        double snapped = Math.Round(beats * 960) / 960;
        return snapped > 0 && Math.Abs(snapped - beats) < 1e-7 ? snapped : beats;
    }

    /// <summary>A note or rest as heard, in quarter notes at the tempo of the moment.</summary>
    private sealed record Sound(int? Pitch, double Beats, bool Tie, double Bpm);

    /// <summary>A note or rest of the kept voice, in quarter notes from the start of its bar.</summary>
    private sealed record Event(double Start, double Beats, int? Pitch, bool TieStart, bool TieStop);

    private sealed class Bar
    {
        public double Length;
        public readonly List<Event> Events = [];
        public readonly List<(double At, double Bpm)> Tempi = [];
        public bool Forward;
        public int Backward;
        public int[]? Ending;
    }

    private sealed class Reading
    {
        public readonly List<Bar> Bars = [];
        /// <summary>The first time signature of the part, when the studio can keep it.</summary>
        public TimeSignature? Signature;
        public int Chords, Graces;
        public bool OtherVoices;
    }

    /// <summary>
    /// The bars of one part with the notes of its first voice: the lowest voice number on the top staff that has
    /// notes. Chords keep their top note; grace and cue notes are not heard.
    /// </summary>
    private static Reading ReadPart(XElement part)
    {
        var reading = new Reading();
        var measures = All(part, "measure").ToList();
        var kept = KeptVoice(measures, out reading.OtherVoices);
        double divisions = 1, meter = 4;
        int transpose = 0;
        int[]? ending = null;
        foreach (var measure in measures)
        {
            var bar = new Bar { Ending = ending };
            double cursor = 0, longest = 0, lastStart = 0;
            bool closeEnding = false, chordCounted = false;
            int lastKept = -1;
            foreach (var child in measure.Elements())
            {
                switch (child.Name.LocalName)
                {
                    case "attributes":
                        if (Number(Value(child, "divisions")) is double perQuarter && perQuarter > 0) divisions = perQuarter;
                        if (One(child, "transpose") is { } shift)
                        {
                            // Written pitches of a transposing instrument sound by this many semitones.
                            transpose = (int)Math.Round(Number(Value(shift, "chromatic")) ?? 0)
                                + 12 * (int)Math.Round(Number(Value(shift, "octave-change")) ?? 0);
                        }
                        if (One(child, "time") is { } time)
                        {
                            if (Meter(time) is double length) meter = length;
                            reading.Signature ??= Signature(time);
                        }
                        break;
                    case "note":
                    {
                        bool grace = One(child, "grace") != null, chord = One(child, "chord") != null;
                        double beats = grace ? 0 : Length(child, divisions);
                        double start = chord ? lastStart : cursor;
                        if (!chord && !grace)
                        {
                            lastStart = cursor;
                            cursor += beats;
                            longest = Math.Max(longest, cursor);
                        }
                        if (VoiceOf(child) != kept) break;
                        int? pitch = One(child, "cue") == null && One(child, "pitch") is { } written && Midi(written) is int midi
                            ? midi + transpose : null;
                        if (grace)
                        {
                            if (pitch != null && !chord) reading.Graces++;
                            break;
                        }
                        var (tieStart, tieStop) = Ties(child);
                        if (chord && lastKept >= 0 && Math.Abs(bar.Events[lastKept].Start - start) < Epsilon)
                        {
                            var joined = bar.Events[lastKept];
                            if (pitch == null) break;
                            if (!chordCounted) reading.Chords++;
                            chordCounted = true;
                            if (joined.Pitch == null || pitch > joined.Pitch)
                                bar.Events[lastKept] = joined with { Pitch = pitch, TieStart = tieStart, TieStop = tieStop };
                            break;
                        }
                        chordCounted = false;
                        bar.Events.Add(new Event(start, beats, pitch, tieStart, tieStop));
                        lastKept = bar.Events.Count - 1;
                        break;
                    }
                    case "backup":
                        cursor = Math.Max(0, cursor - Length(child, divisions));
                        break;
                    case "forward":
                        cursor += Length(child, divisions);
                        longest = Math.Max(longest, cursor);
                        break;
                    case "direction":
                        if (Tempo(child) is double bpm) bar.Tempi.Add((cursor, bpm));
                        break;
                    case "sound":
                        if (Number(child.Attribute("tempo")?.Value) is double direct && direct > 0) bar.Tempi.Add((cursor, direct));
                        break;
                    case "barline":
                        Barline(child, bar, ref ending, ref closeEnding);
                        break;
                }
            }
            bar.Length = longest > Epsilon ? longest : meter;
            Tidy(bar);
            reading.Bars.Add(bar);
            if (closeEnding) ending = null;
        }
        return reading;
    }

    private static (int Staff, string Voice) VoiceOf(XElement note) =>
        ((int)(Number(Value(note, "staff")) ?? 1), Value(note, "voice") is { Length: > 0 } voice ? voice : "1");

    private static (int Staff, string Voice) KeptVoice(List<XElement> measures, out bool others)
    {
        var voices = new HashSet<(int Staff, string Voice)>();
        foreach (var note in measures.SelectMany(measure => All(measure, "note")))
        {
            if (One(note, "pitch") != null && One(note, "grace") == null && One(note, "cue") == null) voices.Add(VoiceOf(note));
        }
        others = voices.Count > 1;
        return voices.Count == 0
            ? (1, "1")
            : voices.OrderBy(voice => voice.Staff)
                .ThenBy(voice => int.TryParse(voice.Voice, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : int.MaxValue)
                .ThenBy(voice => voice.Voice, StringComparer.Ordinal)
                .First();
    }

    private static int? Midi(XElement pitch)
    {
        int? semitone = (Value(pitch, "step") ?? "").ToUpperInvariant() switch
        {
            "C" => 0, "D" => 2, "E" => 4, "F" => 5, "G" => 7, "A" => 9, "B" => 11, _ => null,
        };
        if (semitone == null || Number(Value(pitch, "octave")) is not double octave || octave is < 0 or > 9) return null;
        // Quarter tones and other microtones are rounded to the nearest semitone.
        int alter = (int)Math.Round(Number(Value(pitch, "alter")) ?? 0, MidpointRounding.AwayFromZero);
        return ((int)octave + 1) * 12 + semitone.Value + alter;
    }

    private static (bool Start, bool Stop) Ties(XElement note)
    {
        var types = All(note, "tie").Select(tie => tie.Attribute("type")?.Value).ToList();
        if (types.Count == 0 && One(note, "notations") is { } notations)
            types = All(notations, "tied").Select(tied => tied.Attribute("type")?.Value).ToList();
        return (types.Contains("start") || types.Contains("continue"), types.Contains("stop") || types.Contains("continue"));
    }

    /// <summary>
    /// The duration in quarter notes, or the written value when a file leaves the duration out. A tuplet whose duration
    /// the divisions could only round, such as a septuplet in 960ths, keeps its exact written length.
    /// </summary>
    private static double Length(XElement element, double divisions)
    {
        double written = Written(element);
        if (Number(Value(element, "duration")) is not double duration || duration <= 0) return written;
        double exact = duration / divisions;
        bool rounded = One(element, "time-modification") != null && written > 0 && Math.Abs(written - exact) <= 1 / divisions;
        return rounded ? written : exact;
    }

    /// <summary>The length of the written value, dots and tuplet ratio, in quarter notes; 0 without a known type.</summary>
    private static double Written(XElement element)
    {
        double quarters = Value(element, "type") switch
        {
            "maxima" => 32, "long" => 16, "breve" => 8, "whole" => 4, "half" => 2, "quarter" => 1, "eighth" => 0.5,
            "16th" => 0.25, "32nd" => 0.125, "64th" => 1.0 / 16, "128th" => 1.0 / 32, "256th" => 1.0 / 64,
            _ => 0,
        };
        quarters *= 2 - Math.Pow(0.5, All(element, "dot").Count());
        if (One(element, "time-modification") is { } modification
            && Number(Value(modification, "actual-notes")) is double actual && actual > 0
            && Number(Value(modification, "normal-notes")) is double normal && normal > 0)
            quarters *= normal / actual;
        return quarters;
    }

    /// <summary>The time signature of a time element, such as 3/4 or 3+2/8; null for one the studio cannot keep.</summary>
    private static TimeSignature? Signature(XElement time)
    {
        int beats = 0;
        foreach (string part in (Value(time, "beats") ?? "").Split('+'))
        {
            if (!int.TryParse(part.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int count)) return null;
            beats += count;
        }
        return int.TryParse(Value(time, "beat-type"), NumberStyles.None, CultureInfo.InvariantCulture, out int beatType)
            && TimeSignature.IsValid(beats, beatType) ? new TimeSignature(beats, beatType) : null;
    }

    private static double? Meter(XElement time)
    {
        double beats = All(time, "beats").Select(value => value.Value.Split('+').Sum(part => Number(part.Trim()) ?? 0)).FirstOrDefault();
        double type = Number(Value(time, "beat-type")) ?? 0;
        return beats > 0 && type > 0 ? beats * 4 / type : null;
    }

    /// <summary>Quarter notes per minute from a sound tempo, or from a metronome mark such as dotted quarter = 100.</summary>
    private static double? Tempo(XElement direction)
    {
        if (Number(One(direction, "sound")?.Attribute("tempo")?.Value) is double sound && sound > 0) return sound;
        foreach (var metronome in All(direction, "direction-type").SelectMany(type => All(type, "metronome")))
        {
            var perMinute = FirstNumber.Match(Value(metronome, "per-minute") ?? "");
            if (!perMinute.Success || Number(perMinute.Value) is not double count || count <= 0) continue;
            double quarters = 0;
            int dots = 0;
            foreach (var element in metronome.Elements())
            {
                string name = element.Name.LocalName;
                if (name == "beat-unit" && quarters == 0)
                {
                    quarters = element.Value.Trim() switch
                    {
                        "breve" => 8, "whole" => 4, "half" => 2, "quarter" => 1, "eighth" => 0.5, "16th" => 0.25, "32nd" => 0.125,
                        _ => 0,
                    };
                    if (quarters == 0) break;
                }
                else if (name == "beat-unit-dot" && quarters > 0) dots++;
                else if (quarters > 0) break;
            }
            if (quarters > 0) return count * quarters * (2 - Math.Pow(0.5, dots));
        }
        return null;
    }

    private static void Barline(XElement barline, Bar bar, ref int[]? ending, ref bool closeEnding)
    {
        if (One(barline, "repeat") is { } repeat)
        {
            string direction = repeat.Attribute("direction")?.Value ?? "";
            if (direction == "forward") bar.Forward = true;
            else if (direction == "backward")
            {
                // The section plays this many times in all; two unless the score says otherwise.
                int times = int.TryParse(repeat.Attribute("times")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : 2;
                bar.Backward = Math.Clamp(times, 2, 16);
            }
        }
        if (One(barline, "ending") is not { } volta) return;
        int[] passes = Passes(volta.Attribute("number")?.Value);
        switch (volta.Attribute("type")?.Value)
        {
            case "start":
                ending = passes.Length > 0 ? passes : [1];
                bar.Ending = ending;
                break;
            case "stop" or "discontinue":
                bar.Ending ??= passes.Length > 0 ? passes : [1];
                closeEnding = true;
                break;
        }
    }

    private static int[] Passes(string? numbers) =>
        (numbers ?? "").Split([',', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(part => int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int pass) ? pass : 0)
            .Where(pass => pass is > 0 and <= 16)
            .Distinct()
            .ToArray();

    /// <summary>Notes of one voice in order of time, without overlaps.</summary>
    private static void Tidy(Bar bar)
    {
        var sorted = bar.Events.OrderBy(sound => sound.Start).ToList();
        bar.Events.Clear();
        for (int i = 0; i < sorted.Count; i++)
        {
            var sound = sorted[i];
            double end = sound.Start + sound.Beats;
            if (i + 1 < sorted.Count) end = Math.Min(end, sorted[i + 1].Start);
            if (end - sound.Start > Epsilon) bar.Events.Add(sound with { Beats = end - sound.Start });
        }
    }

    /// <summary>
    /// The order in which the bars are heard. A backward repeat goes back to the last forward repeat, or to the end
    /// of the previous repeated section; an ending plays on the passes it is numbered for.
    /// </summary>
    private static List<int> Order(List<Bar> bars, bool repeats)
    {
        var order = new List<int>();
        if (!repeats)
        {
            // Once through: of the endings that follow each other, only the last one is heard.
            for (int i = 0; i < bars.Count; i++)
            {
                if (bars[i].Ending != null && LaterEnding(bars, i)) continue;
                order.Add(i);
            }
            return order;
        }

        int pass = 1, start = 0, index = 0;
        bool returned = false;
        while (index < bars.Count && order.Count < MaxPlayedBars)
        {
            var bar = bars[index];
            if (bar.Forward && !(returned && index == start))
            {
                start = index;
                pass = 1;
            }
            returned = false;
            if (bar.Ending is { } passes && !passes.Contains(pass))
            {
                index++;
                continue;
            }
            order.Add(index);
            if (bar.Backward > 0 && pass < Times(bars, index))
            {
                pass++;
                index = start;
                returned = true;
                continue;
            }
            bool sectionEnds = bar.Backward > 0 || (bar.Ending != null && (index + 1 >= bars.Count || bars[index + 1].Ending == null));
            if (sectionEnds)
            {
                pass = 1;
                start = index + 1;
            }
            index++;
        }
        return order;
    }

    /// <summary>
    /// How many times a repeated section plays: as the repeat says, and at least as many as the highest ending of
    /// the run of endings it closes, so that endings 1, 2 and then 3 are all heard.
    /// </summary>
    private static int Times(List<Bar> bars, int index)
    {
        if (bars[index].Ending == null) return bars[index].Backward;
        int first = index, last = index;
        while (first > 0 && bars[first - 1].Ending != null) first--;
        while (last + 1 < bars.Count && bars[last + 1].Ending != null) last++;
        int highest = bars.Skip(first).Take(last - first + 1).SelectMany(bar => bar.Ending!).DefaultIfEmpty(0).Max();
        return Math.Clamp(Math.Max(bars[index].Backward, highest), 2, 16);
    }

    /// <summary>Whether a later, differently numbered ending follows in the same run of endings.</summary>
    private static bool LaterEnding(List<Bar> bars, int index)
    {
        for (int i = index + 1; i < bars.Count && bars[i].Ending != null; i++)
        {
            if (!bars[i].Ending!.SequenceEqual(bars[index].Ending!)) return true;
        }
        return false;
    }

    /// <summary>The slot as MusicXML text.</summary>
    public static string Export(Melody melody, string title) => Encoding.UTF8.GetString(Write(melody, title));

    /// <summary>
    /// The slot as a one-part score in its time signature, with a pickup as an implicit bar 0: notes crossing a bar
    /// line are tied, triplets are bracketed by beat, and the key signature and the spelling of black keys are those of
    /// the sheet music, which leave the fewest signs to read. Lengths are exact, so the score reads back to the same
    /// melody.
    /// </summary>
    public static byte[] Write(Melody melody, string title)
    {
        melody.Validate(allowEmpty: false);
        var bars = ScoreLayout.Bars(melody);
        var time = ScoreTime.Of(melody);
        int unit = bars.SelectMany(bar => bar).Aggregate(ScoreLayout.Ticks, (divisor, piece) => Gcd(divisor, piece.Length));
        int divisions = ScoreLayout.Ticks / unit;
        string name = Clean(title);
        var settings = new XmlWriterSettings { Indent = true, IndentChars = "  ", NewLineChars = "\n", Encoding = new UTF8Encoding(false) };
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, settings))
        {
            writer.WriteStartDocument(standalone: false);
            writer.WriteDocType("score-partwise", "-//Recordare//DTD MusicXML 4.0 Partwise//EN", "http://www.musicxml.org/dtds/partwise.dtd", null);
            writer.WriteStartElement("score-partwise");
            writer.WriteAttributeString("version", "4.0");
            writer.WriteStartElement("work");
            writer.WriteElementString("work-title", name.Length > 0 ? name : "PrintMelody");
            writer.WriteEndElement();
            writer.WriteStartElement("identification");
            writer.WriteStartElement("encoding");
            writer.WriteElementString("software", "PrintMelody " + UpdateChecker.Format(UpdateChecker.CurrentVersion));
            writer.WriteEndElement();
            writer.WriteEndElement();

            writer.WriteStartElement("part-list");
            writer.WriteStartElement("score-part");
            writer.WriteAttributeString("id", "P1");
            writer.WriteElementString("part-name", "Buzzer");
            writer.WriteStartElement("score-instrument");
            writer.WriteAttributeString("id", "P1-I1");
            writer.WriteElementString("instrument-name", "Square lead");
            writer.WriteEndElement();
            writer.WriteStartElement("midi-instrument");
            writer.WriteAttributeString("id", "P1-I1");
            writer.WriteElementString("midi-channel", "1");
            writer.WriteElementString("midi-program", "81");
            writer.WriteEndElement();
            writer.WriteEndElement();
            writer.WriteEndElement();

            writer.WriteStartElement("part");
            writer.WriteAttributeString("id", "P1");
            for (int index = 0; index < bars.Count; index++)
            {
                writer.WriteStartElement("measure");
                writer.WriteAttributeString("number", Invariant(time.Number(index)));
                // A pickup is bar 0, shorter than its time signature, which notation programs read as an upbeat.
                if (time.Lead(index) > 0) writer.WriteAttributeString("implicit", "yes");
                if (index == 0) WriteStart(writer, divisions, melody.Bpm, time.Signature, ScoreLayout.Key(melody));
                foreach (var piece in bars[index]) WriteNote(writer, piece, unit);
                if (index == bars.Count - 1)
                {
                    writer.WriteStartElement("barline");
                    writer.WriteAttributeString("location", "right");
                    writer.WriteElementString("bar-style", "light-heavy");
                    writer.WriteEndElement();
                }
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
            writer.WriteEndElement();
            writer.WriteEndDocument();
        }
        return stream.ToArray();
    }

    /// <summary>Writes MusicXML, or the compressed .mxl archive for that extension, replacing a file only once written.</summary>
    public static void Save(string path, Melody melody, string title)
    {
        byte[] score = Write(melody, title);
        byte[] data = Path.GetExtension(path).Equals(".mxl", StringComparison.OrdinalIgnoreCase) ? Compress(score) : score;
        string target = Path.GetFullPath(path);
        string temp = Path.Combine(Path.GetDirectoryName(target)!, Path.GetRandomFileName());
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) file.Write(data);
            File.Move(temp, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    /// <summary>The .mxl archive: an uncompressed mimetype first, the container, then the score.</summary>
    public static byte[] Compress(byte[] score)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var mimetype = archive.CreateEntry("mimetype", CompressionLevel.NoCompression).Open())
                mimetype.Write(Encoding.ASCII.GetBytes("application/vnd.recordare.musicxml"));
            using (var container = archive.CreateEntry("META-INF/container.xml").Open())
                container.Write(Encoding.UTF8.GetBytes(ContainerXml));
            using (var entry = archive.CreateEntry("score.musicxml").Open())
                entry.Write(score);
        }
        return stream.ToArray();
    }

    private static string Invariant(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static int Gcd(int a, int b)
    {
        while (b != 0) (a, b) = (b, a % b);
        return Math.Abs(a);
    }

    private static void WriteStart(XmlWriter writer, int divisions, int bpm, TimeSignature signature, int key)
    {
        writer.WriteStartElement("attributes");
        writer.WriteElementString("divisions", Invariant(divisions));
        writer.WriteStartElement("key");
        writer.WriteElementString("fifths", Invariant(key));
        writer.WriteEndElement();
        writer.WriteStartElement("time");
        writer.WriteElementString("beats", Invariant(signature.Beats));
        writer.WriteElementString("beat-type", Invariant(signature.BeatType));
        writer.WriteEndElement();
        writer.WriteStartElement("clef");
        writer.WriteElementString("sign", "G");
        writer.WriteElementString("line", "2");
        writer.WriteEndElement();
        writer.WriteEndElement();

        writer.WriteStartElement("direction");
        writer.WriteAttributeString("placement", "above");
        writer.WriteStartElement("direction-type");
        writer.WriteStartElement("metronome");
        writer.WriteElementString("beat-unit", "quarter");
        writer.WriteElementString("per-minute", Invariant(bpm));
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteStartElement("sound");
        writer.WriteAttributeString("tempo", Invariant(bpm));
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    private static void WriteNote(XmlWriter writer, ScoreNote piece, int unit)
    {
        writer.WriteStartElement("note");
        if (piece.Pitch is int pitch)
        {
            // A sharp is written on the letter below, a flat on the letter above.
            int alter = piece.Alter, natural = pitch - alter;
            char letter = Melody.NoteNames[natural % 12][0];
            int octave = natural / 12 - 1;
            writer.WriteStartElement("pitch");
            writer.WriteElementString("step", letter.ToString());
            if (alter != 0) writer.WriteElementString("alter", Invariant(alter));
            writer.WriteElementString("octave", Invariant(octave));
            writer.WriteEndElement();
        }
        else
        {
            writer.WriteStartElement("rest");
            if (piece.WholeBar) writer.WriteAttributeString("measure", "yes");
            writer.WriteEndElement();
        }
        writer.WriteElementString("duration", Invariant(piece.Length / unit));
        WriteTies(writer, "tie", piece);
        writer.WriteElementString("voice", "1");
        writer.WriteElementString("type", piece.Type);
        for (int dot = 0; dot < piece.Dots; dot++) writer.WriteElementString("dot", "");
        if (piece.Accidental != null) writer.WriteElementString("accidental", piece.Accidental);
        if (piece.Tuplet > 0)
        {
            writer.WriteStartElement("time-modification");
            writer.WriteElementString("actual-notes", Invariant(piece.Tuplet));
            writer.WriteElementString("normal-notes", Invariant(piece.Normal > 0 ? piece.Normal : piece.Tuplet == 3 ? 2 : 4));
            writer.WriteEndElement();
        }
        if (piece.TieStop || piece.TieStart || piece.TupletStart || piece.TupletStop)
        {
            writer.WriteStartElement("notations");
            WriteTies(writer, "tied", piece);
            if (piece.TupletStart)
            {
                writer.WriteStartElement("tuplet");
                writer.WriteAttributeString("type", "start");
                writer.WriteAttributeString("bracket", "yes");
                writer.WriteEndElement();
            }
            if (piece.TupletStop)
            {
                writer.WriteStartElement("tuplet");
                writer.WriteAttributeString("type", "stop");
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
        }
        writer.WriteEndElement();
    }

    private static void WriteTies(XmlWriter writer, string element, ScoreNote piece)
    {
        if (piece.TieStop)
        {
            writer.WriteStartElement(element);
            writer.WriteAttributeString("type", "stop");
            writer.WriteEndElement();
        }
        if (piece.TieStart)
        {
            writer.WriteStartElement(element);
            writer.WriteAttributeString("type", "start");
            writer.WriteEndElement();
        }
    }
}
