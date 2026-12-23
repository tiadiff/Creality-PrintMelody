using System.Reflection;
using System.Windows.Forms;
using PrinterMelody.App;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.Tests;

/// <summary>Tempo suggestions for transcribed attacks: synthetic onsets, and one WAV built in memory.</summary>
public class TempoFinderTests
{
    private static readonly double[] Tune = [0.5, 0.5, 1, 1.5, 2, 0.5, 0.5, 0.5, 1, 0.5, 0.5, 1.5, 0.5, 1];
    private static readonly double[] Sixteenths = [0.25, 0.25, 1, 1.5, 0.25, 1, 0.75, 0.5, 1, 0.25, 0.25, 0.25, 0.5, 1];
    private static readonly double[] Triplets = [1.0 / 3, 1.0 / 3, 1.0 / 3, 1, 1, 1.0 / 3, 2.0 / 3, 1, 1.0 / 3, 1.0 / 3, 1.0 / 3, 2];
    private static readonly double[] Quarters = [1, 1, 1, 1, 1, 1, 1, 1, 1, 1];

    /// <summary>Attacks of a rhythm in beats at a tempo, kept inside the longest WAV selection.</summary>
    private static TimedPitch[] Attacks(double[] beats, int bpm, Func<int, double>? jitter = null)
    {
        var attacks = new List<TimedPitch>();
        double beat = 0;
        for (int i = 0; i <= beats.Length; i++)
        {
            double start = beat * 60 / bpm + (jitter?.Invoke(i) ?? 0);
            if (start > 14.5) break;
            attacks.Add(new TimedPitch(72, start, start + 0.1));
            if (i < beats.Length) beat += beats[i];
        }
        return [.. attacks];
    }

    private static bool OnTheGrid(TimedPitch[] attacks, TempoGuess guess)
    {
        double step = 60.0 / guess.Bpm * guess.GridBeats;
        return attacks.All(attack =>
        {
            double position = (attack.Start - attacks[0].Start) / step;
            return Math.Abs(position - Math.Round(position)) * step <= Math.Min(0.05, 0.18 * step) + 0.012;
        });
    }

    [Theory]
    [InlineData(90)]
    [InlineData(97)]
    [InlineData(112)]
    [InlineData(120)]
    [InlineData(137)]
    [InlineData(150)]
    public void QuartersAndEighths_AreFoundAtTheirTempo_WithAnEighthGrid(int bpm) =>
        Assert.Equal(new TempoGuess(bpm, 0.5), TempoFinder.Estimate(Attacks(Tune, bpm)));

    [Theory]
    [InlineData(90)]
    [InlineData(120)]
    [InlineData(150)]
    public void SixteenthNotes_GetASixteenthGrid(int bpm) =>
        Assert.Equal(new TempoGuess(bpm, 0.25), TempoFinder.Estimate(Attacks(Sixteenths, bpm)));

    [Theory]
    [InlineData(65)]
    [InlineData(90)]
    [InlineData(137)]
    public void QuarterNotes_GetAQuarterGrid(int bpm) =>
        Assert.Equal(new TempoGuess(bpm, 1), TempoFinder.Estimate(Attacks(Quarters, bpm)));

    [Fact]
    public void RhythmsReadableInSeveralWays_StillLandOnTheSuggestedGrid()
    {
        foreach (var rhythm in new[] { Tune, Sixteenths, Triplets, Quarters, Enumerable.Repeat(0.5, 12).ToArray() })
        {
            foreach (int bpm in new[] { 65, 72, 80, 97, 112, 137, 165, 180 })
            {
                var attacks = Attacks(rhythm, bpm);
                var guess = TempoFinder.Estimate(attacks);
                Assert.True(guess is { Bpm: >= 50 and <= 200 }, $"{bpm} BPM: {guess}");
                Assert.True(OnTheGrid(attacks, guess!.Value), $"{bpm} BPM read as {guess}");
            }
        }
        // A triplet line is counted in eighths at 3/2 of its tempo: the same attacks, a simpler grid.
        Assert.Equal(new TempoGuess(108, 0.5), TempoFinder.Estimate(Attacks(Triplets, 72)));
    }

    [Fact]
    public void PlayingTenMillisecondsEarlyOrLate_KeepsTheTempo()
    {
        var random = new Random(4);
        for (int trial = 0; trial < 40; trial++)
        {
            var attacks = Attacks(Tune, 120, _ => (random.NextDouble() * 2 - 1) * 0.017);
            Assert.Equal(new TempoGuess(120, 0.5), TempoFinder.Estimate(attacks));
        }
    }

    [Fact]
    public void FewShortOrIrregularAttacks_GetNoSuggestion()
    {
        Assert.Null(TempoFinder.Estimate(Attacks(Tune, 120)[..5]));
        Assert.Null(TempoFinder.Estimate(Attacks(Enumerable.Repeat(0.25, 8).ToArray(), 160)));
        double[] irregular = [0, 0.37, 0.61, 1.33, 1.52, 2.27, 2.96, 3.18, 3.93, 4.41, 5.29, 5.47];
        Assert.Null(TempoFinder.Estimate(irregular.Select(t => new TimedPitch(72, t, t + 0.1)).ToArray()));

        var random = new Random(11);
        int suggested = 0;
        for (int trial = 0; trial < 100; trial++)
        {
            double time = 0;
            var attacks = new TimedPitch[12];
            for (int i = 0; i < attacks.Length; i++)
            {
                time += 0.09 + random.NextDouble() * 0.83;
                attacks[i] = new TimedPitch(72, time, time + 0.05);
            }
            if (TempoFinder.Estimate(attacks) != null) suggested++;
        }
        Assert.True(suggested <= 6, $"{suggested} of 100 random rhythms got a tempo.");
    }

    // --- In the WAV window ---

    private static void WaitFor(Task pending)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!pending.IsCompleted)
        {
            // Coverage instrumentation and parallel test classes slow the pitch tracker down a lot.
            if (timer.Elapsed.TotalSeconds > 45) throw new TimeoutException("WAV analysis did not finish.");
            Application.DoEvents();
            Thread.Sleep(2);
        }
        pending.GetAwaiter().GetResult();
    }

    private static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;

    [Fact]
    public void TheWindow_OffersThePulse_AndAppliesItOnlyWhenAsked() => Sta.Run(() =>
    {
        var melody = new Melody
        {
            Bpm = 120,
            Notes =
            [
                new Note("C", 5, 0.5), new Note("E", 5, 0.5), new Note("G", 5, 1), new Note("C", 6, 1),
                new Note("B", 5, 0.5), new Note("G", 5, 0.5), new Note("A", 5, 1), new Note("F", 5, 0.5),
                new Note("D", 5, 0.5), new Note("E", 5, 1.5), new Note("R", 0, 0.5), new Note("D", 5, 0.5),
                new Note("F", 5, 0.5), new Note("A", 5, 1), new Note("C", 5, 2),
            ],
        };
        using var wav = new MemoryStream();
        WavScore.Write(wav, Previewer.Render(melody), null);
        byte[] bytes = wav.ToArray();
        using var form = new MainForm(offline: true);
        Field<NumericUpDown>(form, "_bpm").Value = 90;
        using var dialog = new MainForm.WavImportDialog(form, "Lucciole.wav", _ => WavAudio.Read(new MemoryStream(bytes)));
        dialog.BeginReading();
        WaitFor(dialog.Pending);

        var tempo = Field<NumericUpDown>(dialog, "_tempo");
        var grid = Field<ComboBox>(dialog, "_grid");
        var hint = Field<Label>(dialog, "_tempoHint");
        grid.SelectedItem = "1/16";
        Assert.Equal(90, tempo.Value);
        Assert.Equal(F("Pulse found in the selection: {0} BPM · grid {1}", 120, "1/8"), hint.Text);
        Assert.True(dialog.OffersTempo);
        Assert.False(melody.SameMusic(dialog.Result!.Melody!));

        dialog.ApplyTempo();
        Assert.Equal(120, tempo.Value);
        Assert.Equal("1/8", grid.SelectedItem);
        Assert.True(melody.SameMusic(dialog.Result!.Melody!));
        Assert.Equal(F("BPM and grid match the pulse found ({0} BPM · {1}).", 120, "1/8"), hint.Text);
        Assert.False(dialog.OffersTempo);
        Assert.Equal(90, Field<NumericUpDown>(form, "_bpm").Value);
    });
}
