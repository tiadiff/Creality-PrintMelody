using System.Globalization;
using System.Reflection;
using System.Windows.Forms;
using PrinterMelody.App;
using PrinterMelody.Core;

namespace PrinterMelody.Tests;

/// <summary>Hummed, sung and whistled melodies become notes on the grid; recordings here are synthetic, no microphone.</summary>
public class HumTranscriberTests
{
    private const int Rate = 44100;

    /// <summary>Phase-continuous sweeps from one frequency to another, as a whistle; 0 Hz is silence.</summary>
    internal static float[] Whistle(params (double FromHz, double ToHz, double Seconds)[] parts)
    {
        var samples = new List<float>();
        double phase = 0;
        foreach (var (from, to, seconds) in parts)
        {
            int count = (int)(seconds * Rate);
            for (int i = 0; i < count; i++)
            {
                double hz = from + (to - from) * i / count;
                phase += 2 * Math.PI * hz / Rate;
                samples.Add(hz > 0 ? (float)(0.3 * Math.Sin(phase)) : 0f);
            }
        }
        return [.. samples];
    }

    internal static float[] Tones(params (double Hz, double Seconds)[] parts) =>
        Whistle(parts.Select(part => (part.Hz, part.Hz, part.Seconds)).ToArray());

    /// <summary>A voice-like tone: ten harmonics, a 5 Hz vibrato of ±17 cents and a little room noise; 0 Hz is a breath.</summary>
    private static float[] Voice(params (double Hz, double Seconds)[] parts)
    {
        var random = new Random(7);
        var samples = new List<float>();
        double phase = 0, time = 0;
        foreach (var (hz, seconds) in parts)
        {
            int count = (int)(seconds * Rate);
            for (int i = 0; i < count; i++, time += 1.0 / Rate)
            {
                phase += 2 * Math.PI * hz * (1 + 0.01 * Math.Sin(2 * Math.PI * 5 * time)) / Rate;
                double value = 0;
                if (hz > 0)
                    for (int k = 1; k <= 10; k++) value += Math.Sin(k * phase) / k;
                samples.Add((float)(0.12 * value + 0.002 * (random.NextDouble() * 2 - 1)));
            }
        }
        return [.. samples];
    }

    private static double Hz(int midi, double cents = 0) => 440 * Math.Pow(2, (midi - 69 + cents / 100) / 12);

    private static string Score(Melody melody) => string.Join(" ", melody.Notes.Select(note =>
        (note.IsRest ? "R" : $"{note.Name}{note.Octave}") + ":" + note.Beats.ToString("0.###", CultureInfo.InvariantCulture)));

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(value => value).ToArray();
        return sorted[sorted.Length / 2];
    }

    [Fact]
    public void Track_FindsTheFundamental_OfAWhistleAndAVoice_AndNothingInSilence()
    {
        Assert.InRange(Median(HumTranscriber.Track(Tones((1046.5, 0.5)), Rate).Where(hz => hz > 0)), 1040, 1053);
        Assert.InRange(Median(HumTranscriber.Track(Voice((110, 0.5)), Rate).Where(hz => hz > 0)), 108.5, 111.5);
        Assert.All(HumTranscriber.Track(new float[Rate / 2], Rate), hz => Assert.Equal(0, hz));
    }

    [Fact]
    public void Transcribe_PutsAWhistledTuneOnTheGrid()
    {
        var samples = Tones((523.25, 0.5), (659.26, 0.5), (783.99, 0.5), (0, 0.25), (1046.5, 0.75));
        var result = HumTranscriber.Transcribe(samples, Rate, 120, 0.5);
        Assert.Equal("C5:1 E5:1 G5:1 R:0.5 C6:1.5", Score(result.Melody!));
        Assert.Equal("4 notes at 120 BPM.", result.Report);
    }

    [Fact]
    public void Transcribe_MovesALowVoiceUpByOctaves_AndIgnoresItsVibrato()
    {
        var result = HumTranscriber.Transcribe(Voice((196, 0.6), (220, 0.6), (246.94, 0.6)), Rate, 100, 0.5);
        Assert.Equal("G4:1 A4:1 B4:1", Score(result.Melody!));
        Assert.Equal(1, result.Shift);
        Assert.EndsWith("Tune moved +1 octave(s) to fit the buzzer.", result.Report);
    }

    [Fact]
    public void Transcribe_BringsAHighWhistleDown()
    {
        var result = HumTranscriber.Transcribe(Tones((2093, 0.5), (2349.3, 0.5)), Rate, 120, 0.5);
        Assert.Equal("C6:1 D6:1", Score(result.Melody!));
        Assert.Equal(-1, result.Shift);
    }

    [Fact]
    public void Transcribe_SkipsTheGlideBetweenNotes_AndKeepsRepeatedNotesApart()
    {
        var samples = Whistle((523.25, 523.25, 0.5), (523.25, 659.26, 0.1), (659.26, 659.26, 0.4), (0, 0, 0.12), (659.26, 659.26, 0.38));
        Assert.Equal("C5:1 E5:1 E5:1", Score(HumTranscriber.Transcribe(samples, Rate, 120, 0.5).Melody!));
    }

    [Fact]
    public void Transcribe_KeepsTheIntervals_OfAVoiceThatIsOutOfTune()
    {
        // C5 D5 E5 F5 G5 sung 35 to 52 cents sharp: plain rounding would turn the E into an F.
        double[] cents = [48, 35, 52, 44, 38];
        int[] scale = [72, 74, 76, 77, 79];
        var samples = Tones(scale.Select((midi, i) => (Hz(midi, cents[i]), 0.5)).ToArray());
        Assert.Equal("C5:1 D5:1 E5:1 F5:1 G5:1", Score(HumTranscriber.Transcribe(samples, Rate, 120, 0.5).Melody!));
    }

    [Fact]
    public void Transcribe_FollowsASungPhrase_WithItsDottedRhythm()
    {
        // The start of Happy Birthday sung an octave low, 20 cents sharp, legato, at 100 BPM: G. G A G C B.
        var samples = Voice(
            (Hz(55, 20), 0.40), (0, 0.05), (Hz(55, 20), 0.15), (Hz(57, 20), 0.6), (Hz(55, 20), 0.6), (Hz(60, 20), 0.6), (Hz(59, 20), 1.2));
        var result = HumTranscriber.Transcribe(samples, Rate, 100, 0.25);
        Assert.Equal("G4:0.75 G4:0.25 A4:1 G4:1 C5:1 B4:2", Score(result.Melody!));
        Assert.Equal("6 notes at 100 BPM. Tune moved +1 octave(s) to fit the buzzer.", result.Report);
    }

    [Fact]
    public void Transcribe_ExplainsWhatWentWrong()
    {
        var random = new Random(3);
        float[] noise = Enumerable.Range(0, Rate).Select(_ => (float)(0.2 * (random.NextDouble() * 2 - 1))).ToArray();
        float[] square = Enumerable.Range(0, Rate).Select(i => i / 50 % 2 == 0 ? 1f : -1f).ToArray();
        foreach (var (samples, problem) in new[]
        {
            (Tones((440, 0.3)), "too short"),
            (noise, "No steady pitch"),
            (new float[Rate], "No steady pitch"),
            (square, "overloaded"),
        })
        {
            var result = HumTranscriber.Transcribe(samples, Rate, 120, 0.5);
            Assert.Null(result.Melody);
            Assert.Contains(problem, result.Report);
        }
    }

    private sealed class FakeRecorder(float[] samples) : IAudioRecorder
    {
        public bool Started { get; private set; }
        public bool Disposed { get; private set; }
        public int SampleRate => Rate;
        public void Start() => Started = true;
        public float[] Stop() => samples;
        public void Dispose() => Disposed = true;
    }

    private static void Click(Control button) =>
        typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, [EventArgs.Empty]);

    [Fact]
    public void Studio_RecordsOnlyWhileRecordIsOn_AndPutsTheNotesInTheSlot() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        var recorder = new FakeRecorder(Tones((523.25, 0.6), (659.26, 0.6), (783.99, 0.6)));
        int created = 0;
        using var dialog = form.BuildHumDialog(() =>
        {
            created++;
            return recorder;
        });
        var buttons = dialog.Controls.OfType<DarkButton>().ToArray();
        var record = buttons.Single(button => button.Text == "● Record");
        var use = buttons.Single(button => button.Text == "Use");
        Assert.Equal(0, created);
        Assert.False(use.Enabled);

        Click(record);
        Assert.True(recorder.Started);
        Assert.Equal("■ Stop", record.Text);
        Click(record);
        Assert.True(recorder.Disposed);
        Assert.Equal("● Record again", record.Text);
        Assert.True(use.Enabled);
        Assert.Contains(dialog.Controls.OfType<Label>(), label => label.Text.StartsWith("3 notes at", StringComparison.Ordinal));

        Click(use);
        var roll = (PianoRollControl)typeof(MainForm).GetField("_pianoRoll", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
        Assert.Equal(["C5", "E5", "G5"], roll.ExportToMelody(120).Notes.Where(note => !note.IsRest).Select(note => note.Name + note.Octave));
        Assert.Equal(1, created);
    });
}
