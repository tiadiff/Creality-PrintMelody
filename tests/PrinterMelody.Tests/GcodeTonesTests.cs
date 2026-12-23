using PrinterMelody.Core;

namespace PrinterMelody.Tests;

/// <summary>M300 tunes of Marlin and Klipper printers: export for another printer, import from the web.</summary>
public class GcodeTonesTests
{
    private static Melody Sample() => new()
    {
        Bpm = 150,
        Notes =
        [
            new Note("C", 5, 0.5), new Note("C", 5, 0.5), new Note("R", 0, 1),
            new Note("E", 5, 1.5), new Note("G", 5, 0.25),
        ],
    };

    private static string[] Commands(string gcode) =>
        gcode.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => !line.StartsWith(';')).ToArray();

    [Fact]
    public void Export_ForMarlin_KeepsTheScriptsGap_AndPausesWithSilentTones()
    {
        string gcode = GcodeTones.Export(Sample(), GcodeFirmware.Marlin, "START");
        Assert.StartsWith("; PrintMelody - START - 150 BPM - 1.5 s\n; Marlin:", gcode);
        Assert.Equal(
        [
            "M300 S523 P170", "M300 S0 P30", "M300 S523 P170", "M300 S0 P30", "M300 S0 P400",
            "M300 S659 P570", "M300 S0 P30", "M300 S784 P70", "M300 S0 P30",
        ], Commands(gcode));
        Assert.All(gcode, c => Assert.InRange(c, '\n', '~'));
    }

    [Fact]
    public void Export_ForKlipper_PausesWithDwells()
    {
        string gcode = GcodeTones.Export(Sample(), GcodeFirmware.Klipper, "FINE · è");
        Assert.StartsWith("; PrintMelody - FINE - 150 BPM", gcode);
        Assert.Contains("; Klipper: needs an M300 macro", gcode);
        Assert.Equal(["M300 S523 P170", "G4 P30", "M300 S523 P170", "G4 P30", "G4 P400", "M300 S659 P570", "G4 P30", "M300 S784 P70", "G4 P30"],
            Commands(gcode));
    }

    [Fact]
    public void Export_RoundsToWholeMilliseconds_WithoutDrifting()
    {
        var melody = new Melody { Bpm = 97, Notes = Enumerable.Range(0, 100).Select(i => new Note(i % 2 == 0 ? "A" : "B", 4, 1.0 / 3)).ToList() };
        long total = Commands(GcodeTones.Export(melody, GcodeFirmware.Marlin, "x"))
            .Sum(line => long.Parse(line[(line.LastIndexOf('P') + 1)..], System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal((long)Math.Round(melody.TotalSeconds * 1000), total);
    }

    [Fact]
    public void Export_SplitsTonesLongerThanMarlinsFiveSecondLimit_AndImportJoinsThem()
    {
        var melody = new Melody { Bpm = 60, Notes = [new Note("C", 5, 8), new Note("R", 0, 12), new Note("E", 5, 1)] };
        string marlin = GcodeTones.Export(melody, GcodeFirmware.Marlin, "long");
        Assert.Equal(
        [
            "M300 S523 P5000", "M300 S523 P2970", "M300 S0 P30",
            "M300 S0 P5000", "M300 S0 P5000", "M300 S0 P2000",
            "M300 S659 P970", "M300 S0 P30",
        ], Commands(marlin));
        Assert.Contains("G4 P12000", Commands(GcodeTones.Export(melody, GcodeFirmware.Klipper, "long")));
        Assert.Equal(melody.Notes, GcodeTones.Import(marlin).Melody.Notes);
    }

    [Fact]
    public void Import_UsesMarlinsValues_ForLeftOutParameters()
    {
        // Marlin's source plays 260 Hz for 1000 ms when S or P is missing.
        var result = GcodeTones.Import("M300\nM300 S440");
        Assert.Equal([new Note("C", 4, 0.5), new Note("A", 4, 0.5)], result.Melody.Notes);
        Assert.Equal(30, result.Melody.Bpm);
    }

    [Fact]
    public void Import_ReadsATuneCopiedFromTheWeb()
    {
        const string tune = """
            ; Super Mario - intro
            M300 S660 P100
            M300 S0 P50     ; short pause
            M300 S660 P100
            G4 P150
            m300 s660 p100
            N12 M300 S510 P100*45
            M300S660P100
            G4 S0.3
            M300 S770 P100 (high)
            """;
        var result = GcodeTones.Import(tune);
        Assert.Equal("Super Mario - intro", result.Name);
        Assert.Equal((6, 3, 2, 0, 0), (result.Tones, result.Pauses, result.Approximated, result.Transposed, result.LeftOut));
        Assert.Equal(300, result.Melody.Bpm);
        Assert.Equal(
        [
            new Note("E", 5, 0.5), new Note("R", 0, 0.25), new Note("E", 5, 0.5), new Note("R", 0, 0.75),
            new Note("E", 5, 0.5), new Note("C", 5, 0.5), new Note("E", 5, 0.5), new Note("R", 0, 1.5), new Note("G", 5, 0.5),
        ], result.Melody.Notes);
        Assert.Equal("6 tones and 3 pauses at 300 BPM. 2 pitch(es) rounded to the nearest note.", result.Report);
    }

    [Fact]
    public void Import_MovesPitchesOutsideTheBuzzerRangeByOctaves()
    {
        var result = GcodeTones.Import("M300 S110 P200\nM300 S5000 P200");
        Assert.Equal([new Note("A", 4, 0.5), new Note("D#", 6, 0.5)], result.Melody.Notes);
        Assert.Equal((-2, 1), (result.Shift, result.Transposed));
        Assert.Contains("Tune moved -2 octave(s) to fit the buzzer. 1 note(s) moved by octaves into C4–C7.", result.Report);

        // A low tune moves as a whole, so its intervals stay as written.
        var low = GcodeTones.Import("M300 S196 P200\nM300 S262 P200\nM300 S392 P200");
        Assert.Equal([new Note("G", 4, 0.5), new Note("C", 5, 0.5), new Note("G", 5, 0.5)], low.Melody.Notes);
        Assert.Equal((1, 0), (low.Shift, low.Transposed));
    }

    [Fact]
    public void Import_FindsTheTuneInAWholePrintFile()
    {
        const string print = """
            ; generated by a slicer
            M300 S1000 P100
            M300 S1500 P100
            G28
            G1 X10 Y10 F3000
            G4 P2000
            G1 Z5
            M400
            ; end tune
            M300 S523 P200
            M117 Done
            M300 S659 P200
            M300 S784 P200
            G4 P100
            M300 S1047 P400
            M300 S784 P200
            G1 X0 Y200
            """;
        var result = GcodeTones.Import(print);
        Assert.Equal(5, result.Tones);
        Assert.Equal("end tune", result.Name);
        Assert.Equal(new Note("C", 5, 0.5), result.Melody.Notes[0]);
        Assert.Equal(new Note("C", 6, 1), result.Melody.Notes[^2]);
        Assert.Equal(2, result.LeftOut);
        Assert.EndsWith("2 tone(s) separated from the tune by other commands were left out.", result.Report);
    }

    [Fact]
    public void Import_DropsSilenceBeforeTheFirstTone_AndSurvivesNonsense()
    {
        var result = GcodeTones.Import("G4 P500\nM300 S0 P500\nM300 S440 P200\nM99999999999 S1\nM300 S440 P200");
        Assert.Equal([new Note("A", 4, 0.5)], result.Melody.Notes);
        Assert.Equal(1, result.LeftOut);
        Assert.Equal(new Note("A", 4, 0.5), GcodeTones.Import("M300 S99999999999 P200\nM300 S440 P200").Melody.Notes[^1]);
    }

    [Fact]
    public void Import_OfAnExport_GivesBackTheSameMelody()
    {
        var melody = new Melody
        {
            Bpm = 130,
            Notes =
            [
                new Note("C", 5, 0.5), new Note("C", 5, 0.5), new Note("R", 0, 0.75), new Note("D#", 5, 1.0 / 3),
                new Note("F#", 6, 2), new Note("A", 4, 0.25), new Note("R", 0, 1), new Note("C", 7, 1.5),
            ],
        };
        foreach (var firmware in new[] { GcodeFirmware.Marlin, GcodeFirmware.Klipper })
        {
            var result = GcodeTones.Import(GcodeTones.Export(melody, firmware, "ALERT"));
            Assert.True(melody.SameMusic(result.Melody), firmware.ToString());
            Assert.Equal("ALERT", result.Name);
            Assert.Equal((0, 0), (result.Approximated, result.Transposed));
        }
    }

    [Fact]
    public void Import_ExplainsWhenThereIsNoTune()
    {
        var error = Assert.Throws<FormatException>(() => GcodeTones.Import("G28\nG1 X10 Y10\nM104 S200"));
        Assert.Contains("No M300 tones found", error.Message);
    }

    [Theory]
    [InlineData("M300 S440 P200\nM300 S0 P100", true)]
    [InlineData("  n5 m300 S440 P200\r\nG4 P10\r\nM300 S880", true)]
    [InlineData("M300 S440 P200", false)]
    [InlineData("Demo:d=4,o=5,b=150:8c,8e,8g", false)]
    [InlineData("M3000 S1\nM3001 S2", false)]
    public void ClipboardText_IsRecognisedAsATuneOnlyWithSeveralTones(string text, bool expected) =>
        Assert.Equal(expected, GcodeTones.LooksLikeTones(text));
}
