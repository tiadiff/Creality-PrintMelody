using System.Globalization;
using PrinterMelody.App;
using PrinterMelody.Core;

namespace PrinterMelody.Tests;

/// <summary>ABC notation: tunes from folk-tune sites read as one buzzer line, and slots written as tunes.</summary>
public class AbcNotationTests
{
    private static string Pitches(Melody melody) =>
        string.Join(" ", melody.Notes.Select(note => note.IsRest ? "z" : note.Name + note.Octave));

    [Fact]
    public void Import_ReadsKeyLengthsAndBrokenRhythm()
    {
        const string tune = """
            X:1
            T:Ode to Joy
            M:4/4
            L:1/4
            Q:1/4=120
            K:D
            FFGA|AGFE|DDEF|F>EE2|]
            """;
        var result = AbcNotation.Import(tune);
        Assert.Equal("Ode to Joy", result.Title);
        Assert.Equal(120, result.Melody.Bpm);
        Assert.Equal("F#4 F#4 G4 A4 A4 G4 F#4 E4 D4 D4 E4 F#4 F#4 E4 E4", Pitches(result.Melody));
        Assert.Equal([1.5, 0.5, 2], result.Melody.Notes.TakeLast(3).Select(note => note.Beats));
        Assert.Equal("15 notes at 120 BPM.", result.Report);
    }

    [Fact]
    public void Import_KeepsAnAccidentalUntilTheBarLine_InEveryOctave()
    {
        var result = AbcNotation.Import("X:1\nL:1/8\nK:C\n^c c =c c | c _B B ^^G | ^f F |");
        Assert.Equal("C#5 C#5 C5 C5 C5 A#4 A#4 A4 F#5 F#4", Pitches(result.Melody));
        Assert.All(result.Melody.Notes, note => Assert.Equal(0.5, note.Beats));
    }

    [Theory]
    [InlineData("|:C D|1 E F:|2 G A|]", true, "C4 D4 E4 F4 C4 D4 G4 A4")]
    [InlineData("|:C D|1 E F:|2 G A|]", false, "C4 D4 G4 A4")]
    [InlineData("|:c::d:|", true, "C5 C5 D5 D5")]
    [InlineData("|:c::d:|", false, "C5 D5")]
    [InlineData("e:|f", true, "E5 E5 F5")]
    [InlineData("|:C|1 D:|2 E:|3 F|]", true, "C4 D4 C4 E4 C4 F4")]
    [InlineData("|:C|1 D:|2 E:|3 F|]", false, "C4 F4")]
    [InlineData("|:C [1 D :| [2 E |]", true, "C4 D4 C4 E4")]
    [InlineData("|:C D || E F:| G", true, "C4 D4 E4 F4 C4 D4 E4 F4 G4")]
    [InlineData("C D || E F :| G", true, "C4 D4 E4 F4 E4 F4 G4")]
    [InlineData("|:C|1 D:|2 E|| F :|", true, "C4 D4 C4 E4 F4 F4")]
    public void Import_PlaysRepeatsAndEndings_OrOnceWithTheLastEnding(string body, bool repeats, string expected) =>
        Assert.Equal(expected, Pitches(AbcNotation.Import("X:1\nL:1/4\nK:C\n" + body, repeats).Melody));

    [Fact]
    public void Import_ReadsTupletsTiesAndChords_AndLeavesOutOrnaments()
    {
        var result = AbcNotation.Import("X:1\nL:1/8\nK:C\n(3cde f2- f2 [CEG]2 {g}a !trill!b ~c \"Am\"d|");
        Assert.Equal("C5 D5 E5 F5 G4 A5 B5 C5 D5", Pitches(result.Melody));
        Assert.Equal([1.0 / 3, 1.0 / 3, 1.0 / 3, 2, 1, 0.5, 0.5, 0.5, 0.5], result.Melody.Notes.Select(note => note.Beats));
        Assert.Equal((1, 1), (result.Chords, result.Graces));
        Assert.Equal("9 notes at 120 BPM. 1 chord(s) reduced to their top note. 1 grace note(s) left out.", result.Report);
        Assert.Equal("G4 C5", Pitches(AbcNotation.Import("X:1\nL:1/4\nK:C\n+CEG+ c|").Melody));

        // Empty or unmatched marks are old line breaks, not decorations that hide notes.
        Assert.Equal("C5 B4 A4 D5", Pitches(AbcNotation.Import("X:1\nL:1/4\nK:C\nc !![GB]A!! d!|").Melody));
    }

    [Fact]
    public void Import_ReadsBrokenRhythmInBothDirections() =>
        Assert.Equal([0.75, 0.25, 0.25, 0.75, 0.875, 0.125],
            AbcNotation.Import("X:1\nL:1/8\nK:C\nA>B A<B A>>B|").Melody.Notes.Select(note => note.Beats));

    [Fact]
    public void Import_TurnsTempoAndUnitIntoBeatsPerMinute()
    {
        // 6/8 counts in eighths and its beat is a dotted quarter: 80 of them are 120 quarter notes.
        var jig = AbcNotation.Import("X:1\nM:6/8\nQ:3/8=80\nK:Em\nGFE B2A|");
        Assert.Equal(120, jig.Melody.Bpm);
        Assert.Equal("G4 F#4 E4 B4 A4", Pitches(jig.Melody));
        Assert.Equal([0.5, 0.5, 0.5, 1, 0.5], jig.Melody.Notes.Select(note => note.Beats));

        // Below 3/4 the unit is a sixteenth; the older Q:240 counts unit notes.
        Assert.Equal([0.25, 0.25], AbcNotation.Import("X:1\nM:2/4\nK:C\nCD|").Melody.Notes.Select(note => note.Beats));
        Assert.Equal(120, AbcNotation.Import("X:1\nL:1/8\nQ:240\nK:C\nCD|").Melody.Bpm);

        // 400 BPM is outside the editor: half the tempo with half the lengths keeps the timing.
        var fast = AbcNotation.Import("X:1\nL:1/8\nQ:1/4=400\nK:C\nCD|").Melody;
        Assert.Equal((200, 0.25), (fast.Bpm, fast.Notes[0].Beats));

        var slower = AbcNotation.Import("X:1\nL:1/4\nQ:1/4=120\nK:C\nC D [Q:1/4=60] E F|");
        Assert.Equal([1, 1, 2, 2], slower.Melody.Notes.Select(note => note.Beats));
        Assert.EndsWith("1 tempo change(s) kept as note lengths.", slower.Report);
    }

    [Theory]
    [InlineData("Ador", "C4 D4 E4 F#4 G4 A4 B4")]
    [InlineData("Bb", "C4 D4 D#4 F4 G4 A4 A#4")]
    [InlineData("F#mix", "C#4 D#4 E4 F#4 G#4 A#4 B4")]
    [InlineData("D minor", "C4 D4 E4 F4 G4 A4 A#4")]
    [InlineData("Ephr", "C4 D4 E4 F4 G4 A4 B4")]
    [InlineData("Hp", "C#4 D4 E4 F#4 G4 A4 B4")]
    [InlineData("G exp _b", "C4 D4 E4 F4 G4 A4 A#4")]
    [InlineData("D =c", "C4 D4 E4 F#4 G4 A4 B4")]
    [InlineData("none", "C4 D4 E4 F4 G4 A4 B4")]
    [InlineData("C clef=bass", "C4 D4 E4 F4 G4 A4 B4")]
    public void Import_AppliesKeysAndModes(string key, string expected)
    {
        var result = AbcNotation.Import($"X:1\nL:1/4\nK:{key}\nCDEFGAB|");
        Assert.Equal(expected, Pitches(result.Melody));
        Assert.Null(result.UnknownKey);
    }

    [Fact]
    public void Import_SaysWhenAKeyIsNotRecognised()
    {
        var result = AbcNotation.Import("X:1\nK:Xyz\nCDE|");
        Assert.Equal("C4 D4 E4", Pitches(result.Melody));
        Assert.EndsWith("Key 'Xyz' not recognised: read without a key signature.", result.Report);
    }

    [Fact]
    public void Tunes_ListsEveryTuneOfACollection()
    {
        const string collection = """
            % two tunes
            X:1
            T:First
            K:C
            CDE|

            X:2
            T:Second
            K:G
            GAB|
            """;
        var tunes = AbcNotation.Tunes(collection);
        Assert.Equal(["1  ·  First", "2  ·  Second"], tunes.Select(tune => tune.ToString()));
        Assert.Equal("G4 A4 B4", Pitches(AbcNotation.Import(tunes[1].Text).Melody));
        Assert.Equal("Solo", Assert.Single(AbcNotation.Tunes("T:Solo\nK:C\nCDE")).Title);
        Assert.Empty(AbcNotation.Tunes("  \n "));
    }

    [Fact]
    public void Import_KeepsTheFirstVoice()
    {
        var result = AbcNotation.Import("X:1\nL:1/4\nV:1\nV:2\nK:C\n[V:1] c d|\n[V:2] C, D,|\n[V:1] e f|");
        Assert.Equal("C5 D5 E5 F5", Pitches(result.Melody));
        Assert.EndsWith("Only the first voice was imported.", result.Report);
    }

    [Fact]
    public void Import_MovesALowTuneAsAWhole()
    {
        var result = AbcNotation.Import("X:1\nL:1/4\nK:C\nC,, D,, E,,|");
        Assert.Equal("C4 D4 E4", Pitches(result.Melody));
        Assert.Equal((2, 0), (result.Shift, result.Folded));
        Assert.Contains("Tune moved +2 octave(s) to fit the buzzer.", result.Report);
    }

    [Theory]
    [InlineData("X:1\nT:Empty\nK:C\n")]
    [InlineData("hello world")]
    [InlineData("")]
    public void Import_ExplainsWhenThereAreNoNotes(string text) =>
        Assert.Contains("No ABC notes found", Assert.Throws<FormatException>(() => AbcNotation.Import(text)).Message);

    [Fact]
    public void Export_WritesBarsTiesAndAccidentals_AndImportGivesBackTheSameMelody()
    {
        var melody = new Melody
        {
            Bpm = 96,
            Notes =
            [
                new Note("C", 5, 1), new Note("C#", 5, 0.5), new Note("C", 5, 0.5), new Note("R", 0, 1), new Note("E", 6, 1),
                new Note("G", 4, 3), new Note("A#", 5, 2),
                new Note("C", 7, 1.0 / 3), new Note("B", 6, 1.0 / 3), new Note("A", 6, 1.0 / 3), new Note("R", 0, 0.75),
            ],
        };
        string abc = AbcNotation.Export(melody, "END  M2");
        // C# falls back to C, so it is D-flat; A# is B-flat, nearest the other notes, written again after the bar line, and
        // the B an octave up in the same bar takes a natural.
        Assert.Equal(
            "X:1\nT:END M2\nM:4/4\nL:1/8\nQ:1/4=96\nK:C\nc2 _dc z2 e'2 | G6 _b2- | _b2 c''2/3=b'2/3a'2/3 z3/ |]\n", abc);
        var back = AbcNotation.Import(abc);
        Assert.True(melody.SameMusic(back.Melody), abc);
        Assert.Equal("END M2", back.Title);
    }

    [Fact]
    public void Export_WritesTheKeyOfTheSheetMusic_AndOnlyTheSignsItsBarsNeed()
    {
        // G minor: B-flat and E-flat come from the key signature; B natural and the leading tone F sharp are written.
        var melody = new Melody
        {
            Bpm = 96,
            Notes =
            [
                new Note("G", 5, 1), new Note("A#", 5, 1), new Note("D#", 5, 0.5), new Note("D", 5, 0.5), new Note("A#", 5, 1),
                new Note("A#", 5, 1), new Note("B", 5, 1), new Note("F#", 5, 1), new Note("G", 5, 1),
            ],
        };
        string abc = AbcNotation.Export(melody, "G minor");
        Assert.EndsWith("\nK:Bb\ng2 b2 ed b2 | b2 =b2 ^f2 g2 |]\n", abc);
        Assert.True(melody.SameMusic(AbcNotation.Import(abc).Melody), abc);
    }

    [Fact]
    public void EveryPreset_ComesBackFromItsAbcExport_InTheKeyOfItsSheetMusic()
    {
        string[] majorKeys = ["Gb", "Db", "Ab", "Eb", "Bb", "F", "C", "G", "D", "A", "E", "B", "F#"];
        foreach (var preset in MelodyPresets.All)
        {
            var melody = MelodyPresets.ToMelody(preset);
            string abc = AbcNotation.Export(melody, preset.Name);
            Assert.Contains($"\nK:{majorKeys[ScoreLayout.Key(melody) + 6]}\n", abc);
            var back = AbcNotation.Import(abc).Melody;
            Assert.True(Sounding(melody) == Sounding(back), preset.Name + "\n" + abc);
            Assert.Equal((melody.Bpm, melody.TimeSignature), (back.Bpm, back.TimeSignature));
            Assert.Equal(melody.Pickup, back.Pickup, 9);
        }
    }

    /// <summary>The notes as they sound, adjacent rests joined as ABC import reads them back.</summary>
    private static string Sounding(Melody melody)
    {
        var sounds = new List<(string Name, double Beats)>();
        foreach (var note in melody.Notes)
        {
            if (note.IsRest && sounds.Count > 0 && sounds[^1].Name == "z") sounds[^1] = ("z", sounds[^1].Beats + note.Beats);
            else sounds.Add((note.IsRest ? "z" : note.Name + note.Octave, note.Beats));
        }
        return string.Join(" ", sounds.Select(sound => sound.Name + ":" + sound.Beats.ToString("0.######", CultureInfo.InvariantCulture)));
    }

    [Theory]
    [InlineData("X:1\nT:A\nK:G\nGAB|", true)]
    [InlineData("T:Song\r\nK:Am\r\nABc", true)]
    [InlineData("GABc dedB|", false)]
    [InlineData("M300 S440 P200\nM300 S440 P200", false)]
    [InlineData("Demo:d=4,o=5,b=150:8c", false)]
    public void ClipboardText_IsRecognisedAsAbcOnlyWithAKeyLine(string text, bool expected) =>
        Assert.Equal(expected, AbcNotation.LooksLikeAbc(text));
}
