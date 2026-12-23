using System.Buffers.Binary;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using System.Security.Cryptography;
using NAudio.Wave;
using PrinterMelody.App;
using PrinterMelody.Core;

namespace PrinterMelody.Tests;

/// <summary>Optional exact notes in ordinary PCM WAV files. All audio stays in memory or in an isolated test folder.</summary>
public class WavScoreTests
{
    private static Melody Phrase() => new()
    {
        Bpm = 137,
        Notes =
        [
            new Note("R", 0, 0.375),
            new Note("C", 4, 1.0 / 3), new Note("C", 4, 1.0 / 3), new Note("F#", 5, 1.0 / 3),
            new Note("R", 0, 0.125), new Note("C", 7, 1.137409), new Note("R", 0, 0.75),
        ],
    };

    private static byte[] Encode(Melody? score, byte[] pcm)
    {
        using var stream = new MemoryStream();
        WavScore.Write(stream, pcm, score);
        return stream.ToArray();
    }

    private static WavAudio Read(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        return WavAudio.Read(stream);
    }

    private static int ScoreStart(byte[] bytes)
    {
        using var reader = new WaveFileReader(new MemoryStream(bytes));
        var chunk = reader.ExtraChunks.Single(c => c.IdentifierAsString == "pmly");
        return checked((int)chunk.StreamPosition);
    }

    private static int AudioStart(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        using var reader = new WaveFileReader(stream);
        reader.Position = 0;
        return checked((int)stream.Position);
    }

    [Theory]
    [InlineData(PreviewToneMode.Soft)]
    [InlineData(PreviewToneMode.Piezo)]
    [InlineData(PreviewToneMode.Buzzer)]
    public void NormalPlayersReadExactlyTheOriginalPcm_StudioAlsoGetsTheNotes(PreviewToneMode mode)
    {
        var phrase = Phrase();
        byte[] pcm = Previewer.Render(phrase, mode, 0.65);
        byte[] bytes = Encode(phrase, pcm);
        Assert.Equal(bytes.Length - 8, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)));
        using var reader = new WaveFileReader(new MemoryStream(bytes));
        Assert.Equal(44100, reader.WaveFormat.SampleRate);
        Assert.Equal(16, reader.WaveFormat.BitsPerSample);
        Assert.Equal(1, reader.WaveFormat.Channels);
        Assert.Equal(pcm.Length, reader.Length);
        var read = new byte[pcm.Length];
        reader.ReadExactly(read);
        Assert.True(pcm.AsSpan().SequenceEqual(read));
        Assert.Equal(0, reader.Read(read, 0, read.Length));
        var audio = Read(bytes);
        Assert.False(audio.IgnoredScore);
        Assert.NotNull(audio.Score);
        Assert.True(phrase.SameMusic(audio.Score));
        Assert.True(audio.CanTranscribe);
        Assert.Contains(audio.WholeRecording().Samples, sample => sample > 0.01f);
    }

    [Fact]
    public void PaddingIsOutsideTheMetadataSize_AndEvenScoresNeedNone()
    {
        var phrase = Phrase();
        for (int extra = 0; extra <= 1; extra++)
        {
            var bytes = Encode(phrase, Previewer.Render(phrase));
            int start = ScoreStart(bytes);
            int size = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(start - 4));
            Assert.Equal(12 + phrase.Notes.Count * 9 + 32, size);
            Assert.Equal(start + size + size % 2, bytes.Length);
            if (size % 2 != 0) Assert.Equal(0, bytes[^1]);
            Assert.True(phrase.SameMusic(Read(bytes).Score!));
            phrase.Notes.Add(new Note("F", 5, 0.25));
        }
    }

    [Fact]
    public void AudioOnly_IsNeverMistakenForAnEditedScore()
    {
        var phrase = Phrase();
        var pcm = Previewer.Render(phrase);
        var bytes = Encode(null, pcm);
        var audio = Read(bytes);
        Assert.Null(audio.Score);
        Assert.False(audio.IgnoredScore);
        Assert.True(audio.CanTranscribe);
        Assert.Equal(AudioStart(bytes) + pcm.Length, bytes.Length);
    }

    [Fact]
    public void AShortBeepBelowThePitchTrackerMinimum_IsStillEditable()
    {
        var score = new Melody { Bpm = 240, Notes = [new Note("C#", 6, 0.125)] };
        var pcm = Previewer.Render(score);
        var decoded = Read(Encode(score, pcm));
        Assert.False(decoded.CanTranscribe);
        Assert.True(score.SameMusic(decoded.Score!));
        Assert.Throws<InvalidDataException>(() => Read(Encode(null, pcm)));
    }

    [Fact]
    public void LongExports_KeepTheirEntireScore_WithoutChangingTheTranscriptionLimit()
    {
        var score = new Melody { Bpm = 60, Notes = [new Note("R", 0, 181)] };
        byte[] pcm = new byte[181 * 44100 * 2];
        var audio = Read(Encode(score, pcm));
        Assert.True(score.SameMusic(audio.Score!));
        Assert.False(audio.CanTranscribe);
        Assert.Throws<InvalidDataException>(() => Read(Encode(null, pcm)));
    }

    [Fact]
    public void EvenMutedAudio_KeepsTheExactEvents_WithoutPitchEstimation()
    {
        var phrase = Phrase();
        var audio = Read(Encode(phrase, Previewer.Render(phrase, PreviewToneMode.Soft, 0)));
        Assert.True(phrase.SameMusic(audio.Score!));
        Assert.Empty(audio.Analyze(new WavSelection(0, audio.Duration), WavChannel.Auto).Pitches);
    }

    [Fact]
    public void ChangedPcm_IgnoresTheOldNotes_ButStillImportsTheNewSound()
    {
        var score = new Melody { Bpm = 120, Notes = [new Note("C", 5, 2)] };
        var bytes = Encode(score, Previewer.Render(score));
        var replacement = new Melody { Bpm = 120, Notes = [new Note("A", 5, 2)] };
        Previewer.Render(replacement).CopyTo(bytes, AudioStart(bytes));
        var audio = Read(bytes);
        Assert.Null(audio.Score);
        Assert.True(audio.IgnoredScore);
        var heard = audio.Analyze(new WavSelection(0, 100), WavChannel.Auto).Place(120, 0.5);
        Assert.True(replacement.SameMusic(heard.Melody!));
    }

    [Fact]
    public void ChangedScore_IsNotUsedEvenIfTheAudioIsIntact()
    {
        var phrase = Phrase();
        var bytes = Encode(phrase, Previewer.Render(phrase));
        bytes[ScoreStart(bytes) + 21] = 61;
        var audio = Read(bytes);
        Assert.Null(audio.Score);
        Assert.True(audio.IgnoredScore);
        Assert.Contains(audio.Envelope(100, WavChannel.Auto), level => level > 0.01f);
    }

    [Fact]
    public void DuplicateScoreChunks_AreAmbiguous_AndNeitherWins()
    {
        var phrase = Phrase();
        var original = Encode(phrase, Previewer.Render(phrase));
        var bytes = original.Concat(original.Skip(ScoreStart(original) - 8)).ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length - 8);
        var audio = Read(bytes);
        Assert.True(audio.IgnoredScore);
        Assert.Null(audio.Score);
    }

    [Theory]
    [InlineData("version")]
    [InlineData("bpm")]
    [InlineData("count")]
    [InlineData("pitch")]
    [InlineData("duration")]
    [InlineData("nan")]
    public void InvalidOrFutureData_IsIgnoredEvenWithAConsistentChecksum(string problem)
    {
        var phrase = Phrase();
        var pcm = Previewer.Render(phrase);
        var bytes = Encode(phrase, pcm);
        int start = ScoreStart(bytes);
        int len = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(start - 4)) - 32;
        var payload = bytes.AsSpan(start, len);
        switch (problem)
        {
            case "version": BinaryPrimitives.WriteInt32LittleEndian(payload, 3); break;
            case "bpm": BinaryPrimitives.WriteInt32LittleEndian(payload[4..], 0); break;
            case "count": BinaryPrimitives.WriteInt32LittleEndian(payload[8..], int.MaxValue); break;
            case "pitch": payload[12] = 127; break;
            case "duration": BinaryPrimitives.WriteDoubleLittleEndian(payload[13..], 3.0); break;
            case "nan": BinaryPrimitives.WriteDoubleLittleEndian(payload[13..], double.NaN); break;
        }
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(payload);
        hash.AppendData(pcm);
        hash.GetHashAndReset(bytes.AsSpan(start + len, 32));
        var audio = Read(bytes);
        Assert.Null(audio.Score);
        Assert.True(audio.IgnoredScore);
    }

    [Fact]
    public void AllPresets_RoundTripWithTheirOriginalTempoAndEveryBeat()
    {
        foreach (var preset in MelodyPresets.All)
        {
            var original = MelodyPresets.ToMelody(preset);
            var bytes = Encode(original, Previewer.Render(original));
            using var reader = new WaveFileReader(new MemoryStream(bytes));
            var score = WavScore.Read(reader, CancellationToken.None, out bool ignored);
            Assert.False(ignored, preset.Name);
            Assert.True(score != null && original.SameMusic(score), preset.Name);
            Assert.Equal(0, reader.Position);
        }
    }

    private static MainForm.WavImportDialog LoadWindow(MainForm form, byte[] bytes)
    {
        var dialog = new MainForm.WavImportDialog(form, "Scala.wav", _ => Read(bytes));
        dialog.BeginReading();
        WavImportTests.WaitFor(dialog.Pending);
        return dialog;
    }

    internal static MainForm.WavImportDialog Example(MainForm form)
    {
        var phrase = Phrase();
        return LoadWindow(form, Encode(phrase, Previewer.Render(phrase)));
    }

    [Fact]
    public void ExportOffersBothFormats_AndScoreModeDoesNotUseTheEditorsGrid() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        var options = form.BuildExportMenu().Items.OfType<ToolStripMenuItem>().Select(item => item.Text).ToList();
        Assert.Contains("WAV with editable notes…", options);
        Assert.Contains("WAV audio only…", options);
        using var dialog = Example(form);
        Assert.True(dialog.Controls.OfType<CheckBox>().Single().Checked);
        Assert.All(dialog.Controls.OfType<NumericUpDown>(), field => Assert.False(field.Enabled));
        Assert.True(Phrase().SameMusic(dialog.Result!.Melody!));
        Assert.Contains("137 BPM", dialog.ImportReport);
        Assert.True(dialog.Controls.OfType<DarkButton>().Single(button => button.Text == "Import").Enabled);
        using var bitmap = new Bitmap(dialog.Width, dialog.Height);
        dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, dialog.Size));
    });

    [Fact]
    public void SwitchingBackToTheScore_CancelsAnalysisAndKeepsThePreviousSelection() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        var score = new Melody { Bpm = 120, Notes = [new Note("C", 5, 2), new Note("A", 5, 2)] };
        using var dialog = LoadWindow(form, Encode(score, Previewer.Render(score)));
        var choice = dialog.Controls.OfType<CheckBox>().Single();
        choice.Checked = false;
        var fields = dialog.Controls.OfType<NumericUpDown>();
        var start = fields.Single(input => input.Minimum == 0);
        start.Value = 1;
        var previous = dialog.Pending;
        Assert.Null(dialog.Result);
        choice.Checked = true;
        WavImportTests.WaitFor(previous);
        Assert.True(score.SameMusic(dialog.Result!.Melody!));
        choice.Checked = false;
        WavImportTests.WaitFor(dialog.Pending);
        Assert.Equal(1, start.Value);
        Assert.Equal(new Note("A", 5, 2), dialog.Result!.Melody!.Notes.Single());
        choice.Checked = true;
        Assert.True(score.SameMusic(dialog.Result.Melody!));
    });

    [Fact]
    public void AnEditedFile_GivesAWarningAndOffersOnlyAudioAnalysis() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        var phrase = Phrase();
        var bytes = Encode(phrase, Previewer.Render(phrase));
        bytes[AudioStart(bytes) + 500] ^= 1;
        using var dialog = LoadWindow(form, bytes);
        Assert.False(dialog.Controls.OfType<CheckBox>().Single().Checked);
        Assert.Contains(dialog.Controls.OfType<Label>(), label => label.Text.Contains("no longer matches"));
        Assert.True(dialog.Controls.OfType<NumericUpDown>().Single(field => field.Maximum == 300).Enabled);
        Assert.NotNull(dialog.Result);
    });

    [Fact]
    public void VeryShortScore_IsOfferedWithoutInvalidRangeControls() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        var beep = new Melody { Bpm = 240, Notes = [new Note("A", 5, 0.125)] };
        using var dialog = LoadWindow(form, Encode(beep, Previewer.Render(beep)));
        var choice = dialog.Controls.OfType<CheckBox>().Single();
        Assert.True(choice.Checked);
        Assert.False(choice.Enabled);
        Assert.True(beep.SameMusic(dialog.Result!.Melody!));
    });

    [Fact]
    public void AcceptedScore_RetainsItsRestsAndTempoInTheLibraryAndRoll_AndUndoRestoresBoth() => Sta.Run(() =>
    {
        string folder = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"));
        try
        {
            using var form = new MainForm(offline: true) { UserMelodiesDir = folder };
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var roll = (PianoRollControl)typeof(MainForm).GetField("_pianoRoll", flags)!.GetValue(form)!;
            var previous = new Melody { Bpm = 74, Notes = [new Note("D", 6, 0.5)] };
            roll.LoadFromMelody(previous);
            var phrase = new Melody
            {
                Bpm = 142,
                Notes = [new Note("R", 0, 0.5), new Note("C#", 5, 0.33333333), new Note("C#", 5, 0.25), new Note("R", 0, 0.4375)],
            };
            using var dialog = LoadWindow(form, Encode(phrase, Previewer.Render(phrase)));
            Assert.False(Directory.Exists(folder));
            var button = dialog.Controls.OfType<DarkButton>().Single(item => item.Text == "Import");
            typeof(Control).GetMethod("OnClick", flags)!.Invoke(button, [EventArgs.Empty]);
            Assert.Equal(DialogResult.OK, dialog.DialogResult);
            form.CommitFileImport("Scala.wav", dialog.Result!.Melody!, dialog.ImportReport);
            Assert.True(phrase.SameMusic(roll.ExportToMelody(roll.Bpm)));
            string json = Assert.Single(Directory.GetFiles(folder));
            Assert.True(phrase.SameMusic(Melody.FromJson(File.ReadAllText(json))));
            Assert.Single(roll.UndoHistory);
            roll.Undo();
            Assert.True(previous.SameMusic(roll.ExportToMelody(roll.Bpm)));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    });

    [Fact]
    public void BothFileChoices_Work_AndAFailedWriteDoesNotReplaceAnExistingExport()
    {
        string directory = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "output.wav");
            var phrase = Phrase();
            Previewer.ExportWav(phrase, path, PreviewToneMode.Soft, 0.7);
            Assert.True(phrase.SameMusic(WavAudio.Open(path, default).Score!));
            Previewer.ExportWav(phrase, path, PreviewToneMode.Soft, 0.7, null, includeScore: false);
            Assert.Null(WavAudio.Open(path, default).Score);
            var original = File.ReadAllBytes(path);
            Assert.Throws<InvalidDataException>(() => WavScore.Save(path, [], new Melody { Bpm = 0 }));
            Assert.True(original.AsSpan().SequenceEqual(File.ReadAllBytes(path)));
            Assert.Single(Directory.GetFiles(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
