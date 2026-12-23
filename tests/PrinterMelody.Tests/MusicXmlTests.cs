using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Windows.Forms;
using System.Xml.Linq;
using PrinterMelody.App;
using PrinterMelody.Core;

namespace PrinterMelody.Tests;

/// <summary>MusicXML: scores from MuseScore and other notation editors read as one buzzer line, and slots written as scores.</summary>
public class MusicXmlTests
{
    private static string Pitches(Melody melody) =>
        string.Join(" ", melody.Notes.Select(note => note.IsRest ? "z" : note.Name + note.Octave));

    private static double[] Beats(Melody melody) => melody.Notes.Select(note => Math.Round(note.Beats, 6)).ToArray();

    /// <summary>A note such as C5, D#5 or Eb5; extra elements go before the pitch (chord, grace, cue) or after the duration.</summary>
    private static string Note(string pitch, double duration, string before = "", string after = "")
    {
        int alter = pitch.Contains('#') ? 1 : pitch.Length > 2 && pitch[1] == 'b' ? -1 : 0;
        string alterXml = alter != 0 ? $"<alter>{alter}</alter>" : "";
        string durationXml = duration > 0 ? $"<duration>{duration.ToString(CultureInfo.InvariantCulture)}</duration>" : "";
        return $"<note>{before}<pitch><step>{pitch[0]}</step>{alterXml}<octave>{pitch[^1]}</octave></pitch>{durationXml}{after}</note>";
    }

    private static string Rest(double duration, string after = "") =>
        $"<note><rest/><duration>{duration.ToString(CultureInfo.InvariantCulture)}</duration>{after}</note>";

    private static string Part(string id, params string[] measures) =>
        $"<part id=\"{id}\">" + string.Concat(measures.Select((body, index) => $"<measure number=\"{index + 1}\">{body}</measure>")) + "</part>";

    private static string Score(string parts, string partList = "<score-part id=\"P1\"><part-name>Flute</part-name></score-part>", string header = "<movement-title>Test tune</movement-title>") =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
        "<!DOCTYPE score-partwise PUBLIC \"-//Recordare//DTD MusicXML 4.0 Partwise//EN\" \"http://www.musicxml.org/dtds/partwise.dtd\">\n" +
        $"<score-partwise version=\"4.0\">{header}<part-list>{partList}</part-list>{parts}</score-partwise>";

    private static XDocument Load(string xml) => MusicXml.Load(Encoding.UTF8.GetBytes(xml));

    /// <summary>An exported score, read without fetching its DTD.</summary>
    private static XDocument Parse(string xml)
    {
        using var reader = System.Xml.XmlReader.Create(new StringReader(xml), new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Ignore });
        return XDocument.Load(reader);
    }

    private const string FourFour = "<attributes><divisions>1</divisions><time><beats>4</beats><beat-type>4</beat-type></time></attributes>";

    [Fact]
    public void Import_ReadsPitchesLengthsTiesAndTempo()
    {
        var score = Load(Score(Part("P1",
            "<attributes><divisions>2</divisions></attributes>" +
            "<direction><direction-type><metronome><beat-unit>quarter</beat-unit><per-minute>100</per-minute></metronome></direction-type><sound tempo=\"100\"/></direction>" +
            Note("C5", 2) + Note("D#5", 1) + Note("Eb5", 1) + Rest(2) + Note("F5", 2, after: "<tie type=\"start\"/>"),
            Note("F5", 4, after: "<tie type=\"stop\"/>") + Note("Bb4", 4))));
        var result = MusicXml.Import(score);
        Assert.Equal("Test tune", result.Title);
        Assert.Equal(100, result.Melody.Bpm);
        Assert.Equal("C5 D#5 D#5 z F5 A#4", Pitches(result.Melody));
        Assert.Equal([1, 0.5, 0.5, 1, 3, 2], Beats(result.Melody));
        Assert.Equal("5 notes at 100 BPM.", result.Report);
    }

    [Fact]
    public void Import_KeepsTheTopNoteOfChords_AndLeavesOutGraceAndCueNotes()
    {
        var result = MusicXml.Import(Load(Score(Part("P1", FourFour +
            Note("C5", 1) + Note("E5", 1, before: "<chord/>") + Note("G5", 1, before: "<chord/>") +
            Note("D5", 0, before: "<grace/>") + Note("A4", 1) +
            Note("B4", 1, before: "<cue/>") + Note("C5", 1)))));
        Assert.Equal("G5 A4 z C5", Pitches(result.Melody));
        Assert.Equal([1, 1, 1, 1], Beats(result.Melody));
        Assert.Equal((1, 1), (result.Chords, result.Graces));
        Assert.Equal("3 notes at 120 BPM. 1 chord(s) reduced to their top note. 1 grace note(s) left out.", result.Report);
    }

    [Fact]
    public void Import_FollowsTheFirstVoiceOfTheTopStaff_ThroughBackupAndForward()
    {
        string voice1 = "<voice>1</voice><staff>1</staff>", voice2 = "<voice>2</voice><staff>1</staff>", bass = "<voice>5</voice><staff>2</staff>";
        var result = MusicXml.Import(Load(Score(Part("P1",
            "<attributes><divisions>1</divisions><staves>2</staves></attributes>" +
            Note("C5", 2, after: voice1) + Note("D5", 2, after: voice1) +
            "<backup><duration>4</duration></backup>" + Note("G4", 4, after: voice2) +
            "<backup><duration>4</duration></backup>" + Note("C3", 4, after: bass),
            "<forward><duration>2</duration><voice>1</voice></forward>" + Note("E5", 2, after: voice1) +
            "<backup><duration>4</duration></backup>" + Note("C3", 4, after: bass)))));
        Assert.Equal("C5 D5 z E5", Pitches(result.Melody));
        Assert.Equal([2, 2, 2, 2], Beats(result.Melody));
        Assert.True(result.OtherVoices);
        Assert.EndsWith("Only the first voice was imported.", result.Report);
    }

    /// <summary>
    /// Bars as whole notes in octave 5: "|:" starts a repeat, ":|" ends one (":|x3" plays it three times) and "[1,2]"
    /// puts the bar under a numbered ending.
    /// </summary>
    private static XDocument Bars(string bars)
    {
        var measures = bars.Split(' ').Select(spec =>
        {
            bool forward = spec.StartsWith("|:", StringComparison.Ordinal);
            if (forward) spec = spec[2..];
            int times = 0;
            int marker = spec.IndexOf(":|", StringComparison.Ordinal);
            bool backward = marker >= 0;
            if (backward)
            {
                string suffix = spec[(marker + 2)..];
                times = suffix.StartsWith('x') ? int.Parse(suffix[1..], CultureInfo.InvariantCulture) : 0;
                spec = spec[..marker];
            }
            string? ending = null;
            int open = spec.IndexOf('[');
            if (open >= 0)
            {
                ending = spec[(open + 1)..spec.IndexOf(']')].Replace(",", ", ");
                spec = spec[..open];
            }
            string left = forward || ending != null
                ? "<barline location=\"left\">" + (ending != null ? $"<ending number=\"{ending}\" type=\"start\"/>" : "")
                    + (forward ? "<repeat direction=\"forward\"/>" : "") + "</barline>"
                : "";
            string right = backward || ending != null
                ? "<barline location=\"right\">" + (ending != null ? $"<ending number=\"{ending}\" type=\"{(backward ? "stop" : "discontinue")}\"/>" : "")
                    + (backward ? "<repeat direction=\"backward\"" + (times > 0 ? $" times=\"{times}\"" : "") + "/>" : "") + "</barline>"
                : "";
            return left + Note(spec + "5", 4) + right;
        }).ToArray();
        measures[0] = FourFour + measures[0];
        return Load(Score(Part("P1", measures)));
    }

    [Theory]
    [InlineData("C D[1]:| E[2] F", true, "C5 D5 C5 E5 F5")]
    [InlineData("C D[1]:| E[2] F", false, "C5 E5 F5")]
    [InlineData("C:|x3 D", true, "C5 C5 C5 D5")]
    [InlineData("C:|x3 D", false, "C5 D5")]
    [InlineData("C |:D E:| F", true, "C5 D5 E5 D5 E5 F5")]
    [InlineData("C D[1,2]:| E[3]", true, "C5 D5 C5 D5 C5 E5")]
    [InlineData("C D[1,2]:| E[3]", false, "C5 E5")]
    [InlineData("|:C D:| |:E F:|", true, "C5 D5 C5 D5 E5 F5 E5 F5")]
    [InlineData("C:| D:|", true, "C5 C5 D5 D5")]
    [InlineData("C |:D", true, "C5 D5")]
    public void Import_PlaysRepeatsAndEndings_OrOnceWithTheLastEnding(string bars, bool repeats, string expected) =>
        Assert.Equal(expected, Pitches(MusicXml.Import(Bars(bars), repeats: repeats).Melody));

    [Fact]
    public void Import_SoundsTransposingInstruments_AtConcertPitch()
    {
        // A B-flat trumpet reads D and sounds C; a part written an octave up sounds where it is meant.
        var trumpet = MusicXml.Import(Load(Score(Part("P1",
            "<attributes><divisions>1</divisions><transpose><diatonic>-1</diatonic><chromatic>-2</chromatic></transpose></attributes>" +
            Note("D5", 1) + Note("E5", 1) + Note("F#5", 1)))));
        Assert.Equal("C5 D5 E5", Pitches(trumpet.Melody));
        var octave = MusicXml.Import(Load(Score(Part("P1",
            "<attributes><divisions>1</divisions><transpose><chromatic>0</chromatic><octave-change>-1</octave-change></transpose></attributes>" +
            Note("C6", 1) + Note("G6", 1)))));
        Assert.Equal("C5 G5", Pitches(octave.Melody));
    }

    [Fact]
    public void Import_ReadsTheMetronome_AndKeepsTempoChangesAsLengths()
    {
        // Dotted quarter = 80 is 120 quarter notes a minute.
        string dotted = "<direction><direction-type><metronome><beat-unit>quarter</beat-unit><beat-unit-dot/><per-minute>80</per-minute></metronome></direction-type></direction>";
        var slower = MusicXml.Import(Load(Score(Part("P1",
            FourFour + dotted + Note("C5", 1) + Note("D5", 1) + Rest(2),
            "<sound tempo=\"60\"/>" + Note("E5", 1) + Note("F5", 1) + Rest(2)))));
        Assert.Equal(120, slower.Melody.Bpm);
        Assert.Equal([1, 1, 2, 2, 2, 4], Beats(slower.Melody));
        Assert.Equal(1, slower.TempoChanges);
        Assert.EndsWith("1 tempo change(s) kept as note lengths.", slower.Report);

        // 400 is beyond the editor: half the tempo with half the lengths keeps the timing.
        var fast = MusicXml.Import(Load(Score(Part("P1", FourFour + "<sound tempo=\"400\"/>" + Note("C5", 1) + Note("D5", 1)))));
        Assert.Equal((200, 0.5), (fast.Melody.Bpm, fast.Melody.Notes[0].Beats));
    }

    private static string Duet =>
        Score(Part("P1", FourFour + Note("C6", 2) + Note("D6", 2)) +
              Part("P2", FourFour + "<sound tempo=\"90\"/>" + Note("C4", 1) + Note("E4", 1) + Note("G4", 2)) +
              Part("P3", FourFour + "<note><unpitched><display-step>E</display-step><display-octave>4</display-octave></unpitched><duration>4</duration></note>"),
            "<score-part id=\"P1\"><part-name>Flute</part-name></score-part>" +
            "<score-part id=\"P2\"><part-name>Piano</part-name></score-part>" +
            "<score-part id=\"P3\"><part-name></part-name><part-abbreviation>Perc.</part-abbreviation></score-part>",
            "<work><work-title>Duet</work-title></work>");

    [Fact]
    public void Parts_AreListed_AndTheChosenOneIsImported_WithTheTempoOfTheTopPart()
    {
        var score = Load(Duet);
        var parts = MusicXml.Parts(score);
        Assert.Equal(["Flute", "Piano", "Perc."], parts.Select(part => part.Name));
        Assert.Equal([2, 3, 0], parts.Select(part => part.Notes));
        Assert.Equal("2   Piano   ·   3 notes   ·   C4–G4", parts[1].ToString());
        Assert.Equal("3   Perc.   ·   no notes", parts[2].ToString());

        var flute = MusicXml.Import(score, 0);
        Assert.Equal(("Duet", "Flute", 90), (flute.Title, flute.Part, flute.Melody.Bpm));
        var piano = MusicXml.Import(score, 1);
        Assert.Equal("C4 E4 G4", Pitches(piano.Melody));
        Assert.StartsWith("Part: Piano. 3 notes at 90 BPM.", piano.Report);
        var error = Assert.Throws<FormatException>(() => MusicXml.Import(score, 2));
        Assert.Equal("No notes found in this part.", error.Message);
    }

    [Fact]
    public void Import_LeavesOutSilentBars_AndKeepsTheRestsBetweenNotes()
    {
        var result = MusicXml.Import(Load(Score(Part("P1",
            FourFour + "<note><rest measure=\"yes\"/><duration>4</duration></note>",
            "<note><rest measure=\"yes\"/><duration>4</duration></note>",
            Rest(1) + Note("C5", 1) + Note("D5", 2),
            Note("E5", 2) + Rest(2),
            "<note><rest measure=\"yes\"/><duration>4</duration></note>"))));
        Assert.Equal("z C5 D5 E5 z", Pitches(result.Melody));
        Assert.Equal([1, 1, 2, 2, 2], Beats(result.Melody));
        Assert.Equal(3, result.SilentBars);
        Assert.EndsWith("3 silent bar(s) at the start or end left out.", result.Report);
    }

    private static byte[] Zip(params (string Name, byte[] Data)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(data);
            }
        }
        return stream.ToArray();
    }

    [Fact]
    public void Load_OpensCompressedMxl_ByItsContainer()
    {
        byte[] music = Encoding.UTF8.GetBytes(Score(Part("P1", FourFour + Note("G5", 4))));
        byte[] container = Encoding.UTF8.GetBytes(
            "<container><rootfiles><rootfile full-path=\"cover.pdf\" media-type=\"application/pdf\"/>" +
            "<rootfile full-path=\"music/song.xml\"/></rootfiles></container>");
        var withContainer = MusicXml.Load(Zip(("META-INF/container.xml", container), ("cover.pdf", [37, 80, 68, 70]), ("music/song.xml", music)));
        Assert.Equal("G5", Pitches(MusicXml.Import(withContainer).Melody));

        var bare = MusicXml.Load(Zip(("song.musicxml", music)));
        Assert.Equal("G5", Pitches(MusicXml.Import(bare).Melody));

        Assert.Equal("The MXL archive is damaged.", Assert.Throws<FormatException>(() => MusicXml.Load([(byte)'P', (byte)'K', 3, 4, 1, 2, 3])).Message);
        Assert.Equal("The MXL archive holds no MusicXML score.", Assert.Throws<FormatException>(() => MusicXml.Load(Zip(("notes.txt", [65])))).Message);
    }

    [Fact]
    public void Load_RefusesOtherXml_AndNeverExpandsEntities()
    {
        Assert.Contains("timewise", Assert.Throws<FormatException>(() => Load("<score-timewise version=\"4.0\"/>")).Message);
        Assert.Equal("Not a MusicXML score.", Assert.Throws<FormatException>(() => Load("<html><body/></html>")).Message);
        Assert.StartsWith("Not a readable MusicXML file:", Assert.Throws<FormatException>(() => Load("hello")).Message);

        // A score cannot make the studio read a local file or build a billion laughs.
        string external = "<?xml version=\"1.0\"?><!DOCTYPE score-partwise [<!ENTITY secret SYSTEM \"file:///C:/Windows/win.ini\">]>" +
            "<score-partwise><movement-title>&secret;</movement-title></score-partwise>";
        Assert.Throws<FormatException>(() => Load(external));
        string laughs = "<?xml version=\"1.0\"?><!DOCTYPE lolz [<!ENTITY lol \"lol\"><!ENTITY lol2 \"&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;\">" +
            "<!ENTITY lol3 \"&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;\">]><score-partwise><movement-title>&lol3;</movement-title></score-partwise>";
        Assert.Throws<FormatException>(() => Load(laughs));
    }

    [Fact]
    public void Export_WritesBarsTiesAccidentalsAndTriplets()
    {
        var melody = new Melody
        {
            Bpm = 90,
            Notes =
            [
                new Note("C#", 5, 1), new Note("D", 5, 1), new Note("C", 5, 1), new Note("D", 6, 3),
                new Note("R", 0, 6), new Note("E", 5, 1.0 / 3), new Note("F", 5, 1.0 / 3), new Note("G", 5, 1.0 / 3),
            ],
        };
        string xml = MusicXml.Export(melody, "  Start   M1 ");
        Assert.Contains("<!DOCTYPE score-partwise PUBLIC \"-//Recordare//DTD MusicXML 4.0 Partwise//EN\"", xml);
        var root = Parse(xml).Root!;
        Assert.Equal("4.0", root.Attribute("version")!.Value);
        Assert.Equal("Start M1", root.Element("work")!.Element("work-title")!.Value);
        var measures = root.Element("part")!.Elements("measure").ToList();
        Assert.Equal(4, measures.Count);
        Assert.Equal("3", measures[0].Descendants("divisions").Single().Value);
        Assert.Equal("90", measures[0].Descendants("per-minute").Single().Value);

        // C sharp rising to D, C natural again, then D tied over the bar line; no key signature.
        Assert.Equal("0", measures[0].Descendants("fifths").Single().Value);
        var first = measures[0].Elements("note").ToList();
        Assert.Equal(["sharp", null, "natural", null], first.Select(note => note.Element("accidental")?.Value));
        Assert.Equal("start", first[3].Element("tie")!.Attribute("type")!.Value);
        var second = measures[1].Elements("note").ToList();
        Assert.Equal(("stop", "half", "half"), (second[0].Element("tie")!.Attribute("type")!.Value, second[0].Element("type")!.Value, second[1].Element("type")!.Value));
        Assert.Equal("yes", measures[2].Element("note")!.Element("rest")!.Attribute("measure")!.Value);

        // Three eighth-note triplets under one bracket, and the final bar line.
        var triplets = measures[3].Elements("note").ToList();
        Assert.All(triplets, note => Assert.Equal("3", note.Element("time-modification")!.Element("actual-notes")!.Value));
        Assert.Equal(["start", null, "stop"], triplets.Select(note => note.Element("notations")?.Element("tuplet")?.Attribute("type")!.Value));
        Assert.Equal("light-heavy", measures[3].Element("barline")!.Element("bar-style")!.Value);
    }

    [Fact]
    public void Export_WritesTheBlackKeysOfAFlatKeyAsFlats_AndReadsBackTheSamePitches()
    {
        // G minor: B-flat and E-flat belong to its key, the leading tone F sharp does not; the B natural of the second
        // bar cancels its B-flat.
        var melody = new Melody { Bpm = 100 };
        foreach (var (name, octave, beats) in new (string, int, double)[]
        {
            ("G", 5, 1), ("A#", 5, 1), ("D#", 5, 0.5), ("D", 5, 0.5), ("A#", 5, 1),
            ("A#", 5, 1), ("B", 5, 1), ("F#", 5, 1), ("G", 5, 1),
        })
        {
            melody.Notes.Add(new Note(name, octave, beats));
        }
        static string Written(XElement note) => note.Descendants("step").Single().Value
            + (note.Descendants("alter").SingleOrDefault()?.Value switch { "-1" => "b", "1" => "#", _ => "" })
            + note.Descendants("octave").Single().Value;
        var notes = Parse(MusicXml.Export(melody, "G minor")).Descendants("note").ToList();
        Assert.Equal(["G5", "Bb5", "Eb5", "D5", "Bb5", "Bb5", "B5", "F#5", "G5"], notes.Select(Written));
        // Two flats in the key signature: only the B natural and the F sharp show a sign.
        Assert.Equal("-2", Parse(MusicXml.Export(melody, "G minor")).Descendants("fifths").Single().Value);
        Assert.Equal([null, null, null, null, null, null, "natural", "sharp", null], notes.Select(note => note.Element("accidental")?.Value));

        var again = MusicXml.Import(MusicXml.Load(MusicXml.Write(melody, "G minor"))).Melody;
        Assert.Equal(Pitches(melody), Pitches(again));
        Assert.Equal(Beats(melody), Beats(again));
    }

    [Fact]
    public void Export_ReadsBackToTheSameMelody_WithTupletsDotsAndLongNotes()
    {
        var melody = new Melody { Bpm = 96 };
        foreach (var (name, octave, beats) in new (string, int, double)[]
        {
            ("C", 5, 1.0 / 3), ("D#", 5, 1.0 / 3), ("E", 5, 1.0 / 3), ("F#", 5, 1.5), ("G", 5, 0.5), ("R", 0, 0.25), ("A", 5, 0.75),
            ("A#", 4, 2.0 / 3), ("B", 4, 2.0 / 3), ("C", 6, 2.0 / 3), ("C#", 6, 5), ("R", 0, 4), ("D", 6, 0.2), ("E", 6, 0.2),
            ("F", 6, 0.2), ("G", 6, 0.2), ("A", 6, 0.2), ("C", 7, 1.0 / 6), ("B", 6, 1.0 / 6), ("A", 6, 2.0 / 3), ("G#", 5, 0.125),
            ("G", 5, 0.375), ("C", 4, 2.5),
        })
        {
            melody.Notes.Add(new Note(name, octave, beats));
        }
        var again = MusicXml.Import(MusicXml.Load(MusicXml.Write(melody, "Round trip"))).Melody;
        Assert.Equal(melody.Bpm, again.Bpm);
        Assert.Equal(Pitches(melody), Pitches(again));
        Assert.Equal(Beats(melody), Beats(again));

        // Quintuplets are written five in the time of four.
        var quintuplets = Parse(MusicXml.Export(melody, "x")).Descendants("time-modification")
            .Count(modification => modification.Element("actual-notes")!.Value == "5" && modification.Element("normal-notes")!.Value == "4");
        Assert.Equal(5, quintuplets);
    }

    [Fact]
    public void Export_WritesFreeDivisionsAsTuplets_AndReadsThemBackExactly()
    {
        // Seven notes in a beat, then nine in a beat with a rest among them: 960ths can only round their lengths.
        var melody = new Melody { Bpm = 84 };
        foreach (string name in new[] { "C", "D", "E", "F", "G", "A", "B" }) melody.Notes.Add(new Note(name, 5, 1.0 / 7));
        melody.Notes.Add(new Note("C", 6, 3));
        for (int i = 0; i < 9; i++) melody.Notes.Add(i == 4 ? new Note("R", 0, 1.0 / 9) : new Note("E", 5, 1.0 / 9));
        melody.Notes.Add(new Note("D", 5, 3));

        var measures = Parse(MusicXml.Export(melody, "Free")).Root!.Element("part")!.Elements("measure").ToList();
        string Tuplets(XElement measure) => string.Join(" ", measure.Elements("note").Select(note =>
            note.Element("time-modification") is { } modification
                ? $"{note.Element("type")!.Value}:{modification.Element("actual-notes")!.Value}/{modification.Element("normal-notes")!.Value}"
                : "-"));
        // As notation writes them: seven 16ths in the time of four, nine 32nds in the time of eight.
        Assert.Equal(string.Join(" ", Enumerable.Repeat("16th:7/4", 7)) + " -", Tuplets(measures[0]));
        Assert.Equal(string.Join(" ", Enumerable.Repeat("32nd:9/8", 9)) + " -", Tuplets(measures[1]));
        foreach (var measure in measures)
        {
            var brackets = measure.Descendants("tuplet").Select(tuplet => tuplet.Attribute("type")!.Value);
            Assert.Equal(["start", "stop"], brackets);
        }
        Assert.Equal("yes", measures[0].Descendants("tuplet").First().Attribute("bracket")!.Value);

        var again = MusicXml.Import(MusicXml.Load(MusicXml.Write(melody, "Free"))).Melody;
        Assert.Equal(Pitches(melody), Pitches(again));
        Assert.Equal(Beats(melody), Beats(again));
    }

    [Fact]
    public void Save_WritesPlainOrCompressedScores_ByExtension()
    {
        string folder = Path.Combine(Path.GetTempPath(), "printmelody-musicxml-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var melody = new Melody { Bpm = 132, Notes = [new Note("E", 5, 0.5), new Note("G", 5, 0.5), new Note("C", 6, 3)] };
            string plain = Path.Combine(folder, "slot.musicxml"), packed = Path.Combine(folder, "slot.mxl");
            File.WriteAllText(plain, "old");
            MusicXml.Save(plain, melody, "Slot");
            MusicXml.Save(packed, melody, "Slot");
            Assert.StartsWith("<?xml", File.ReadAllText(plain));
            Assert.Equal(["slot.musicxml", "slot.mxl"], Directory.GetFiles(folder).Select(path => Path.GetFileName(path)).Order());
            foreach (string path in new[] { plain, packed })
            {
                var again = MusicXml.Import(MusicXml.Load(path)).Melody;
                Assert.Equal((132, "E5 G5 C6"), (again.Bpm, Pitches(again)));
            }
            using var archive = ZipFile.OpenRead(packed);
            var mimetype = archive.Entries[0];
            Assert.Equal(("mimetype", mimetype.Length), (mimetype.FullName, mimetype.CompressedLength));
            using var reader = new StreamReader(mimetype.Open());
            Assert.Equal("application/vnd.recordare.musicxml", reader.ReadToEnd());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The import window for a duet, as the translation test walks it.</summary>
    internal static Form Example(MainForm form)
    {
        var score = Load(Duet);
        return form.BuildMusicXmlImportDialog("duet.musicxml", score, MusicXml.Parts(score)).Dialog;
    }

    [Fact]
    public void Studio_OffersMusicXml_AndTheWindowDescribesEachPart() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        Assert.Contains("Import MusicXML…", form.BuildComposeMenu().Items.OfType<ToolStripMenuItem>().Select(item => item.Text));
        Assert.Contains("MusicXML score…", form.BuildExportMenu().Items.OfType<ToolStripMenuItem>().Select(item => item.Text));

        var score = Load(Duet);
        var (dialog, parts, repeats) = form.BuildMusicXmlImportDialog("duet.musicxml", score, MusicXml.Parts(score));
        using (dialog)
        {
            var report = dialog.Controls.OfType<Label>().Last();
            var import = dialog.Controls.OfType<DarkButton>().Single(button => button.Text == "Import");
            Assert.Equal((3, 0), (parts.Items.Count, parts.SelectedIndex));
            Assert.Equal("Part: Flute. 2 notes at 90 BPM.", report.Text);
            Assert.True(import.Enabled);

            parts.SelectedIndex = 2;
            Assert.Equal("No notes found in this part.", report.Text);
            Assert.False(import.Enabled);

            parts.SelectedIndex = 1;
            repeats.Checked = !repeats.Checked;
            Assert.StartsWith("Part: Piano. 3 notes", report.Text);
            Assert.True(import.Enabled);
        }
    });
}
