using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Windows.Forms;
using NAudio.Midi;
using PrinterMelody.App;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.Tests;

/// <summary>Create → Record live: keys timed against the metronome, placed on a grid, and the sound that times them.</summary>
public class LiveRecordingTests
{
    private const int Bpm = 120;

    /// <summary>The time a beat after the count-in is heard at 120 BPM: the count-in takes the first 2 s.</summary>
    private static double At(double beat) => (beat + LiveTake.CountIn(TimeSignature.Common)) * 60.0 / Bpm;

    private static string[] Written(Melody melody) => melody.Notes.Select(note =>
        (note.IsRest ? "R" : note.Name + note.Octave) + ":" + note.Beats.ToString("0.###", CultureInfo.InvariantCulture)).ToArray();

    private sealed class FakeSound : ILiveSound
    {
        public double Seconds { get; set; }
        public int? Clicking { get; private set; }
        public double BarBeats { get; private set; }
        public int CountIn { get; private set; }
        public List<string> Played { get; } = [];
        public bool Disposed { get; private set; }

        public void StartClicks(int bpm, double barBeats = 4, int countIn = 4)
        {
            Clicking = bpm;
            BarBeats = barBeats;
            CountIn = countIn;
            Seconds = 0;
        }

        public void StopClicks() => Clicking = null;

        public void NoteOn(int pitch) => Played.Add("on " + pitch);

        public void NoteOff(int pitch) => Played.Add("off " + pitch);

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeKeyboard(string name) : IMidiKeyboard
    {
        public string Name { get; } = name;
        public bool ListensForReleases => KeyReleased != null;

        public event Action<int>? KeyPressed;
        public event Action<int>? KeyReleased;

        public bool ListensForPresses => KeyPressed != null;
        public void Press(int pitch) => KeyPressed?.Invoke(pitch);
        public void Release(int pitch) => KeyReleased?.Invoke(pitch);

        public void Start() { }

        public void Dispose() { }
    }

    private static T Field<T>(MainForm form, string name) =>
        (T)typeof(MainForm).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;

    // --- The take ---

    [Fact]
    public void NotesOnTheBeat_KeepTheirLengths()
    {
        var take = new LiveTake(Bpm);
        take.Press(60, At(0));
        take.Release(60, At(0.9));
        take.Press(64, At(1));
        take.Release(64, At(1.95));
        take.Press(67, At(2));
        take.Release(67, At(3.9));
        var live = take.Place(0.25);
        Assert.Equal(["C4:1", "E4:1", "G4:2"], Written(live.Melody!));
        Assert.Equal(Bpm, live.Melody!.Bpm);
        Assert.Equal(F("{0} notes at {1} BPM.", 3, Bpm), live.Report);
    }

    [Fact]
    public void EarlyAndLateKeys_SnapToTheNearestStep()
    {
        var take = new LiveTake(Bpm);
        // A little before the downbeat still counts as on it.
        take.Press(60, At(-0.1));
        take.Release(60, At(0.45));
        take.Press(62, At(0.62));
        take.Release(62, At(1.1));
        Assert.Equal(["C4:0.5", "D4:0.5"], Written(take.Place(0.25).Melody!));
    }

    [Fact]
    public void TheNextKey_EndsTheNote_AndAnOlderKeyLetGoChangesNothing()
    {
        var take = new LiveTake(Bpm);
        take.Press(60, At(0));
        take.Press(62, At(1));
        take.Release(60, At(1.2));
        take.Release(62, At(2));
        Assert.Equal(2, take.Count);
        Assert.Equal(["C4:1", "D4:1"], Written(take.Place(0.25).Melody!));
    }

    [Fact]
    public void Gaps_BecomeRests_AndSilenceBeforeTheFirstNote_IsLeftOut()
    {
        var take = new LiveTake(Bpm);
        take.Press(60, At(2));
        take.Release(60, At(3));
        take.Press(62, At(4));
        take.Release(62, At(5));
        Assert.Equal(["C4:1", "R:1", "D4:1"], Written(take.Place(0.25).Melody!));
    }

    [Fact]
    public void APickupInTheCountIn_IsKept()
    {
        var take = new LiveTake(Bpm);
        take.Press(67, At(-1));
        take.Release(67, At(-0.1));
        take.Press(72, At(0));
        take.Release(72, At(2));
        Assert.Equal(["G4:1", "C5:2"], Written(take.Place(0.25).Melody!));
    }

    [Fact]
    public void ASlipOfTheFinger_GivesWayToTheNextKey()
    {
        var take = new LiveTake(Bpm);
        take.Press(64, At(0));
        take.Press(62, At(0.05));
        take.Release(62, At(1));
        var live = take.Place(0.25);
        Assert.Equal(["D4:1"], Written(live.Melody!));
        Assert.Equal(1, live.LeftOut);
        Assert.Contains(F("{0} note(s) left out on shared steps. Try a finer grid.", 1), live.Report);
    }

    [Fact]
    public void AShortTap_LastsOneStep_AndAHeldKeyEndsWithTheTake()
    {
        var take = new LiveTake(Bpm);
        take.Press(60, At(0));
        take.Release(60, At(0.02));
        take.Press(64, At(1));
        take.End(At(3));
        Assert.Equal(["C4:0.25", "R:0.75", "E4:2"], Written(take.Place(0.25).Melody!));
    }

    [Fact]
    public void KeysOutsideC4ToC7_MoveByOctaves_AndAreReported()
    {
        var take = new LiveTake(Bpm);
        take.Press(36, At(0));
        take.Release(36, At(1));
        take.Press(100, At(1));
        take.Release(100, At(2));
        var live = take.Place(0.25);
        Assert.Equal(["C4:1", "E6:1"], Written(live.Melody!));
        Assert.Equal(2, live.Folded);
        Assert.Contains(F("{0} note(s) moved by octaves into {1}.", 2, "C4–C7"), live.Report);
    }

    [Fact]
    public void AnotherGrid_PlacesTheSameTakeAgain_AndTripletsStayTriplets()
    {
        var take = new LiveTake(Bpm);
        take.Press(60, At(0));
        take.Release(60, At(0.6));
        take.Press(62, At(0.8));
        take.Release(62, At(1.3));
        Assert.Equal(["C4:0.5", "R:0.25", "D4:0.5"], Written(take.Place(0.25).Melody!));
        Assert.Equal(["C4:0.5", "R:0.5", "D4:0.5"], Written(take.Place(0.5).Melody!));

        var triplets = new LiveTake(Bpm);
        triplets.Press(60, At(0));
        triplets.Press(62, At(1.0 / 3));
        triplets.Press(64, At(2.0 / 3));
        triplets.End(At(1));
        var placed = triplets.Place(1.0 / 3).Melody!;
        Assert.Equal(["C4", "D4", "E4"], placed.Notes.Select(n => n.Name + n.Octave));
        Assert.All(placed.Notes, note => Assert.Equal(1.0 / 3, note.Beats, 9));
    }

    [Fact]
    public void NoKeys_ExplainWhatToDo_AndATakeHasALengthLimit()
    {
        var live = new LiveTake(Bpm).Place(0.25);
        Assert.Null(live.Melody);
        Assert.Equal(T("No notes were played. Press Record, wait for the bar of count-in, then play along with the clicks."), live.Report);
        Assert.Equal(2 + LiveTake.MaxSeconds, new LiveTake(Bpm).EndSeconds, 9);
    }

    [Fact]
    public void TheLimit_IsExact_EvenIfTheUiTimerWakesUpLate()
    {
        var take = new LiveTake(Bpm);
        take.Press(60, At(0));
        take.Press(67, take.EndSeconds + 0.4);
        take.End(take.EndSeconds + 2);
        var result = take.Place(0.125);
        Assert.Equal(1, result.Notes);
        Assert.Equal(LiveTake.MaxSeconds, result.Melody!.TotalSeconds, 9);
        Assert.Equal("C", result.Melody.Notes.Single().Name);
    }

    [Fact]
    public void ACoarseGrid_CanBeUndone_WithoutLosingTheOriginalNotes()
    {
        var take = new LiveTake(Bpm);
        take.Press(60, At(0));
        take.Press(62, At(0.25));
        take.Press(64, At(0.5));
        take.End(At(1));
        var coarse = take.Place(2);
        Assert.Equal(2, coarse.LeftOut);
        Assert.Equal(["E4:2"], Written(coarse.Melody!));
        var fine = take.Place(0.25);
        Assert.Equal(0, fine.LeftOut);
        Assert.Equal(["C4:0.25", "D4:0.25", "E4:0.5"], Written(fine.Melody!));
    }

    // --- The session behind the window ---

    [Fact]
    public void KeysAlwaysSound_ButOnlyARecordingTimesThem()
    {
        var sound = new FakeSound();
        var session = new LiveSession(sound, Bpm, TimeSignature.Common);
        session.Press(72);
        session.Release(72);
        Assert.Null(session.Take);

        session.Record();
        Assert.Equal(Bpm, sound.Clicking);
        sound.Seconds = At(0);
        // C2 sounds as C4, the buzzer's lowest note, and the take reports the move.
        session.Press(36);
        sound.Seconds = At(1);
        session.Release(36);
        sound.Seconds = At(1.5);
        session.Stop();
        Assert.Null(sound.Clicking);
        Assert.False(session.Recording);
        Assert.Equal(["on 72", "off 72", "on 60", "off 60"], sound.Played);
        var live = session.Take!.Place(0.25);
        Assert.Equal(["C4:1"], Written(live.Melody!));
        Assert.Equal(1, live.Folded);

        session.Record();
        sound.Seconds = session.Take.EndSeconds - 0.01;
        Assert.False(session.Expired);
        sound.Seconds = session.Take.EndSeconds;
        Assert.True(session.Expired);
        session.Dispose();
        session.Dispose();
        Assert.True(sound.Disposed);
    }

    [Fact]
    public void ReleaseOfAnOlderKey_CannotSilenceANewerKey_OfTheSameSoundingPitch()
    {
        var sound = new FakeSound();
        using var session = new LiveSession(sound, Bpm, TimeSignature.Common);
        session.Record();
        sound.Seconds = At(0);
        session.Press(48, fromMidi: true);
        sound.Seconds = At(1);
        session.Press(60);
        session.Release(48, fromMidi: true);
        sound.Seconds = At(2);
        session.Press(60, fromMidi: true);
        session.Release(60);
        Assert.Equal(["on 60", "on 60", "on 60"], sound.Played);
        sound.Seconds = At(3);
        session.Stop();
        Assert.Equal("off 60", sound.Played[^1]);
        Assert.Equal(["C4:1", "C4:1", "C4:1"], Written(session.Take!.Place(0.25).Melody!));
    }

    [Fact]
    public void OutputLoss_EndsAtTheLastKnownPosition_WithoutLosingTheTake()
    {
        var sound = new FakeSound();
        using var session = new LiveSession(sound, Bpm, TimeSignature.Common);
        session.Record();
        sound.Seconds = At(0);
        session.Press(72);
        sound.Seconds = At(2);
        Assert.Equal(At(2), session.Seconds);
        sound.Seconds = At(1.5);
        Assert.Equal(At(2), session.Seconds);
        sound.Seconds = double.NaN;
        Assert.True(session.Expired);
        session.Stop();
        Assert.True(session.OutputLost);
        Assert.Null(sound.Clicking);
        Assert.Equal(["on 72", "off 72"], sound.Played);
        session.Record();
        Assert.False(session.Recording);
        Assert.Equal(["C5:2"], Written(session.Take!.Place(0.25).Melody!));
    }

    [Fact]
    public void BothKindsOfMidiRelease_AreAccepted_ButDrumsAreIgnored()
    {
        var down = new NoteOnEvent(0, 1, 60, 80, 100);
        var up = new NoteEvent(0, 1, MidiCommandCode.NoteOff, 60, 10);
        var upViaZero = new NoteOnEvent(0, 1, 60, 0, 100);
        Assert.Equal((60, true), MidiKeyboard.ReadKey(down));
        Assert.Equal((60, false), MidiKeyboard.ReadKey(up));
        Assert.Equal((60, false), MidiKeyboard.ReadKey(upViaZero));
        Assert.Null(MidiKeyboard.ReadKey(new NoteOnEvent(0, 10, 60, 100, 100)));
        Assert.Null(MidiKeyboard.ReadKey(new NoteEvent(0, 10, MidiCommandCode.NoteOff, 60, 0)));
    }

    // --- The window ---

    [Fact]
    public void TheWindow_CountsIn_Records_AndPutsTheTakeInTheSlot() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        Field<NumericUpDown>(form, "_bpm").Value = Bpm;
        var sound = new FakeSound();
        var roll = Field<PianoRollControl>(form, "_pianoRoll");
        roll.LoadFromMelody(new Melody { Bpm = Bpm, Notes = [new Note("G", 5, 1), new Note("R", 0, 2)] });
        using var dialog = form.BuildLiveDialog(sound);
        DarkButton Button(string text) => dialog.Controls.OfType<DarkButton>().Single(b => b.Text == T(text));
        // The window is never shown here, and a hidden button ignores PerformClick.
        void Click(string text) =>
            typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Button(text), [EventArgs.Empty]);
        void Key(Keys key, bool down) =>
            typeof(Control).GetMethod(down ? "OnKeyDown" : "OnKeyUp", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(dialog, [new KeyEventArgs(key)]);
        var grid = dialog.Controls.OfType<ComboBox>().Single();
        grid.SelectedItem = "1/16";
        var labels = dialog.Controls.OfType<Label>().ToList();

        Assert.False(Button("Use").Enabled);
        Click("● Record");
        Assert.Equal(Bpm, sound.Clicking);
        Assert.Equal(T("■ Stop"), Button("■ Stop").Text);

        // Z is C4 and X is D4; a key held down repeats, but only its first press counts.
        sound.Seconds = At(0);
        Key(Keys.Z, down: true);
        Key(Keys.Z, down: true);
        sound.Seconds = At(1);
        Key(Keys.Z, down: false);
        Key(Keys.X, down: true);
        sound.Seconds = At(3);
        Key(Keys.X, down: false);
        using (var bitmap = new Bitmap(dialog.Width, dialog.Height))
        {
            dialog.CreateControl();
            dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, dialog.Size));
        }
        Click("■ Stop");
        Assert.Null(sound.Clicking);
        Assert.Equal(["on 60", "off 60", "on 62", "off 62"], sound.Played);
        string report = F("{0} notes at {1} BPM.", 2, Bpm);
        Assert.Contains(labels, label => label.Text == report);
        Assert.Contains(labels, label => label.Text == F("Take of {0:0.0} s", 1.5));
        Assert.True(Button("Use").Enabled);
        Assert.Equal(T("● Record again"), Button("● Record again").Text);

        // Another grid places the same take again.
        Click("Listen");
        Assert.False(Field<TransportController>(form, "_transport").Audition); // Silent in the offline view.
        grid.SelectedItem = "1/2";
        Assert.Contains(labels, label => label.Text == report);
        Assert.Contains(labels, label => label.Text == F("Take of {0:0.0} s", 2.0));
        grid.SelectedItem = "1/16";
        using (var bitmap = new Bitmap(dialog.Width, dialog.Height))
            dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, dialog.Size));

        Click("Use");
        Assert.Equal(DialogResult.OK, dialog.DialogResult);
        Assert.Equal(["C4:1", "D4:2"], Written(roll.ExportToMelody(Bpm)));
        var flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
        int slot = (int)typeof(MainForm).GetProperty("ActiveSlot", flags)!.GetValue(form)!;
        string slotName = (string)typeof(MainForm).GetMethod("SlotName", flags)!.Invoke(null, [slot])!;
        Assert.Equal(F("Live take placed in {0}. Ctrl+Z restores the previous melody.", slotName) + " " + report,
            Field<Label>(form, "_statusLeft").Text);
        Assert.Single(roll.UndoHistory);
        roll.Undo();
        Assert.Equal(["G5:1", "R:2"], Written(roll.ExportToMelody(Bpm)));
        dialog.Dispose();
        Assert.True(sound.Disposed);
    });

    [Fact]
    public void MidiKeys_PlayInTheOpenWindow_AndStepRecordAgainAfterIt() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        var keyboard = new FakeKeyboard("Arturia MiniLab");
        form.MidiDevices = () => [keyboard.Name];
        form.OpenMidi = _ => keyboard;
        form.StartMidiKeyboard(0);
        Assert.True(keyboard.ListensForPresses && keyboard.ListensForReleases);
        var roll = Field<PianoRollControl>(form, "_pianoRoll");
        roll.ClearAll();
        roll.StepRecordEnabled = true;

        var sound = new FakeSound();
        using (form.BuildLiveDialog(sound))
        {
            form.PlayMidiKey(84);
            form.ReleaseMidiKey(84);
            Assert.Equal(["on 84", "off 84"], sound.Played);
            Assert.Equal(0, roll.NoteCount);
        }
        Assert.True(sound.Disposed);
        form.ReleaseMidiKey(84);
        form.PlayMidiKey(84);
        Assert.Equal(1, roll.NoteCount);
    });

    [Fact]
    public void TheOfflineView_IsSilent_AndTheCreateMenuOffersLiveRecording() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        using (var sound = form.CreateLiveSound())
        {
            var silent = Assert.IsType<SilentLiveSound>(sound);
            silent.StartClicks(Bpm);
            silent.NoteOn(60);
            silent.NoteOff(60);
            Assert.InRange(silent.Seconds, 0, 5);
            silent.StopClicks();
        }
        form.MidiDevices = () => [];
        var items = form.BuildComposeMenu().Items.OfType<ToolStripMenuItem>().Select(item => item.Text).ToList();
        Assert.Contains(T("Record live with the metronome…"), items);
    });

    [Fact]
    public void Cancel_DropsTheTake_AndQueuedMidiCannotLeakIntoStepRecording() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        _ = form.Handle; // Allow the simulated MIDI driver's callbacks to post to this window.
        var keyboard = new FakeKeyboard("MIDI");
        form.MidiDevices = () => [keyboard.Name];
        form.OpenMidi = _ => keyboard;
        form.StartMidiKeyboard(0);
        var roll = Field<PianoRollControl>(form, "_pianoRoll");
        roll.LoadFromMelody(new Melody { Bpm = Bpm, Notes = [new Note("G", 5, 2)] });
        roll.StepRecordEnabled = true;
        var sound = new FakeSound();
        using (var dialog = form.BuildLiveDialog(sound))
        {
            var session = Field<LiveSession>(form, "_live");
            session.Record();
            sound.Seconds = At(0);
            keyboard.Press(72);
            Application.DoEvents();
            sound.Seconds = At(1);
            keyboard.Release(72);
            Application.DoEvents();
            Assert.Equal(["on 72", "off 72"], sound.Played);
            Assert.Equal(1, session.Take!.Count);
            keyboard.Press(74); // Arrived in the take, but the UI reads it only after Cancel.
            dialog.DialogResult = DialogResult.Cancel;
        }
        Application.DoEvents();
        Assert.Null(sound.Clicking);
        Assert.True(sound.Disposed);
        Assert.Equal(["G5:2"], Written(roll.ExportToMelody(Bpm)));
        Assert.False(roll.CanUndo);
        keyboard.Press(76);
        Application.DoEvents();
        Assert.Equal(2, roll.NoteCount);
    });

    [Fact]
    public void LosingFocus_ReleasesAHeldKey_AndARetryStartsWithAnEmptyTake() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        Field<NumericUpDown>(form, "_bpm").Value = Bpm;
        var sound = new FakeSound();
        using var dialog = form.BuildLiveDialog(sound);
        var session = Field<LiveSession>(form, "_live");
        session.Record();
        sound.Seconds = At(0);
        session.Press(62);
        sound.Seconds = At(1);
        typeof(Form).GetMethod("OnDeactivate", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dialog, [EventArgs.Empty]);
        sound.Seconds = At(4);
        session.Stop();
        Assert.Equal(["D4:1"], Written(session.Take!.Place(0.25).Melody!));
        Assert.Equal(["on 62", "off 62"], sound.Played);
        session.Record();
        session.Stop();
        Assert.Null(session.Take.Place(0.25).Melody);
    });

    [Fact]
    public void MissingAudioOutput_IsExplained_AndNoTakeIsStarted() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        form.MidiDevices = () => [];
        form.CreateLiveSound = () => throw new InvalidOperationException();
        var item = form.BuildComposeMenu().Items.OfType<ToolStripMenuItem>()
            .Single(entry => entry.Text == T("Record live with the metronome…"));
        item.PerformClick();
        Assert.Contains("No sound output", Field<Label>(form, "_statusLeft").Text);
        Assert.Null(Field<LiveSession?>(form, "_live"));
    });

    // --- The sound ---

    private static int Crossings(float[] samples, int from, int length)
    {
        int crossings = 0;
        for (int i = from + 1; i < from + length; i++)
            if (samples[i - 1] < 0 != samples[i] < 0 && (samples[i - 1] != 0 || samples[i] != 0)) crossings++;
        return crossings;
    }

    private static double Energy(float[] samples, int from, int length) =>
        samples.Skip(from).Take(length).Sum(sample => (double)sample * sample);

    [Fact]
    public void TheClicks_FallOnTheBeats_WithAnAccentEveryBar()
    {
        var source = new LiveSource(new ToneSynth(PreviewToneMode.Piezo, null), 1.0);
        var before = new float[1000];
        source.Read(before, 0, before.Length);
        Assert.Equal(0, Energy(before, 0, before.Length));
        Assert.Equal(1000, source.StartClicks(Bpm));

        var clicks = new float[LiveSource.Rate * 2 + 2000];
        source.Read(clicks, 0, clicks.Length);
        int beat = LiveSource.Rate / 2;
        for (int b = 0; b < 4; b++)
        {
            Assert.True(Energy(clicks, b * beat, 1000) > 1, $"No click on beat {b + 1}.");
            Assert.Equal(0, Energy(clicks, b * beat + 2000, beat - 3000));
        }
        // The bar's first click is higher: about 1550 Hz against 980 Hz.
        Assert.True(Crossings(clicks, 0, 1000) > Crossings(clicks, beat, 1000) + 15);
        Assert.True(Energy(clicks, 4 * beat, 1000) > 1);

        source.StopClicks();
        var after = new float[2 * beat];
        source.Read(after, 0, after.Length);
        Assert.Equal(0, Energy(after, 0, after.Length));
    }

    [Theory]
    [InlineData(PreviewToneMode.Piezo)]
    [InlineData(PreviewToneMode.Soft)]
    [InlineData(PreviewToneMode.Buzzer)]
    public void AKey_SoundsAtItsPitch_UntilItIsLetGo(PreviewToneMode mode)
    {
        var source = new LiveSource(new ToneSynth(mode, null), 1.0);
        source.NoteOn(81);
        var tone = new float[LiveSource.Rate / 10];
        source.Read(tone, 0, tone.Length);
        // A5 is 880 Hz: two zero crossings per period, 176 in a tenth of a second.
        Assert.InRange(Crossings(tone, 0, tone.Length), 172, 180);

        source.NoteOff(79);
        source.Read(tone, 0, tone.Length);
        Assert.True(Energy(tone, tone.Length - 500, 500) > 1, "Letting go of another key must not stop this one.");

        source.NoteOff(81);
        source.Read(tone, 0, tone.Length);
        Assert.Equal(0, Energy(tone, 500, tone.Length - 500));
    }
}
