using System.Globalization;
using PrinterMelody.App;
using PrinterMelody.Core;

namespace PrinterMelody.Tests;

internal static class Sta
{
    public static void Run(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        // A stuck UI test must fail, never keep the test host alive.
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(60))) throw new TimeoutException("The UI test did not finish within 60 s.");
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
}

public class Daw14Tests
{
    private static PianoRollControl Roll(string notes, double snap = 0.5)
    {
        var roll = new PianoRollControl { SnapBeats = snap };
        roll.LoadFromMelody(MelodyStudioTools.ParseRtttl("t:" + notes));
        return roll;
    }

    private static string Score(PianoRollControl roll) => string.Join(" ", roll.ExportToMelody(roll.Bpm).Notes.Select(n =>
        (n.IsRest ? "R" : $"{n.Name}{n.Octave}:") + n.Beats.ToString("0.###", CultureInfo.InvariantCulture)));

    [Fact]
    public void SelectionTransforms_OnlyChangeTheSelectedPhrase_AndUndoAsOneStep()
    {
        using var roll = Roll("d=4,o=5,b=120:c,d,e,f");
        roll.SelectSpan(new BeatRange(1, 3));
        Assert.Equal(2, roll.SelectionCount);
        Assert.True(roll.ApplyPhraseEdit(PhraseEdit.Up));
        Assert.Equal("C5:1 D#5:1 F5:1 F5:1", Score(roll));
        roll.Undo();
        Assert.Equal("C5:1 D5:1 E5:1 F5:1", Score(roll));
        roll.SelectSpan(new BeatRange(1, 3));
        Assert.True(roll.ApplyPhraseEdit(PhraseEdit.Reverse));
        Assert.Equal("C5:1 E5:1 D5:1 F5:1", Score(roll));
    }

    [Fact]
    public void ACollidingTransform_IsRefusedWithAnExplanation_AndNoUndoStep()
    {
        using var roll = Roll("d=4,o=5,b=120:c,d,e,f");
        string? hint = null;
        roll.Hint += message => hint = message;
        roll.SelectSpan(new BeatRange(1, 3));
        Assert.False(roll.ApplyPhraseEdit(PhraseEdit.Slower));
        Assert.Equal("C5:1 D5:1 E5:1 F5:1", Score(roll));
        Assert.False(roll.CanUndo);
        Assert.Contains("overlap", hint);
        Assert.True(roll.ApplyPhraseEdit(PhraseEdit.Slower, preview: false) == false);
    }

    [Fact]
    public void PreviewingATransform_LeavesTheScoreAndHistoryUntouched()
    {
        using var roll = Roll("d=8,o=5,b=120:c,d,e,f");
        Assert.True(roll.ApplyPhraseEdit(PhraseEdit.Swing, preview: true));
        roll.EndTransformPreview();
        Assert.Equal("C5:0.5 D5:0.5 E5:0.5 F5:0.5", Score(roll));
        Assert.False(roll.CanUndo);
    }

    [Fact]
    public void Swing_QuantizeLegatoStaccatoAndInvert_ProduceMusicalResults()
    {
        using var swing = Roll("d=8,o=5,b=120:c,d,e,f");
        Assert.True(swing.ApplyPhraseEdit(PhraseEdit.Swing));
        Assert.Equal("C5:0.667 D5:0.333 E5:0.667 F5:0.333", Score(swing));

        using var loose = new PianoRollControl { SnapBeats = 0.5 };
        loose.LoadFromMelody(new Melody
        {
            Notes = { new Note("R", 0, 0.1), new Note("C", 5, 0.8), new Note("R", 0, 0.15), new Note("D", 5, 0.95) },
        });
        Assert.True(loose.ApplyPhraseEdit(PhraseEdit.Quantize));
        Assert.Equal("C5:1 D5:1", Score(loose));

        using var phrase = Roll("d=4,o=5,b=120:c,p,e");
        Assert.True(phrase.ApplyPhraseEdit(PhraseEdit.Legato));
        Assert.Equal("C5:2 E5:1", Score(phrase));
        Assert.True(phrase.ApplyPhraseEdit(PhraseEdit.Shorten));
        Assert.Equal("C5:1 R1 E5:0.5", Score(phrase));
        Assert.True(phrase.ApplyPhraseEdit(PhraseEdit.Invert));
        Assert.Equal("E5:1 R1 C5:0.5", Score(phrase));
    }

    [Fact]
    public void ConformToScale_RequiresAScale_AndScaleLockSnapsInput()
    {
        using var roll = Roll("d=4,o=5,b=120:c#,f#");
        Assert.False(roll.ApplyPhraseEdit(PhraseEdit.Conform));
        roll.ScaleType = ScaleType.Major;
        Assert.True(roll.ApplyPhraseEdit(PhraseEdit.Conform));
        Assert.Equal("D5:1 G5:1", Score(roll));

        using var keys = new PianoRollControl { StepRecordEnabled = true, ScaleType = ScaleType.Major, LockScale = true };
        keys.InsertStepNote(61);
        Assert.Equal("D4", keys.ExportToMelody(120).Notes[0].Name + keys.ExportToMelody(120).Notes[0].Octave);
    }

    [Fact]
    public void Slice_ThenTie_RestoresTheOriginalNote()
    {
        using var roll = Roll("d=2,o=5,b=120:c");
        Assert.True(roll.SliceAt(0.5));
        Assert.Equal("C5:0.5 C5:1.5", Score(roll));
        Assert.False(roll.SliceAt(5));
        roll.SelectAll();
        Assert.True(roll.JoinSelected());
        Assert.Equal("C5:2", Score(roll));
        roll.Undo();
        roll.Undo();
        Assert.Equal("C5:2", Score(roll));
        Assert.False(roll.CanUndo);
    }

    [Fact]
    public void InsertingCopiedNotes_PushesTheRestOfTheSlot()
    {
        using var roll = Roll("d=4,o=5,b=120:c,d,e");
        roll.SelectSpan(new BeatRange(1, 2));
        roll.CopySelected();
        roll.InsertClipboard(1);
        Assert.Equal("C5:1 D5:1 D5:1 E5:1", Score(roll));
        roll.InsertClipboard(1.5);
        Assert.Equal("C5:1 D5:1 D5:1 E5:1", Score(roll));
    }

    [Fact]
    public void ExactNoteProperties_ApplyOrRejectAsAWhole()
    {
        using var roll = Roll("d=4,o=5,b=120:c,d");
        roll.SelectSpan(new BeatRange(0, 1));
        Assert.True(roll.EditSingle(74, 0, 0.5));
        Assert.Equal("D5:0.5 R0.5 D5:1", Score(roll));
        Assert.False(roll.EditSingle(72, 0.5, 1));
        Assert.Equal("D5:0.5 R0.5 D5:1", Score(roll));
    }

    [Fact]
    public void TransformIntoAFinalRest_ConsumesItInsteadOfLengtheningTheSlot()
    {
        using var roll = Roll("d=4,o=5,b=120:c,d,p,p");
        roll.SelectSpan(new BeatRange(1, 2));
        Assert.True(roll.ApplyPhraseEdit(PhraseEdit.Slower));
        Assert.Equal("C5:1 D5:2 R1", Score(roll));
        Assert.Equal(4, roll.TotalBeats);
    }

    [Fact]
    public void LoopRegion_IsClampedToTheMusic_AndClearedByANewMelody()
    {
        using var roll = Roll("d=4,o=5,b=120:c,d");
        BeatRange? reported = null;
        roll.LoopChanged += r => reported = r;
        roll.SetLoop(new BeatRange(1, 10));
        Assert.Equal(new BeatRange(1, 2), roll.LoopRegion);
        Assert.Equal(new BeatRange(1, 2), reported);
        roll.LoadFromMelody(MelodyStudioTools.ParseRtttl("t:d=4,o=5,b=120:e"));
        Assert.Null(roll.LoopRegion);
    }

    [Fact]
    public void LoopPlayback_WrapsInsideTheRange_AndTheClickNeverEntersTheScore()
    {
        const int frames = 88200; // four beats at 120 BPM
        var pcm = new byte[frames * 2];
        for (int i = 0; i < frames; i++) BitConverter.TryWriteBytes(pcm.AsSpan(i * 2), (short)(i % 30000));
        var original = (byte[])pcm.Clone();
        var source = new PhraseSource(pcm, 120, 1.5, new BeatRange(1, 2), repeat: true, click: false);
        var buffer = new byte[22050 * 2];
        Assert.Equal(buffer.Length, source.Read(buffer, 0, buffer.Length));
        Assert.Equal(33075 % 30000, BitConverter.ToInt16(buffer, 0));
        Assert.Equal(22050, BitConverter.ToInt16(buffer, 11025 * 2));
        Assert.Equal(1.0, source.BeatAt(0.25), 6);

        var clicked = new PhraseSource(pcm, 120, 1, new BeatRange(1, 2), repeat: false, click: true);
        var withClick = new byte[22050 * 2];
        Assert.Equal(withClick.Length, clicked.Read(withClick, 0, withClick.Length));
        Assert.Equal(0, clicked.Read(withClick, 0, 4));
        Assert.Equal(original, pcm);
        Assert.NotEqual(BitConverter.ToInt16(pcm, 22060 * 2), BitConverter.ToInt16(withClick, 10 * 2));
    }

    [Fact]
    public void RenderedAudio_HasNoCumulativeTimingDrift()
    {
        var melody = new Melody { Bpm = 157, Notes = Enumerable.Repeat(new Note("A", 4, 1.0 / 3), 1000).ToList() };
        int samples = Previewer.Render(melody).Length / 2;
        Assert.InRange(samples - melody.TotalSeconds * 44100, -1, 1);
    }

    [Fact]
    public void MidiExport_RoundTripsTripletsRestsAndTheFinalSilence()
    {
        var melody = new Melody
        {
            Bpm = 140,
            Notes = { new Note("C", 5, 1.0 / 3), new Note("R", 0, 1.0 / 3), new Note("E", 5, 1.0 / 3), new Note("G", 5, 2.0 / 3), new Note("R", 0, 0.5) },
        };
        byte[] data = MelodyStudioTools.ExportMidi(melody);
        Assert.Equal("MThd"u8.ToArray(), data[..4]);
        Assert.Equal(0, data[9]);
        var back = MelodyStudioTools.ImportMidiBytes(data, out string report);
        Assert.Equal(140, back.Bpm);
        Assert.Equal(melody.Notes.Select(n => n.Name), back.Notes.Select(n => n.Name));
        Assert.All(melody.Notes.Zip(back.Notes), pair => Assert.Equal(pair.First.Beats, pair.Second.Beats, 6));
        Assert.Equal(string.Empty, report);
    }

    [Fact]
    public void Session_KeepsAReferencePerSlot_AndRejectsAnInvalidOne()
    {
        string path = Path.Combine(AppContext.BaseDirectory, $"session-{Guid.NewGuid():N}.json");
        try
        {
            var session = new StudioSession();
            session.References[1] = MelodyPresets.ToMelody(MelodyPresets.All[3]);
            StudioSession.WriteAtomic(path, System.Text.Json.JsonSerializer.Serialize(session));
            var read = StudioSession.Read(path);
            Assert.Null(read.References[0]);
            Assert.True(session.References[1]!.SameMusic(read.References[1]!));
            session.References[2] = new Melody { Notes = { new Note("H", 5, 1) } };
            StudioSession.WriteAtomic(path, System.Text.Json.JsonSerializer.Serialize(session));
            Assert.Throws<InvalidDataException>(() => StudioSession.Read(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void MenuCommands_StillRunAfterWindowsClosesTheMenu() => Sta.Run(() =>
    {
        using var owner = new System.Windows.Forms.Form
        {
            ShowInTaskbar = false, Opacity = 0,
            StartPosition = System.Windows.Forms.FormStartPosition.Manual,
            Location = new System.Drawing.Point(-32000, -32000),
        };
        owner.Show();
        using var menus = new MenuHost();
        int runs = 0;
        var menu = menus.Create();
        var item = menu.Items.Add("Run", null, (_, _) => runs++);
        menu.Show(owner, System.Drawing.Point.Empty);
        System.Windows.Forms.Application.DoEvents();
        item.PerformClick();
        System.Windows.Forms.Application.DoEvents();
        Assert.Equal(1, runs);
        menus.Create();
        Assert.True(menu.IsDisposed);
    });
}
