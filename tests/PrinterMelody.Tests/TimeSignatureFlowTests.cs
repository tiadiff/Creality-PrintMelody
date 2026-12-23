using System.Buffers.Binary;
using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows.Forms;
using NAudio.Wave;
using PrinterMelody.App;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.Tests;

/// <summary>
/// The slot's time signature beyond the editor: live recording counts in its bars, hummed and transcribed notes are
/// written in it, variations keep it, and a WAV score or a sound installed on the printer brings it back.
/// </summary>
public class TimeSignatureFlowTests
{
    private const int Bpm = 120;
    private static readonly TimeSignature ThreeFour = new(3, 4);
    private static readonly TimeSignature SixEight = new(6, 8);

    private const string Script = "#!/bin/sh\nmode1_sequence()\n{\n    echo one\n}\n" +
        "mode2_sequence()\n{\n    echo two\n}\nmode3_sequence()\n{\n    echo three\n}\n";

    private static Melody Tune(TimeSignature signature, double pickup, params (string Name, int Octave, double Beats)[] notes)
    {
        var melody = new Melody { Bpm = 96, Pickup = pickup, Notes = notes.Select(note => new Note(note.Name, note.Octave, note.Beats)).ToList() };
        melody.TimeSignature = signature;
        return melody;
    }

    /// <summary>A waltz that starts on the third beat: G | C C D | E. | D C B A.</summary>
    private static Melody Waltz() => Tune(ThreeFour, 1,
        ("G", 4, 1), ("C", 5, 1), ("C", 5, 1), ("D", 5, 1), ("E", 5, 3), ("D", 5, 0.5), ("C", 5, 0.5), ("B", 4, 1), ("A", 4, 1));

    /// <summary>A 6/8 tune with an eighth before the first bar.</summary>
    private static Melody Jig() => Tune(SixEight, 0.5, ("G", 4, 0.5), ("C", 5, 1.5), ("E", 5, 1.5), ("G", 5, 3));

    private static string[] Written(Melody melody) => melody.Notes.Select(note =>
        (note.IsRest ? "R" : note.Name + note.Octave) + ":" + note.Beats.ToString("0.###", CultureInfo.InvariantCulture)).ToArray();

    private static T Field<T>(MainForm form, string name) =>
        (T)typeof(MainForm).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;

    private static void Click(Form dialog, string text)
    {
        var button = dialog.Controls.OfType<DarkButton>().Single(b => b.Text == T(text));
        // The window is never shown here, and a hidden button ignores PerformClick.
        typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, [EventArgs.Empty]);
    }

    private static void Draw(Form dialog)
    {
        using var bitmap = new Bitmap(dialog.Width, dialog.Height);
        dialog.CreateControl();
        dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, dialog.Size));
    }

    /// <summary>The clicks without a sound card: it records what the session asked for.</summary>
    private sealed class ClickCounter : ILiveSound
    {
        public double Seconds { get; set; }
        public int? Bpm { get; private set; }
        public double BarBeats { get; private set; }
        public int CountIn { get; private set; }

        public void StartClicks(int bpm, double barBeats = 4, int countIn = 4)
        {
            (Bpm, BarBeats, CountIn) = (bpm, barBeats, countIn);
            Seconds = 0;
        }

        public void StopClicks() => Bpm = null;

        public void NoteOn(int pitch) { }

        public void NoteOff(int pitch) { }

        public void Dispose() { }
    }

    private sealed class Recording(float[] samples) : IAudioRecorder
    {
        public int SampleRate => 44100;
        public void Start() { }
        public float[] Stop() => samples;
        public void Dispose() { }
    }

    // --- Live recording ---

    /// <summary>The time a beat after the count-in is heard: beats count from the downbeat after it.</summary>
    private static double At(LiveTake take, double beat) => (beat + take.CountInBeats) * 60.0 / Bpm;

    [Theory]
    [InlineData(2, 4, 4, true)]
    [InlineData(3, 4, 3, true)]
    [InlineData(4, 4, 4, true)]
    [InlineData(5, 4, 5, true)]
    [InlineData(6, 8, 3, true)]
    [InlineData(9, 8, 9, true)]
    [InlineData(12, 8, 6, true)]
    [InlineData(3, 8, 3, true)]
    [InlineData(2, 2, 4, true)]
    [InlineData(13, 16, 4, false)]
    public void TheCountIn_IsTheFewestWholeBarsOfAtLeastThreeClicks(int beats, int beatType, int clicks, bool wholeBars)
    {
        var signature = new TimeSignature(beats, beatType);
        Assert.Equal(clicks, LiveTake.CountIn(signature));
        var take = new LiveTake(Bpm, signature);
        Assert.Equal(clicks, take.CountInBeats);
        Assert.Equal(clicks * 0.5 + LiveTake.MaxSeconds, take.EndSeconds, 9);
        // In whole bars the first click is a downbeat, as the take's own first beat is.
        Assert.Equal(wholeBars, LiveTake.StartsBar(signature, -clicks));
        Assert.True(take.IsBarStart(0));
    }

    [Fact]
    public void ATake_IsWrittenInTheSlotsTimeSignature_WithTheNotesOfTheCountInAsAPickup()
    {
        var take = new LiveTake(Bpm, ThreeFour);
        // G on the last click of the count-in, then C C D on the beats of bar 1 and E for a whole bar.
        take.Press(67, At(take, -1));
        take.Press(72, At(take, 0));
        take.Press(72, At(take, 1));
        take.Press(74, At(take, 2));
        take.Press(76, At(take, 3));
        take.End(At(take, 6));
        var placed = take.Place(0.25).Melody!;
        Assert.Equal(["G4:1", "C5:1", "C5:1", "D5:1", "E5:3"], Written(placed));
        Assert.Equal(ThreeFour, placed.TimeSignature);
        Assert.Equal("3/4", placed.Meter);
        Assert.Equal(1, placed.Pickup);
        Assert.Equal((1, 1), take.BarAndBeat(0));
        Assert.Equal((1, 3), take.BarAndBeat(2.5));
        Assert.Equal((2, 1), take.BarAndBeat(3));
        Assert.Equal((3, 2), take.BarAndBeat(7.99));

        // Half a beat late in 6/8: the first bar is short, so the bar lines stay on the clicks.
        var late = new LiveTake(Bpm, SixEight);
        late.Press(72, At(late, 0.5));
        late.Press(74, At(late, 3));
        late.End(At(late, 4.5));
        var offbeat = late.Place(0.25).Melody!;
        Assert.Equal(["C5:2.5", "D5:1.5"], Written(offbeat));
        Assert.Equal((SixEight, 2.5), (offbeat.TimeSignature, offbeat.Pickup));

        // A take that begins on a later downbeat has no pickup.
        var waiting = new LiveTake(Bpm, ThreeFour);
        waiting.Press(72, At(waiting, 3));
        waiting.End(At(waiting, 4));
        Assert.Equal(0, waiting.Place(0.25).Melody!.Pickup);
    }

    private static int Crossings(float[] samples, int from, int length)
    {
        int crossings = 0;
        for (int i = from + 1; i < from + length; i++)
            if (samples[i - 1] < 0 != samples[i] < 0 && (samples[i - 1] != 0 || samples[i] != 0)) crossings++;
        return crossings;
    }

    [Fact]
    public void TheClicks_AccentTheFirstBeatOfEachBarOfTheTimeSignature()
    {
        var source = new LiveSource(new ToneSynth(PreviewToneMode.Piezo, null), 1.0);
        source.StartClicks(Bpm, ThreeFour.BarBeats, LiveTake.CountIn(ThreeFour));
        Assert.Equal([true, false, false, true, false, false, true], Enumerable.Range(0, 7).Select(beat => source.IsDownbeat(beat)).ToArray());
        var clicks = new float[LiveSource.Rate * 2];
        source.Read(clicks, 0, clicks.Length);
        int beat = LiveSource.Rate / 2;
        // The accented click is higher: about 1550 Hz against 980 Hz.
        Assert.True(Crossings(clicks, 0, 1000) > Crossings(clicks, beat, 1000) + 15);
        Assert.True(Crossings(clicks, 3 * beat, 1000) > Crossings(clicks, 2 * beat, 1000) + 15);

        // 9/8 counts in two bars of 4.5 beats: only every other bar line falls on a click.
        source.StartClicks(Bpm, new TimeSignature(9, 8).BarBeats, 9);
        Assert.Equal([0, 9, 18], Enumerable.Range(0, 20).Where(b => source.IsDownbeat(b)).ToArray());
    }

    [Fact]
    public void TheSession_ClicksInTheBarsOfTheSlot()
    {
        var sound = new ClickCounter();
        using var session = new LiveSession(sound, Bpm, SixEight);
        Assert.Equal((SixEight, 3), (session.Signature, session.CountInBeats));
        session.Record();
        Assert.Equal((Bpm, 3.0, 3), (sound.Bpm!.Value, sound.BarBeats, sound.CountIn));
        Assert.Equal(SixEight, session.Take!.Signature);
        session.Stop();
        Assert.Null(sound.Bpm);
    }

    [Fact]
    public void TheLiveWindow_CountsInABarOfTheSlot_AndTheTakeKeepsItsBars() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        Field<NumericUpDown>(form, "_bpm").Value = Bpm;
        var roll = Field<PianoRollControl>(form, "_pianoRoll");
        roll.LoadFromMelody(new Melody { Bpm = Bpm, Notes = [new Note("G", 5, 1)] });
        roll.SetTime(ThreeFour, 0);
        var sound = new ClickCounter();
        using var dialog = form.BuildLiveDialog(sound);
        var labels = dialog.Controls.OfType<Label>().ToList();
        string intro = F("Use Z–M and Q–I on the PC or turn on a MIDI keyboard in Create. After a count-in of {2} clicks in {3}, play one note at a time at {0} BPM for up to {1:0} s.",
            Bpm, LiveTake.MaxSeconds, 3, ThreeFour);
        Assert.Contains(labels, label => label.Text == intro);
        Assert.Contains("3/4", intro);

        Click(dialog, "● Record");
        Assert.Equal((3.0, 3), (sound.BarBeats, sound.CountIn));
        Assert.Contains(labels, label => label.Text == F("Count-in  {0} / {1}", 1, 3));
        var session = Field<LiveSession>(form, "_live");
        var take = session.Take!;
        sound.Seconds = At(take, -1);
        session.Press(67);
        sound.Seconds = At(take, 0);
        session.Press(72);
        sound.Seconds = At(take, 2.5);
        Draw(dialog);
        sound.Seconds = At(take, 3);
        session.Release(72);
        Click(dialog, "■ Stop");
        Draw(dialog);

        Click(dialog, "Use");
        Assert.Equal(DialogResult.OK, dialog.DialogResult);
        Assert.Equal(["G4:1", "C5:3"], Written(roll.ExportToMelody(Bpm)));
        Assert.Equal((ThreeFour, 1.0), (roll.TimeSignature, roll.Pickup));
        roll.Undo();
        Assert.Equal((ThreeFour, 0.0), (roll.TimeSignature, roll.Pickup));
        Assert.Equal(["G5:1"], Written(roll.ExportToMelody(Bpm)));
    });

    // --- Hummed and transcribed notes, variations ---

    [Fact]
    public void AHummedMelody_IsWrittenInTheSlotsTimeSignature() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        var roll = Field<PianoRollControl>(form, "_pianoRoll");
        roll.SetTime(SixEight, 1.5);
        var tones = HumTranscriberTests.Tones((523.25, 0.6), (659.26, 0.6), (783.99, 0.6));
        using var dialog = form.BuildHumDialog(() => new Recording(tones));
        Click(dialog, "● Record");
        Click(dialog, "■ Stop");
        Click(dialog, "Use");
        Assert.Equal(["C5", "E5", "G5"], roll.ExportToMelody(120).Notes.Where(note => !note.IsRest).Select(note => note.Name + note.Octave));
        // The first note found starts a bar: the slot's pickup does not fit notes that were not counted in.
        Assert.Equal((SixEight, 0.0), (roll.TimeSignature, roll.Pickup));
    });

    [Fact]
    public void AVariation_KeepsTheBarsOfItsSource()
    {
        var waltz = Waltz();
        var variation = MelodyStudioTools.Vary(waltz, seed: 3);
        Assert.False(waltz.SameMusic(variation));
        Assert.Equal((ThreeFour, 1.0), (variation.TimeSignature, variation.Pickup));
        Assert.Equal(waltz.Notes.Select(note => note.Beats), variation.Notes.Select(note => note.Beats));
    }

    // --- WAV scores ---

    private static byte[] Encode(Melody? score, byte[] pcm)
    {
        using var stream = new MemoryStream();
        WavScore.Write(stream, pcm, score);
        return stream.ToArray();
    }

    private static WavAudio ReadAudio(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        return WavAudio.Read(stream);
    }

    private static int ScoreStart(byte[] bytes)
    {
        using var reader = new WaveFileReader(new MemoryStream(bytes));
        return checked((int)reader.ExtraChunks.Single(chunk => chunk.IdentifierAsString == "pmly").StreamPosition);
    }

    private static (int Version, int Size) ScoreHeader(byte[] bytes)
    {
        int start = ScoreStart(bytes);
        return (BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(start)), BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(start - 4)));
    }

    [Fact]
    public void AWavScore_CarriesItsTimeSignatureAndPickup_AndFourFourStaysVersion1()
    {
        var waltz = Waltz();
        byte[] bytes = Encode(waltz, Previewer.Render(waltz));
        Assert.Equal((2, 28 + 9 * waltz.Notes.Count + 32), ScoreHeader(bytes));
        var score = ReadAudio(bytes).Score!;
        Assert.True(waltz.SameMusic(score));
        Assert.Equal((ThreeFour, 1.0), (score.TimeSignature, score.Pickup));

        var plain = new Melody { Bpm = 96, Notes = waltz.Notes.ToList() };
        Assert.Equal((1, 12 + 9 * plain.Notes.Count + 32), ScoreHeader(Encode(plain, Previewer.Render(plain))));
        // A pickup alone also needs version 2.
        var upbeat = plain.Copy();
        upbeat.Pickup = 1;
        byte[] withPickup = Encode(upbeat, Previewer.Render(upbeat));
        Assert.Equal(2, ScoreHeader(withPickup).Version);
        Assert.True(upbeat.SameMusic(ReadAudio(withPickup).Score!));
    }

    [Theory]
    [InlineData("beats")]
    [InlineData("beat type")]
    [InlineData("pickup")]
    [InlineData("nan")]
    [InlineData("version 1")]
    public void ADamagedTimeSignature_IsIgnored_EvenWithAConsistentChecksum(string problem)
    {
        var waltz = Waltz();
        byte[] pcm = Previewer.Render(waltz);
        byte[] bytes = Encode(waltz, pcm);
        int start = ScoreStart(bytes);
        int length = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(start - 4)) - 32;
        var payload = bytes.AsSpan(start, length);
        switch (problem)
        {
            case "beats": BinaryPrimitives.WriteInt32LittleEndian(payload[12..], 0); break;
            case "beat type": BinaryPrimitives.WriteInt32LittleEndian(payload[16..], 3); break;
            case "pickup": BinaryPrimitives.WriteDoubleLittleEndian(payload[20..], 3.0); break; // A whole bar of 3/4.
            case "nan": BinaryPrimitives.WriteDoubleLittleEndian(payload[20..], double.NaN); break;
            case "version 1": BinaryPrimitives.WriteInt32LittleEndian(payload, 1); break; // Its header is longer.
        }
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(payload);
        hash.AppendData(pcm);
        hash.GetHashAndReset(bytes.AsSpan(start + length, 32));
        var audio = ReadAudio(bytes);
        Assert.Null(audio.Score);
        Assert.True(audio.IgnoredScore);
    }

    private static MainForm.WavImportDialog LoadWindow(MainForm form, byte[] bytes)
    {
        var dialog = new MainForm.WavImportDialog(form, "Tune.wav", _ => ReadAudio(bytes));
        dialog.BeginReading();
        WavImportTests.WaitFor(dialog.Pending);
        return dialog;
    }

    [Fact]
    public void AWavPassage_IsWrittenInTheSlotsTimeSignature_ButASavedScoreKeepsItsOwn() => Sta.Run(() =>
    {
        string folder = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"));
        try
        {
            using var form = new MainForm(offline: true) { UserMelodiesDir = folder };
            var roll = Field<PianoRollControl>(form, "_pianoRoll");
            roll.SetTime(ThreeFour, 2);
            var heard = new Melody { Bpm = 120, Notes = [new Note("C", 5, 2), new Note("A", 5, 2)] };
            using (var dialog = LoadWindow(form, Encode(null, Previewer.Render(heard))))
            {
                var passage = dialog.Result!.Melody!;
                Assert.Equal((ThreeFour, 0.0), (passage.TimeSignature, passage.Pickup));
                Draw(dialog);
            }

            var jig = Jig();
            using (var dialog = LoadWindow(form, Encode(jig, Previewer.Render(jig))))
            {
                Assert.True(jig.SameMusic(dialog.Result!.Melody!));
                Draw(dialog);
                form.CommitFileImport("Tune.wav", dialog.Result.Melody!, dialog.ImportReport);
            }
            Assert.Equal((SixEight, 0.5), (roll.TimeSignature, roll.Pickup));
            string json = Assert.Single(Directory.GetFiles(folder));
            Assert.True(jig.SameMusic(Melody.FromJson(File.ReadAllText(json))));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    });

    // --- Sounds installed on the printer ---

    [Fact]
    public void AnInstalledSound_KeepsItsTimeSignature_AndFourFourIsWrittenAsBefore()
    {
        var waltz = Waltz();
        string[] lines = ScriptGenerator.BuildBody(waltz).Split('\n').Select(line => line.Trim()).ToArray();
        // The score stays the first comment, the line that readers of the score alone look for.
        Assert.Equal(ScriptGenerator.MetadataPrefix + ScriptGenerator.EncodeScore(waltz), lines[0]);
        Assert.Equal("# printmelody time 3/4 1", lines[1]);
        var sound = ScriptGenerator.ReadInstalled(ScriptGenerator.Patch(Script, waltz, [2], new QuietHours(22, 7), 1))[1];
        Assert.Equal(InstalledKind.Exact, sound.Kind);
        Assert.True(waltz.SameMusic(sound.Melody!));
        Assert.Equal(new QuietHours(22, 7), sound.Quiet);

        var plain = new Melody { Bpm = 96, Notes = waltz.Notes.ToList() };
        Assert.Null(ScriptGenerator.TimeLine(plain));
        Assert.DoesNotContain("printmelody time", ScriptGenerator.BuildBody(plain));
        Assert.True(plain.SameMusic(ScriptGenerator.ReadInstalled(ScriptGenerator.Patch(Script, plain, [1]))[0].Melody!));

        // A score spread over continuation lines keeps its time line after the last of them.
        var long68 = new Melody { Bpm = 180, TimeSignature = SixEight, Pickup = 1 };
        for (int i = 0; i < 1500; i++)
            long68.Notes.Add(new Note(Melody.NoteNames[i * 5 % 12], 5, (i % 3 + 1) * 0.5));
        Assert.True(ScriptGenerator.ScoreLines(long68).Count > 1);
        var longSound = ScriptGenerator.ReadInstalled(ScriptGenerator.Patch(Script, long68, [3]))[2];
        Assert.Equal(InstalledKind.Exact, longSound.Kind);
        Assert.True(long68.SameMusic(longSound.Melody!));
    }

    [Theory]
    [InlineData("# printmelody time 7/3 0")]
    [InlineData("# printmelody time 3/4 3")]
    [InlineData("# printmelody time 3/4 -1")]
    [InlineData("# printmelody time 3/4 NaN")]
    [InlineData("# printmelody time three/four 0")]
    public void AnUnreadableTimeLine_LeavesTheExactScoreInFourFour(string line)
    {
        var waltz = Waltz();
        string script = ScriptGenerator.Patch(Script, waltz, [1]).Replace("# printmelody time 3/4 1", line);
        var sound = ScriptGenerator.ReadInstalled(script)[0];
        Assert.Equal(InstalledKind.Exact, sound.Kind);
        Assert.Equal((TimeSignature.Common, 0.0), (sound.Melody!.TimeSignature, sound.Melody.Pickup));
        Assert.Equal(waltz.Notes, sound.Melody.Notes);
    }

    /// <summary>A printer whose script lives in memory and is replaced by a successful install.</summary>
    private sealed class Printer : IPrinterShell
    {
        public string Script { get; private set; } = TimeSignatureFlowTests.Script;
        private string _staged = "";

        public CommandResult Execute(string command)
        {
            if (command == $"cat {PrinterClient.ScriptPath}") return new(0, Script, "");
            if (command.StartsWith("date ", StringComparison.Ordinal)) return new(0, "21:30\n", "");
            if (command.StartsWith("cp -p ", StringComparison.Ordinal) && command.Contains(" && : > ", StringComparison.Ordinal)) _staged = "";
            int start = command.IndexOf($"<<'{PrinterClient.Marker}'\n", StringComparison.Ordinal);
            if (command.StartsWith("cat >> ", StringComparison.Ordinal) && start > 0)
            {
                string block = command[(start + PrinterClient.Marker.Length + 5)..];
                _staged += (_staged.Length > 0 ? "\n" : "") + block[..block.LastIndexOf($"\n{PrinterClient.Marker}", StringComparison.Ordinal)];
            }
            if (command.StartsWith("mv -f ", StringComparison.Ordinal) && command.EndsWith(PrinterClient.ScriptPath, StringComparison.Ordinal))
                Script = _staged + "\n";
            return new(0, "", "");
        }

        public void Dispose() { }
    }

    [Fact]
    public void InstallingASlot_KeepsItsBarsOnThePrinter_AlsoWhenQuietHoursRewriteIt()
    {
        var printer = new Printer();
        InstalledSound[]? after = null;
        var waltz = Waltz();
        PrinterJob.Install([waltz, new Melody(), new Melody()], installed: (_, sounds) => after = sounds)
            .Execute(new PrinterClient(() => printer));
        Assert.Contains("    # printmelody time 3/4 1\n", printer.Script);
        Assert.True(waltz.SameMusic(after![0].Melody!));

        // Quiet hours rewrite every installed sound from what the printer holds: the waltz keeps its bars.
        var jig = Jig();
        new PrinterClient(() => printer).InstallPack(new Dictionary<int, Melody> { [2] = jig }, new QuietHours(22, 7));
        var sounds = ScriptGenerator.ReadInstalled(printer.Script);
        Assert.True(waltz.SameMusic(sounds[0].Melody!));
        Assert.True(jig.SameMusic(sounds[1].Melody!));
        Assert.All(sounds.Take(2), sound => Assert.Equal(new QuietHours(22, 7), sound.Quiet));
    }

    // --- Presets, the library and the transport ---

    [Fact]
    public void MetredPresets_KeepEveryNoteInsideItsBar()
    {
        var metred = MelodyPresets.All.Where(preset => preset.Meter != null).ToList();
        Assert.Equal(16, metred.Count);
        // 'O sole mio holds three notes over the bar line and Libiamo two, tied as their scores write them.
        string[] tiedAsWritten = ["✓ O Sole Mio", "✓ Libiamo (La Traviata)"];
        foreach (var preset in metred.Where(preset => !tiedAsWritten.Contains(preset.Name)))
            AssertEveryNoteInsideItsBar(preset);
    }

    [Theory]
    [InlineData("✓ Star Wars Main Theme", 1.0, 16.0, 12)]
    [InlineData("✓ Super Mario Intro", 0.0, 12.0, 0)]
    public void FamousIntros_FillWholeFourFourBars(string name, double pickup, double beats, int triplets)
    {
        var preset = MelodyPresets.All.Single(p => p.Name == name);
        Assert.Equal((TimeSignature.Common, pickup), (preset.TimeSignature, preset.Pickup));
        Assert.Equal(beats, preset.Notes.Sum(note => note.Beats), 9);
        Assert.Equal(triplets, preset.Notes.Count(note => Math.Abs(note.Beats * 3 - 1) < 1e-9));
        AssertEveryNoteInsideItsBar(preset);
        // Written out: nothing tied over a bar line, and each three-note figure under one triplet number.
        var bars = ScoreLayout.Bars(MelodyPresets.ToMelody(preset));
        Assert.Equal(pickup > 0 ? 5 : 3, bars.Count);
        Assert.False(bars[^1][^1].TieStart);
        Assert.All(bars.Skip(1), bar => Assert.False(bar[0].TieStop));
        Assert.Equal(triplets / 3, bars.Sum(bar => SheetMusic.TupletRuns(bar).Count()));
    }

    [Fact]
    public void AuldLangSyne_IsTheWholeFirstVerse_UnderFifteenSeconds()
    {
        var preset = MelodyPresets.All.Single(p => p.Name == "✓ Auld Lang Syne");
        Assert.Equal((TimeSignature.Common, 1.0, 32.0), (preset.TimeSignature, preset.Pickup, preset.Notes.Sum(n => n.Beats)));
        AssertEveryNoteInsideItsBar(preset);
        // The upbeat and the closing bar of three beats make one whole bar, as in the score.
        var bars = ScoreLayout.Bars(MelodyPresets.ToMelody(preset));
        Assert.Equal(9, bars.Count);
        var melody = MelodyPresets.ToMelody(preset);
        Assert.InRange(melody.TotalSeconds, 14, 15);
        Assert.DoesNotContain(MelodyCheck.Analyze(melody), finding => finding.Level != FindingLevel.Info);
    }

    private static void AssertEveryNoteInsideItsBar(MelodyPresets.Preset preset)
    {
        var melody = MelodyPresets.ToMelody(preset);
        melody.Validate(allowEmpty: false);
        Assert.Equal((preset.TimeSignature, preset.Pickup), (melody.TimeSignature, melody.Pickup));
        double bar = preset.TimeSignature.BarBeats, start = 0;
        foreach (var note in preset.Notes)
        {
            double end = start + note.Beats;
            // Bar lines fall where the pickup ends and every bar after it.
            for (double line = preset.Pickup; line < end - 1e-9; line += bar)
                Assert.False(line > start + 1e-9, $"{preset.Name}: the note at beat {start} crosses the bar line at {line}.");
            start = end;
        }
    }

    [Theory]
    [InlineData("✓ Minuet in G", "3/4", 0.0, 24.0)]
    [InlineData("✓ Greensleeves", "6/8", 0.5, 24.5)]
    [InlineData("✓ Brahms' Lullaby", "3/4", 1.0, 25.0)]
    [InlineData("✓ O Sole Mio", "2/4", 0.5, 14.5)]
    [InlineData("✓ La Donna e Mobile (Rigoletto)", "3/8", 0.0, 12.0)]
    [InlineData("✓ Libiamo (La Traviata)", "3/8", 0.5, 14.0)]
    public void NewPresets_AreWholePhrases_ThatTheBuzzerCheckPasses(string name, string meter, double pickup, double beats)
    {
        var preset = MelodyPresets.All.Single(p => p.Name == name);
        Assert.Equal((meter, pickup, beats), (preset.Meter, preset.Pickup, preset.Notes.Sum(n => n.Beats)));
        Assert.Equal(0, (beats - pickup) % preset.TimeSignature.BarBeats, 9);
        var melody = MelodyPresets.ToMelody(preset);
        Assert.DoesNotContain(MelodyCheck.Analyze(melody), finding => finding.Level != FindingLevel.Info);
    }

    [Fact]
    public void ItalianClassics_AreTheirRefrains_InTheirKeys_UnderFifteenSeconds()
    {
        // 'O sole mio: the refrain after its eighth-note upbeat, tied over the bar lines as the score writes it; the
        // E-flat it borrows from G minor is written as a flat and the leading tone F sharp as a sharp.
        var sole = MelodyPresets.All.Single(p => p.Name == "✓ O Sole Mio");
        var soleMelody = MelodyPresets.ToMelody(sole);
        Assert.InRange(soleMelody.TotalSeconds, 12, 12.5);
        var soleBars = ScoreLayout.Bars(soleMelody);
        Assert.Equal(8, soleBars.Count);
        Assert.Contains(soleBars[1], note => note.TieStart);
        var soleNotes = soleBars.SelectMany(bar => bar).Where(note => note.Pitch != null).ToList();
        Assert.All(soleNotes.Where(note => note.Pitch % 12 == 3), note => Assert.Equal(-1, note.Alter));
        Assert.All(soleNotes.Where(note => note.Pitch % 12 == 6), note => Assert.Equal(1, note.Alter));

        // Funiculi, funicula: the sixteen bars of the refrain in 6/8 and E-flat major, the last one cut after its E-flat.
        var funiculi = MelodyPresets.All.Single(p => p.Name == "✓ Funiculi Funicula");
        Assert.Equal(("6/8", 0.0, 46.0), (funiculi.Meter, funiculi.Pickup, funiculi.Notes.Sum(n => n.Beats)));
        AssertEveryNoteInsideItsBar(funiculi);
        var funiculiMelody = MelodyPresets.ToMelody(funiculi);
        Assert.InRange(funiculiMelody.TotalSeconds, 14, 15);
        Assert.Equal(-3, ScoreLayout.Key(funiculiMelody));
        Assert.Equal(16, ScoreLayout.Bars(funiculiMelody).Count);
        Assert.DoesNotContain(MelodyCheck.Analyze(funiculiMelody), finding => finding.Level != FindingLevel.Info);
    }

    [Theory]
    [InlineData("✓ La Donna e Mobile (Rigoletto)", 10.4, 10.5, 8, 0)]
    [InlineData("✓ Libiamo (La Traviata)", 8.1, 8.2, 10, 2)]
    public void VerdiArias_AreInFMajor_WithEveryNoteInTheLoudestOctave(string name, double shortest, double longest, int bars,
        int ties)
    {
        // Both are moved up to F major, from B major and B-flat major, so nothing leaves C5-C6.
        var melody = MelodyPresets.ToMelody(MelodyPresets.All.Single(p => p.Name == name));
        Assert.InRange(melody.TotalSeconds, shortest, longest);
        Assert.All(melody.Notes.Where(note => !note.IsRest), note => Assert.InRange(MelodyCheck.Midi(note), 72, 84));
        Assert.Equal(-1, ScoreLayout.Key(melody));
        var written = ScoreLayout.Bars(melody);
        Assert.Equal(bars, written.Count);
        Assert.Equal(ties, written.Sum(bar => bar.Count(note => note.TieStart)));
        // Only the chromatic steps of Libiamo, G sharp and F sharp rising to the note above, carry a sign.
        var signs = written.SelectMany(bar => bar).Where(note => note.Accidental != null).ToList();
        Assert.All(signs, note => Assert.Equal("sharp", note.Accidental));
        Assert.Equal(name.StartsWith("✓ Libiamo") ? 3 : 0, signs.Count);
    }

    [Fact]
    public void FurElise_IsWrittenInItsOwnThreeEight_AndSoundsAsBefore()
    {
        var preset = MelodyPresets.All.Single(p => p.Name == "✓ Fur Elise");
        Assert.Equal((65, "3/8", 0.5, 28), (preset.Bpm, preset.Meter, preset.Pickup, preset.Notes.Length));
        // The same notes at half their length and half the tempo: 17.5 beats at 130 BPM before.
        Assert.Equal(17.5 * 60 / 130, MelodyPresets.ToMelody(preset).TotalSeconds, 9);
    }

    [Fact]
    public void AMelodyFileInTheLibrary_KeepsItsBars_WhenLoadedIntoASlot() => Sta.Run(() =>
    {
        string folder = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "Waltz.json"), Waltz().ToJson());
            using var form = new MainForm(offline: true) { UserMelodiesDir = folder };
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(MainForm).GetMethod("RefreshUserLibrary", flags)!.Invoke(form, null);
            var browser = Field<PresetBrowserControl>(form, "_browser");
            var mine = (List<MelodyPresets.Preset>)typeof(PresetBrowserControl).GetField("_userPresets", flags)!.GetValue(browser)!;
            var waltz = Assert.Single(mine, preset => preset.Name == "Waltz");
            Assert.Equal(("3/4", 1.0), (waltz.Meter, waltz.Pickup));
            typeof(MainForm).GetMethod("LoadPresetIntoActiveSlot", flags)!.Invoke(form, [waltz, false]);
            var roll = Field<PianoRollControl>(form, "_pianoRoll");
            Assert.Equal((ThreeFour, 1.0), (roll.TimeSignature, roll.Pickup));
            Assert.Equal("3/4 ▾", Field<DarkButton>(form, "_meterButton").Text);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    [Fact]
    public void TheTransport_ShowsTheSlotsTimeSignature_AndChangesIt() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        var roll = Field<PianoRollControl>(form, "_pianoRoll");
        var button = Field<DarkButton>(form, "_meterButton");
        roll.LoadFromMelody(new Melody { Bpm = 120, Notes = [new Note("C", 5, 4), new Note("E", 5, 4)] });
        Assert.Equal("4/4 ▾", button.Text);
        static ToolStripMenuItem Item(ContextMenuStrip menu, string text) =>
            menu.Items.OfType<ToolStripMenuItem>().Single(item => item.Text == text);

        using (var menu = form.BuildMeterMenu())
        {
            Assert.True(Item(menu, "4/4").Checked);
            Assert.Equal(TimeSignature.Choices.Select(choice => choice.ToString()),
                menu.Items.OfType<ToolStripMenuItem>().Select(item => item.Text).Where(text => text!.Contains('/')));
            Item(menu, "6/8").PerformClick();
        }
        Assert.Equal((SixEight, 0.0), (roll.TimeSignature, roll.Pickup));
        Assert.Equal("6/8 ▾", button.Text);

        using (var menu = form.BuildMeterMenu())
        {
            // Half beats short of a whole 6/8 bar: none, 0.5, 1, 1.5, 2 and 2.5.
            string[] pickups = [T("Pickup · none"), F("Pickup · {0:0.#} beats", 0.5), T("Pickup · 1 beat"),
                F("Pickup · {0:0.#} beats", 1.5), F("Pickup · {0:0.#} beats", 2), F("Pickup · {0:0.#} beats", 2.5)];
            Assert.All(pickups, text => Item(menu, text));
            Assert.True(Item(menu, pickups[0]).Checked);
            Item(menu, pickups[5]).PerformClick();
        }
        Assert.Equal((SixEight, 2.5), (roll.TimeSignature, roll.Pickup));

        // A pickup that no longer fits the new bar is dropped.
        using (var menu = form.BuildMeterMenu())
            Item(menu, "2/4").PerformClick();
        Assert.Equal((new TimeSignature(2, 4), 0.0), (roll.TimeSignature, roll.Pickup));
        Assert.Equal("2/4 ▾", button.Text);

        roll.Undo();
        Assert.Equal((SixEight, 2.5), (roll.TimeSignature, roll.Pickup));
        roll.Undo();
        roll.Undo();
        Assert.Equal((TimeSignature.Common, 0.0), (roll.TimeSignature, roll.Pickup));
        Assert.Equal("4/4 ▾", button.Text);
        Assert.Contains(T("Sheet music…"), form.BuildMeterMenu().Items.OfType<ToolStripMenuItem>().Select(item => item.Text));
    });
}
