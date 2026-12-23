using System.Globalization;
using System.Reflection;
using PrinterMelody.App;
using PrinterMelody.Core;

namespace PrinterMelody.Tests;

/// <summary>The buzzer's loudest octave follows a microphone calibration in the editor, the check and the install review.</summary>
public class SweetSpotTests
{
    private static BuzzerProfile Measured(double centreHz) => BuzzerProfile.Resonance(centreHz, 1.1) with { Measured = true };

    private static string Score(Melody melody) => string.Join(" ", melody.Notes.Select(n =>
        $"{n.Name}{n.Octave}:" + n.Beats.ToString("0.###", CultureInfo.InvariantCulture)));

    [Fact]
    public void TheEstimate_KeepsC5ToC6_AndACalibrationMovesTheLoudestOctave()
    {
        Assert.Equal((72, 84), BuzzerProfile.Estimated.LoudestOctave());
        Assert.Equal((63, 75), Measured(440).LoudestOctave());
        Assert.Equal((84, 96), Measured(1568).LoudestOctave());
        Assert.Equal((60, 72), Measured(150).LoudestOctave());
        Assert.Equal(("D#4", "C7"), (PitchRange.Name(63), PitchRange.Name(96)));
    }

    [Fact]
    public void MelodyCheck_UsesTheMeasuredOctave_AndFlagsNotesTheBuzzerBarelyPlays()
    {
        var melody = new Melody { Bpm = 120, Notes = [new Note("C", 5, 1), new Note("D", 5, 1), new Note("E", 5, 1)] };
        Assert.DoesNotContain(MelodyCheck.Analyze(melody), finding => finding.Text.Contains("outside"));
        Assert.Contains(MelodyCheck.Analyze(melody, Measured(1568)),
            finding => finding.Text == "3 of 3 notes are outside C6–C7, the buzzer's loudest range. Try Centre in sweet spot.");

        // A notch at D5: one note falls 20 dB below the rest. The estimate is a guess, so only a measurement says so.
        var notched = new BuzzerProfile([200, 500, 587, 700, 2000], [0, 0, -20, 0, 0], Measured: true);
        Assert.Contains(MelodyCheck.Analyze(melody, notched),
            finding => finding.Text == "1 note(s) play more than 10 dB below the loudest note of your buzzer, as measured.");
        Assert.DoesNotContain(MelodyCheck.Analyze(melody, notched with { Measured = false }), finding => finding.Text.Contains("10 dB"));

        string review = PrinterJob.Install([melody, new Melody(), new Melody()], null, Measured(1568)).Review!;
        Assert.Contains("outside C6–C7", review);
    }

    [Fact]
    public void CentreInSweetSpot_MovesToTheMeasuredOctave()
    {
        using var roll = new PianoRollControl();
        roll.LoadFromMelody(MelodyStudioTools.ParseRtttl("t:d=4,o=5,b=120:c,d,e"));
        roll.SetSweetSpot(84, 96);
        Assert.True(roll.ApplyPhraseEdit(PhraseEdit.SweetSpot));
        Assert.Equal("C6:1 D6:1 E6:1", Score(roll.ExportToMelody(120)));
        string? hint = null;
        roll.Hint += text => hint = text;
        Assert.False(roll.ApplyPhraseEdit(PhraseEdit.SweetSpot));
        Assert.Equal("Already as close as possible to the buzzer's loudest range (C6–C7).", hint);
    }

    [Fact]
    public void Studio_MovesTheKeyboardStripe_WithTheCalibration_AndBackWithoutIt() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var roll = (PianoRollControl)typeof(MainForm).GetField("_pianoRoll", flags)!.GetValue(form)!;
        var use = typeof(MainForm).GetMethod("UseBuzzerProfile", flags)!;
        Assert.Equal((72, 84), (roll.SweetSpotLow, roll.SweetSpotHigh));
        use.Invoke(form, [Measured(440)]);
        Assert.Equal((63, 75), (roll.SweetSpotLow, roll.SweetSpotHigh));
        use.Invoke(form, [null]);
        Assert.Equal((72, 84), (roll.SweetSpotLow, roll.SweetSpotHigh));
    });
}
