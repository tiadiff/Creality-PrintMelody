using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Windows.Forms;
using NAudio.Wave;
using PrinterMelody.App;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.Tests;

/// <summary>WAV reading, selection and transcription, using only generated, in-memory recordings.</summary>
public class WavImportTests
{
    private static byte[] Encode(WaveFormat format, byte[] pcm)
    {
        using var stream = new MemoryStream();
        using (var writer = new WaveFileWriter(stream, format)) writer.Write(pcm, 0, pcm.Length);
        return stream.ToArray();
    }

    private static byte[] Tone(WaveFormat format, double seconds, Func<double, int, double> signal)
    {
        using var raw = new MemoryStream();
        using var writer = new BinaryWriter(raw);
        int frames = (int)Math.Round(format.SampleRate * seconds);
        for (int frame = 0; frame < frames; frame++)
        {
            for (int channel = 0; channel < format.Channels; channel++)
            {
                double sample = signal(frame / (double)format.SampleRate, channel);
                if (format.Encoding == WaveFormatEncoding.IeeeFloat)
                {
                    writer.Write((float)sample);
                    continue;
                }
                switch (format.BitsPerSample)
                {
                    case 8:
                        writer.Write((byte)Math.Round(128 + 127 * sample));
                        break;
                    case 16:
                        writer.Write((short)Math.Round(short.MaxValue * sample));
                        break;
                    case 24:
                        int value = (int)Math.Round(8388607 * sample);
                        writer.Write((byte)value);
                        writer.Write((byte)(value >> 8));
                        writer.Write((byte)(value >> 16));
                        break;
                    case 32:
                        writer.Write((int)Math.Round(int.MaxValue * sample));
                        break;
                }
            }
        }
        return Encode(format, raw.ToArray());
    }

    private static double Sine(double seconds, double hz) => 0.55 * Math.Sin(2 * Math.PI * hz * seconds);

    private static WavAudio Read(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        return WavAudio.Read(stream);
    }

    private static WavExcerpt Analyze(WavAudio audio, WavChannel channel = WavChannel.Auto) =>
        audio.Analyze(WavSelection.At(audio.Duration, 0, WavSelection.Maximum), channel);

    private static string Score(QuantizedMelody result) => string.Join(" ", result.Melody!.Notes.Select(note =>
        (note.IsRest ? "R" : note.Name + note.Octave) + ":" + note.Beats.ToString("0.###", CultureInfo.InvariantCulture)));

    [Theory]
    [InlineData(8000, 8)]
    [InlineData(16000, 16)]
    [InlineData(22050, 24)]
    [InlineData(44100, 16)]
    [InlineData(48000, 24)]
    [InlineData(96000, 32)]
    [InlineData(192000, 16)]
    public void IntegerPcm_PreservesPitchAndLengthAtDifferentRates(int rate, int bits)
    {
        var audio = Read(Tone(new WaveFormat(rate, bits, 1), 1, (t, _) => Sine(t, 440)));
        Assert.Equal(100, audio.Duration);
        Assert.Equal(rate, audio.OriginalRate);
        Assert.Equal(1, audio.Channels);
        var clip = Analyze(audio);
        Assert.Equal(WavAudio.Rate, clip.Samples.Length);
        Assert.Equal("A4:2", Score(clip.Place(120, 0.25)));
    }

    [Fact]
    public void ExtensiblePcm_WorksLikeOrdinaryPcm()
    {
        var format = new WaveFormatExtensible(48000, 24, 2);
        var audio = Read(Tone(format, 1, (t, _) => Sine(t, 523.25)));
        Assert.Equal("C5:2", Score(Analyze(audio).Place(120, 0.25)));
    }

    [Fact]
    public void FloatStereo_CanChooseEitherChannel_OrTheStrongerOne()
    {
        var format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        var audio = Read(Tone(format, 1, (t, ch) => ch == 0 ? Sine(t, 440) * 0.2 : Sine(t, 659.26)));
        Assert.Equal(2, audio.Channels);
        Assert.Equal(WavChannel.Right, Analyze(audio).Channel);
        Assert.Equal("A4:2", Score(Analyze(audio, WavChannel.Left).Place(120, 0.25)));
        Assert.Equal("E5:2", Score(Analyze(audio, WavChannel.Right).Place(120, 0.25)));
        Assert.True(audio.Envelope(200, WavChannel.Right).Max() > 4 * audio.Envelope(200, WavChannel.Left).Max());
    }

    [Fact]
    public void OppositeChannels_DoNotCancelEachOther()
    {
        var audio = Read(Tone(new WaveFormat(44100, 16, 2), 1, (t, ch) => Sine(t, 880) * (ch == 0 ? 1 : -1)));
        var clip = Analyze(audio);
        Assert.Equal("A5:2", Score(clip.Place(120, 0.25)));
        Assert.Contains(clip.Pcm(0.65), sample => sample != 0);
        Assert.All(clip.Pcm(0), sample => Assert.Equal(0, sample));
    }

    [Fact]
    public void DetectionRemovesDcAndBoostsQuietSamples_ButAuditionIsUnchanged()
    {
        var audio = Read(Tone(WaveFormat.CreateIeeeFloatWaveFormat(WavAudio.Rate, 1), 1, (t, _) => 0.1 + 0.0003 * Sine(t, 220)));
        var clip = Analyze(audio);
        var result = clip.Place(120, 0.25);
        Assert.Equal("A4:2", Score(result));
        Assert.Equal(1, result.Shift);
        Assert.InRange(clip.Samples.Max(), 0.1f, 0.101f);
    }

    [Fact]
    public void ASelectionCanStartPastTheFirstFifteenSeconds()
    {
        var audio = Read(Tone(new WaveFormat(16000, 16, 1), 19, (t, _) => t < 17 ? 0 : Sine(t, t < 18 ? 523.25 : 659.26)));
        var initial = Analyze(audio).Place(120, 0.25);
        Assert.Null(initial.Melody);
        Assert.Contains("No steady notes", initial.Report);
        var clip = audio.Analyze(new WavSelection(1700, 200), WavChannel.Auto);
        Assert.Equal("C5:2 E5:2", Score(clip.Place(120, 0.25)));
        Assert.Equal("C5:1 E5:1", Score(clip.Place(60, 0.5)));
        var peaks = audio.Envelope(19, WavChannel.Auto);
        Assert.True(peaks[18] > 0.4);
        Assert.Equal(0, peaks[1]);
    }

    [Fact]
    public void ReverseDragsAndNumericEdits_StayInsideTheRecordingAndTheLengthLimits()
    {
        Assert.Equal(new WavSelection(100, 300), WavSelection.Drag(700, 400, 100));
        Assert.Equal(new WavSelection(200, 1500), WavSelection.Drag(3000, 200, 2980));
        Assert.Equal(new WavSelection(1200, 1500), WavSelection.Drag(3000, 2700, -30));
        Assert.Equal(new WavSelection(950, 50), WavSelection.At(1000, 999, 300));
        Assert.Equal(new WavSelection(0, 50), WavSelection.At(50, 100, -1));
        Assert.Equal(new WavSelection(900, 100), WavSelection.At(1000, 900, 1500));
    }

    [Fact]
    public void OnePhraseCanBePlacedAgain_IncludingTriplets()
    {
        var audio = Read(Tone(new WaveFormat(44100, 16, 1), 2, (t, _) =>
            Sine(t, t < 2.0 / 3 ? 523.25 : t < 4.0 / 3 ? 659.26 : 783.99)));
        var clip = Analyze(audio);
        var result = clip.Place(60, 1.0 / 3);
        Assert.Equal("C5:0.667 E5:0.667 G5:0.667", Score(result));
        Assert.Equal(1, clip.Place(60, 2).LeftOut);
        Assert.Equal(3, clip.Place(60, 0.125).Notes);
    }

    [Theory]
    [InlineData(PreviewToneMode.Soft)]
    [InlineData(PreviewToneMode.Piezo)]
    [InlineData(PreviewToneMode.Buzzer)]
    public void AnExportedPhrase_RetainsNotesAndRests(PreviewToneMode mode)
    {
        var original = new Melody
        {
            Bpm = 120,
            Notes = [new Note("C", 5, 1), new Note("E", 5, 1), new Note("R", 0, 0.5), new Note("G", 5, 1.5)],
        };
        var audio = Read(Encode(new WaveFormat(44100, 16, 1), Previewer.Render(original, mode, 0.7)));
        Assert.Equal("C5:1 E5:1 R:0.5 G5:1.5", Score(Analyze(audio).Place(120, 0.5)));
    }

    [Theory]
    [InlineData(PreviewToneMode.Soft)]
    [InlineData(PreviewToneMode.Piezo)]
    [InlineData(PreviewToneMode.Buzzer)]
    public void RepeatedAttacksInAnExport_AreNotOneLongNote(PreviewToneMode mode)
    {
        var original = new Melody { Bpm = 120, Notes = [new Note("E", 5, 1), new Note("E", 5, 1)] };
        var audio = Read(Encode(new WaveFormat(44100, 16, 1), Previewer.Render(original, mode, 0.7)));
        Assert.Equal("E5:1 E5:1", Score(Analyze(audio).Place(120, 0.5)));
    }

    [Fact]
    public void UnsupportedFormatsAndDamagedData_AreRejected()
    {
        Assert.Throws<InvalidDataException>(() => Read([1, 2, 3]));
        Assert.Throws<InvalidDataException>(() => Read(Encode(new WaveFormat(44100, 16, 3), new byte[44100 * 6])));
        Assert.Throws<InvalidDataException>(() => Read(Encode(new WaveFormat(4000, 16, 1), new byte[8000])));
        Assert.Throws<InvalidDataException>(() => Read(Tone(WaveFormat.CreateIeeeFloatWaveFormat(WavAudio.Rate, 1), 1, (_, _) => double.NaN)));
    }

    [Fact]
    public void VeryShortAndVeryLongFiles_AreRefusedBeforeAnalysis()
    {
        var format = new WaveFormat(8000, 8, 1);
        Assert.Contains("half a second", Assert.Throws<InvalidDataException>(() => Read(Encode(format, new byte[3900]))).Message);
        Assert.Contains("3 minutes", Assert.Throws<InvalidDataException>(() => Read(Encode(format, new byte[8000 * 181]))).Message);
        var shortest = Read(Encode(format, new byte[4000]));
        Assert.Equal(50, shortest.Duration);
        Assert.Equal(1400, shortest.Envelope(1400, WavChannel.Auto).Length);
    }

    [Fact]
    public void Cancellation_IsHonouredByDecodeAndTracking()
    {
        var cancellation = new CancellationToken(canceled: true);
        var raw = Tone(new WaveFormat(44100, 16, 1), 1, (t, _) => Sine(t, 440));
        using var input = new MemoryStream(raw);
        Assert.Throws<OperationCanceledException>(() => WavAudio.Read(input, cancellation));
        var recording = Read(raw);
        Assert.Throws<OperationCanceledException>(() => recording.Analyze(new WavSelection(0, 100), WavChannel.Auto, cancellation));
        Assert.Throws<OperationCanceledException>(() => HumTranscriber.Track(new float[44100], 44100, cancellation));
    }

    // The dialog is created but never put on screen. Pump its UI queue while the worker decodes/analyzes.
    internal static void WaitFor(Task pending)
    {
        var timer = Stopwatch.StartNew();
        while (!pending.IsCompleted)
        {
            // Coverage instrumentation and parallel test classes slow the pitch tracker down a lot.
            if (timer.Elapsed.TotalSeconds > 45) throw new TimeoutException("WAV analysis did not finish.");
            Application.DoEvents();
            Thread.Sleep(2);
        }
        pending.GetAwaiter().GetResult();
    }

    private static T Field<T>(MainForm form, string name) =>
        (T)typeof(MainForm).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;

    private static DarkButton Button(Form dialog, string title) =>
        dialog.Controls.OfType<DarkButton>().Single(button => button.Text == T(title));

    private static void Click(Form dialog, string title)
    {
        var button = Button(dialog, title);
        Assert.True(button.Enabled);
        typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, [EventArgs.Empty]);
    }

    internal static MainForm.WavImportDialog Example(MainForm form)
    {
        var bytes = Tone(new WaveFormat(44100, 16, 2), 2, (time, channel) =>
            channel == 0 ? 0 : Sine(time, time < 1 ? 523.25 : 659.26));
        var dialog = new MainForm.WavImportDialog(form, "Scala.wav", _ => Read(bytes));
        dialog.BeginReading();
        WaitFor(dialog.Pending);
        return dialog;
    }

    [Fact]
    public void Window_SwitchesTempoAndGridWithoutReloading_AndPreviewsStayOffline() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        Field<NumericUpDown>(form, "_bpm").Value = 120;
        using var dialog = Example(form);
        Assert.Equal("C5:2 E5:2", Score(dialog.Result!));
        Assert.True(Button(dialog, "Import").Enabled);
        var numbers = dialog.Controls.OfType<NumericUpDown>().ToList();
        var oldTask = dialog.Pending;
        numbers.Single(input => input.Maximum == 300).Value = 60;
        var grid = dialog.Controls.OfType<ComboBox>().Single(combo => combo.Items.Contains("1/16"));
        grid.SelectedItem = "1/4";
        Assert.Same(oldTask, dialog.Pending);
        Assert.Equal("C5:1 E5:1", Score(dialog.Result!));
        Assert.Equal(120, Field<NumericUpDown>(form, "_bpm").Value);
        Click(dialog, "Play audio");
        Click(dialog, "Play notes");
        Assert.False(Button(dialog, "■ Stop").Enabled);
        using var image = new Bitmap(dialog.Width, dialog.Height);
        dialog.DrawToBitmap(image, new Rectangle(Point.Empty, dialog.Size));
        Click(dialog, "Import");
        Assert.Equal(DialogResult.OK, dialog.DialogResult);
    });

    [Fact]
    public void Window_OnlyTheLatestSelectionCanBeImported_EvenAfterFastChanges() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        Field<NumericUpDown>(form, "_bpm").Value = 120;
        var roll = Field<PianoRollControl>(form, "_pianoRoll");
        roll.LoadFromMelody(new Melody { Bpm = 120, Notes = [new Note("F", 5, 2)] });
        using var dialog = Example(form);
        var fields = dialog.Controls.OfType<NumericUpDown>();
        var start = fields.Single(input => input.Minimum == 0);
        var length = fields.Single(input => input.Minimum == 0.5m);
        var channel = dialog.Controls.OfType<ComboBox>().Single(cb => cb.Items.Contains(T("Right channel")));
        channel.SelectedIndex = 1;
        Assert.False(Button(dialog, "Import").Enabled);
        Assert.Null(dialog.Result);
        WaitFor(dialog.Pending);
        Assert.Null(dialog.Result!.Melody);
        Assert.True(Button(dialog, "Play audio").Enabled);
        Assert.False(Button(dialog, "Play notes").Enabled);
        channel.SelectedIndex = 2;
        var first = dialog.Pending;
        length.Value = 1;
        var second = dialog.Pending;
        start.Value = 1;
        Assert.False(Button(dialog, "Import").Enabled);
        WaitFor(Task.WhenAll(first, second, dialog.Pending));
        Assert.Equal("E5:2", Score(dialog.Result!));
        Assert.True(Button(dialog, "Import").Enabled);
        Click(dialog, "Cancel");
        Assert.Equal(DialogResult.Cancel, dialog.DialogResult);
        Assert.Equal(new Note("F", 5, 2), roll.ExportToMelody(120).Notes.Single());
        Assert.False(roll.CanUndo);
    });

    [Fact]
    public void Window_DismissalCancelsPendingAnalysis_AndNoDataReachesTheSlot() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        var dialog = Example(form);
        dialog.Controls.OfType<NumericUpDown>().Single(input => input.Minimum == 0).Value = 0.5m;
        var pending = dialog.Pending;
        dialog.Dispose();
        WaitFor(pending);
        Assert.Null(dialog.Result);
    });

    [Fact]
    public void Window_InvalidFileShowsTheProblem_AndTheImportCommandStaysDisabled() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        form.MidiDevices = () => [];
        Assert.Contains(form.BuildComposeMenu().Items.OfType<ToolStripMenuItem>(), entry => entry.Text == T("Extract melody from WAV…"));
        using var dialog = new MainForm.WavImportDialog(form, "Test.wav", _ => Read([0, 1, 2]));
        dialog.BeginReading();
        WaitFor(dialog.Pending);
        Assert.False(Button(dialog, "Import").Enabled);
        Assert.False(Button(dialog, "Play audio").Enabled);
        Assert.Contains(dialog.Controls.OfType<Label>(), label => label.Text.Contains("Import error:"));
    });

    [Fact]
    public void ConfirmedImport_SavesOnlyTheScore_AndUndoRestoresTheWholePreviousSlot() => Sta.Run(() =>
    {
        string folder = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"));
        try
        {
            using var form = new MainForm(offline: true) { UserMelodiesDir = folder };
            var roll = Field<PianoRollControl>(form, "_pianoRoll");
            roll.LoadFromMelody(new Melody { Bpm = 120, Notes = [new Note("A", 4, 1), new Note("R", 0, 1)] });
            using var dialog = Example(form);
            dialog.Controls.OfType<NumericUpDown>().Single(input => input.Maximum == 300).Value = 90;
            Assert.False(Directory.Exists(folder));
            Click(dialog, "Import");
            Assert.Equal(DialogResult.OK, dialog.DialogResult);
            var accepted = dialog.Result!;
            form.CommitFileImport("Scala.wav", accepted.Melody!, accepted.Report);
            var saved = Assert.Single(Directory.GetFiles(folder));
            Assert.Equal("Scala.json", Path.GetFileName(saved));
            Assert.True(accepted.Melody!.SameMusic(Melody.FromJson(File.ReadAllText(saved))));
            Assert.True(accepted.Melody.SameMusic(roll.ExportToMelody(roll.Bpm)));
            Assert.Single(roll.UndoHistory);
            roll.Undo();
            Assert.Equal(120, roll.Bpm);
            Assert.Equal([new Note("A", 4, 1), new Note("R", 0, 1)], roll.ExportToMelody(roll.Bpm).Notes);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    });

    [Fact]
    public void AFailedLibraryWrite_LeavesTheCurrentMelodyUntouched() => Sta.Run(() =>
    {
        // An existing regular file cannot serve as the library directory.
        var path = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"));
        File.WriteAllText(path, "untouched");
        try
        {
            using var form = new MainForm(offline: true) { UserMelodiesDir = path };
            var roll = Field<PianoRollControl>(form, "_pianoRoll");
            roll.LoadFromMelody(new Melody { Bpm = 120, Notes = [new Note("A", 4, 1)] });
            var replacement = new Melody { Bpm = 180, Notes = [new Note("F", 5, 1)] };
            Assert.ThrowsAny<IOException>(() => form.CommitFileImport("Scala.wav", replacement, ""));
            Assert.False(roll.CanUndo);
            Assert.Equal(new Note("A", 4, 1), roll.ExportToMelody(roll.Bpm).Notes.Single());
            Assert.Equal("untouched", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    });

    [Fact]
    public void FileIsClosedBeforePreview_AndIsNeverModified() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        string path = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N") + ".WAV");
        var bytes = Tone(new WaveFormat(22050, 16, 1), 0.5, (t, _) => Sine(t, 440));
        try
        {
            File.WriteAllBytes(path, bytes);
            using var dialog = form.BuildWavImportDialog(path);
            dialog.BeginReading();
            WaitFor(dialog.Pending);
            Assert.True(Button(dialog, "Import").Enabled);
            Assert.False(dialog.Controls.OfType<NumericUpDown>().Single(input => input.Minimum == 0).Enabled);
            using var exclusive = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            var reread = new byte[bytes.Length];
            exclusive.ReadExactly(reread);
            Assert.Equal(bytes, reread);
        }
        finally
        {
            File.Delete(path);
        }
    });
}
