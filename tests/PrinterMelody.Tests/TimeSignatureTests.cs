using System.Drawing;
using System.Windows.Forms;
using PrinterMelody.App;
using PrinterMelody.Core;

namespace PrinterMelody.Tests;

/// <summary>Time signatures and pickups: kept in the melody, written on the sheet and carried by every score format.</summary>
public class TimeSignatureTests
{
    private static Melody Tune(string meter, double pickup, params (string Name, int Octave, double Beats)[] notes)
    {
        var melody = new Melody { Bpm = 96, Pickup = pickup, Notes = notes.Select(note => new Note(note.Name, note.Octave, note.Beats)).ToList() };
        melody.TimeSignature = TimeSignature.TryParse(meter, out var signature) ? signature : throw new ArgumentException(meter);
        return melody;
    }

    /// <summary>A waltz that starts on the third beat: G | C C D | E. | D C B A.</summary>
    private static Melody Waltz() => Tune("3/4", 1,
        ("G", 5, 1), ("C", 6, 1), ("C", 6, 1), ("D", 6, 1), ("E", 6, 3), ("D", 6, 0.5), ("C", 6, 0.5), ("B", 5, 1), ("A", 5, 1));

    private static string Describe(ScoreNote note) =>
        (note.IsRest ? "R" : note.Pitch.ToString()) + "@" + note.Start + ":" + note.Type + new string('.', note.Dots)
        + (note.TieStart ? "~" : "") + (note.WholeBar ? "!" : "");

    private static string Bar(List<ScoreNote> bar) => string.Join(" ", bar.Select(Describe));

    private static bool Contains(byte[] data, byte[] part)
    {
        for (int i = 0; i + part.Length <= data.Length; i++)
            if (data.AsSpan(i, part.Length).SequenceEqual(part)) return true;
        return false;
    }

    [Fact]
    public void TimeSignatures_AreReadAndChecked_AndAMelodyFileKeepsThemOnlyWhenNotFourFour()
    {
        Assert.True(TimeSignature.TryParse(" 6 / 8 ", out var sixEight));
        Assert.Equal(new TimeSignature(6, 8), sixEight);
        Assert.Equal((2880, 3.0, true, 1440), (sixEight.BarTicks, sixEight.BarBeats, sixEight.Compound, sixEight.GroupTicks));
        var threeFour = new TimeSignature(3, 4);
        Assert.Equal((2880, false, 960), (threeFour.BarTicks, threeFour.Compound, threeFour.GroupTicks));
        Assert.Equal("12/8", new TimeSignature(12, 8).ToString());
        foreach (string wrong in new[] { "", "3", "3/5", "0/4", "33/4", "17/4", "3/4/4", "\u0663/4", "C" })
            Assert.False(TimeSignature.TryParse(wrong, out _), wrong);
        // Lengths doubled or halved to keep the tempo keep the bars where they were.
        Assert.Equal(new TimeSignature(3, 2), threeFour.Scaled(2));
        Assert.Equal(new TimeSignature(6, 16), sixEight.Scaled(0.5));
        Assert.Null(new TimeSignature(3, 1).Scaled(2));

        var melody = new Melody { Bpm = 90, Notes = [new Note("G", 5, 1), new Note("C", 6, 3)] };
        Assert.DoesNotContain("Meter", melody.ToJson());
        Assert.DoesNotContain("Pickup", melody.ToJson());
        melody.TimeSignature = threeFour;
        melody.Pickup = 1;
        string json = melody.ToJson();
        Assert.Contains("\"Meter\": \"3/4\"", json);
        Assert.Contains("\"Pickup\": 1", json);
        var read = Melody.FromJson(json);
        Assert.Equal((threeFour, 1.0), (read.TimeSignature, read.Pickup));
        Assert.True(read.SameMusic(melody));

        // A changed time signature is a change to save; 4/4 leaves the field out again.
        var copy = melody.Copy();
        Assert.True(copy.SameMusic(melody));
        copy.TimeSignature = TimeSignature.Common;
        Assert.Null(copy.Meter);
        Assert.False(copy.SameMusic(melody));
        Assert.Throws<InvalidDataException>(() => Melody.FromJson(json.Replace("3/4", "3/5")));
        Assert.Throws<InvalidDataException>(() => Melody.FromJson(json.Replace("\"Pickup\": 1", "\"Pickup\": 3")));
    }

    [Fact]
    public void AWaltzWithAPickup_IsWrittenInBarsOfThree_AfterAPickupBarNumberedZero()
    {
        var waltz = Waltz();
        waltz.Notes.Add(new Note("R", 0, 3));
        var bars = ScoreLayout.Bars(waltz);

        // The pickup is the end of a full bar; a bar of rest is one whole rest, whatever its length.
        Assert.Equal(["79@1920:quarter", "84@0:quarter 84@960:quarter 86@1920:quarter", "88@0:half.", "86@0:eighth 84@480:eighth 83@960:quarter 81@1920:quarter",
            "R@0:whole!"], bars.Select(Bar));
        Assert.Equal(2880, bars[4][0].Length);
        var time = ScoreTime.Of(waltz);
        Assert.Equal((0, 1, 4), (time.Number(0), time.Number(1), time.Number(4)));
        Assert.Equal((0L, 960L, 3840L), (time.BarStart(0), time.BarStart(1), time.BarStart(2)));

        // Listening and clicking follow the beats of the melody, the pickup included.
        var layout = SheetMusic.Arrange(waltz, 900, 9);
        Assert.Equal(0, SheetMusic.BeatOf(layout, 0));
        Assert.Equal(1, SheetMusic.BeatOf(layout, 1));
        Assert.Equal(4, SheetMusic.BeatOf(layout, 4));
        Assert.Equal(0, SheetMusic.NoteAt(layout, 0.5));
        Assert.Equal(3, SheetMusic.NoteAt(layout, 3.5));
        Assert.Equal(4, SheetMusic.NoteAt(layout, 6.9));
        Assert.Equal(layout.Notes.Count - 1, SheetMusic.NoteAt(layout, 11.5));
        using var page = SheetMusic.RenderPages(waltz, "Waltz", names: true)[0];
        Assert.Equal(1240, page.Width);
    }

    [Fact]
    public void CompoundTime_GroupsEighthsInThrees_AndShowsTheDottedBeatsANoteCrosses()
    {
        var jig = Tune("6/8", 0,
            ("C", 5, 0.5), ("D", 5, 0.5), ("E", 5, 0.5), ("F", 5, 0.5), ("G", 5, 0.5), ("A", 5, 0.5),
            ("C", 5, 0.5), ("D", 5, 2), ("E", 5, 0.5),
            ("F", 5, 3));
        var bars = ScoreLayout.Bars(jig);
        Assert.Equal(["0,1,2", "3,4,5"], SheetMusic.BeamGroups(bars[0], jig.TimeSignature.GroupTicks).Select(group => string.Join(",", group)));
        // A note from the second eighth over the middle of the bar is tied where the second beat starts.
        Assert.Equal("72@0:eighth 74@480:quarter~ 74@1440:quarter 76@2400:eighth", Bar(bars[1]));
        Assert.Equal("77@0:half.", Bar(bars[2]));

        // A whole bar of 9/8 is a dotted half tied to a dotted quarter, never a whole note and an eighth.
        var slip = Tune("9/8", 0, ("G", 5, 4.5));
        Assert.Equal("79@0:half.~ 79@2880:quarter.", Bar(ScoreLayout.Bars(slip)[0]));

        // In simple time the beat stays a quarter: 4/4 is written as before.
        var common = Tune("4/4", 0, ("C", 5, 0.5), ("D", 5, 2), ("E", 5, 1.5));
        Assert.Equal("72@0:eighth 74@480:half 76@2400:quarter.", Bar(ScoreLayout.Bars(common)[0]));
    }

    [Fact]
    public void MusicXml_WritesTheTimeSignature_AndThePickupAsAnImplicitBar_AndReadsThemBack()
    {
        var waltz = Waltz();
        string xml = MusicXml.Export(waltz, "Waltz");
        Assert.Contains("<beats>3</beats>", xml);
        Assert.Contains("<beat-type>4</beat-type>", xml);
        Assert.Contains("<measure number=\"0\" implicit=\"yes\">", xml);
        Assert.Contains("<measure number=\"1\">", xml);
        var back = MusicXml.Import(MusicXml.Load(MusicXml.Write(waltz, "Waltz"))).Melody;
        Assert.Equal((new TimeSignature(3, 4), 1.0, waltz.Bpm), (back.TimeSignature, back.Pickup, back.Bpm));
        Assert.Equal(waltz.Notes, back.Notes);

        var jig = Tune("6/8", 0, ("C", 5, 0.5), ("D", 5, 0.5), ("E", 5, 0.5), ("F", 5, 1.5), ("G", 5, 3));
        string written = MusicXml.Export(jig, "Jig");
        Assert.Contains("<beats>6</beats>", written);
        Assert.Contains("<beat-type>8</beat-type>", written);
        Assert.DoesNotContain("implicit", written);
        var jigBack = MusicXml.Import(MusicXml.Load(MusicXml.Write(jig, "Jig"))).Melody;
        Assert.Equal((new TimeSignature(6, 8), 0.0), (jigBack.TimeSignature, jigBack.Pickup));
        Assert.Equal(jig.Notes, jigBack.Notes);
    }

    [Fact]
    public void Abc_WritesTheTimeSignature_WithThePickupBeforeTheFirstBarLine_AndReadsThemBack()
    {
        var waltz = Waltz();
        string abc = AbcNotation.Export(waltz, "Waltz");
        Assert.Contains("\nM:3/4\nL:1/8\n", abc);
        Assert.Contains("g2 | c'2 c'2 d'2 | e'6 | d'c' b2 a2 |]", abc);
        var back = AbcNotation.Import(abc).Melody;
        Assert.Equal((new TimeSignature(3, 4), 1.0), (back.TimeSignature, back.Pickup));
        Assert.Equal(waltz.Notes, back.Notes);

        // A tune from a collection: the notes before the first bar line are the pickup.
        var hornpipe = AbcNotation.Import("X:1\nT:Pickup\nM:6/8\nL:1/8\nK:G\nD | GAB c2A | B3 G3 |]").Melody;
        Assert.Equal((new TimeSignature(6, 8), 0.5), (hornpipe.TimeSignature, hornpipe.Pickup));
        Assert.Equal(TimeSignature.Common, AbcNotation.Import("X:1\nM:C\nL:1/4\nK:C\nC D E F|]").Melody.TimeSignature);
    }

    [Fact]
    public void ATuneShorterThanABar_ComesBackAsOneShortBar_NotAsAPickup()
    {
        // Three and a half beats in 4/4, as the Mario 1-Up chime: there is no full bar for a pickup to lead into.
        var chime = new Melody
        {
            Bpm = 195,
            Notes = [new Note("E", 5, 0.5), new Note("G", 5, 0.5), new Note("E", 6, 0.5), new Note("C", 6, 0.5), new Note("D", 6, 0.5), new Note("G", 6, 1)],
        };
        var fromAbc = AbcNotation.Import(AbcNotation.Export(chime, "Chime")).Melody;
        var fromMusicXml = MusicXml.Import(MusicXml.Load(MusicXml.Write(chime, "Chime"))).Melody;
        Assert.True(chime.SameMusic(fromAbc));
        Assert.True(chime.SameMusic(fromMusicXml));
        Assert.Equal(0.0, AbcNotation.Import("X:1\nM:6/8\nL:1/8\nK:G\nGAB c2|]").Melody.Pickup);
    }

    [Fact]
    public void Midi_WritesThePickupAsAShortFirstBar_AndReadsTheTimeSignatureBack()
    {
        var waltz = Waltz();
        byte[] midi = MelodyStudioTools.ExportMidi(waltz);
        // A bar of 1/4 at the start, then 3/4 from the end of the pickup, 960 ticks later.
        Assert.True(Contains(midi, [0x00, 0xFF, 0x58, 4, 1, 2, 24, 8]));
        Assert.True(Contains(midi, [0x87, 0x40, 0xFF, 0x58, 4, 3, 2, 24, 8]));
        var back = MelodyStudioTools.ImportMidiBytes(midi);
        Assert.Equal((new TimeSignature(3, 4), 1.0), (back.TimeSignature, back.Pickup));
        Assert.Equal(waltz.Notes, back.Notes);

        var jig = Tune("6/8", 0, ("C", 5, 1.5), ("G", 5, 1.5));
        Assert.True(Contains(MelodyStudioTools.ExportMidi(jig), [0x00, 0xFF, 0x58, 4, 6, 3, 24, 8]));
        Assert.Equal(new TimeSignature(6, 8), MelodyStudioTools.ImportMidiBytes(MelodyStudioTools.ExportMidi(jig)).TimeSignature);
        // 4/4 is what a MIDI file without a time signature means, so none is written for it.
        Assert.False(Contains(MelodyStudioTools.ExportMidi(Tune("4/4", 0, ("C", 5, 4))), [0xFF, 0x58]));
    }

    [Fact]
    public void Midi_WritesTheKeySignatureOfTheSheetMusic_AndReadsTheSameNotesBack()
    {
        // FF 59 02 sf mi at the start: one flat for Happy Birthday in F, three sharps for the Nokia tune, none in C.
        var birthday = MelodyPresets.ToMelody(MelodyPresets.All.Single(p => p.Name == "✓ Happy Birthday"));
        var nokia = MelodyPresets.ToMelody(MelodyPresets.All.Single(p => p.Name == "✓ Nokia Classic"));
        Assert.True(Contains(MelodyStudioTools.ExportMidi(birthday), [0x00, 0xFF, 0x59, 2, 0xFF, 0]));
        Assert.True(Contains(MelodyStudioTools.ExportMidi(nokia), [0x00, 0xFF, 0x59, 2, 3, 0]));
        Assert.True(Contains(MelodyStudioTools.ExportMidi(Tune("4/4", 0, ("C", 5, 2), ("G", 5, 2))), [0x00, 0xFF, 0x59, 2, 0, 0]));
        Assert.True(birthday.SameMusic(MelodyStudioTools.ImportMidiBytes(MelodyStudioTools.ExportMidi(birthday))));
    }

    [Fact]
    public void TheEditor_KeepsTheTimeOfTheSlot_DrawsItsBars_AndUndoesAChange() => Sta.Run(() =>
    {
        using var roll = new PianoRollControl();
        roll.LoadFromMelody(Waltz());
        Assert.Equal((new TimeSignature(3, 4), 1.0), (roll.TimeSignature, roll.Pickup));
        var back = roll.ExportToMelody(96);
        Assert.Equal((new TimeSignature(3, 4), 1.0), (back.TimeSignature, back.Pickup));
        // The pickup is bar 0; bar 1 starts where it ends, as on the sheet and in the clock.
        Assert.Equal([(0.0, 0), (1.0, 1), (4.0, 2), (7.0, 3), (10.0, 4)], roll.BarLines(0, 10).ToList());
        Assert.Equal((0, 3), roll.PositionOf(0.5));
        Assert.Equal((1, 1), roll.PositionOf(1));
        Assert.Equal((2, 2), roll.PositionOf(5.2));

        roll.SetTime(new TimeSignature(6, 8), 0.5);
        Assert.Equal((new TimeSignature(6, 8), 0.5), (roll.TimeSignature, roll.Pickup));
        Assert.Equal([(0.0, 0), (0.5, 1), (3.5, 2)], roll.BarLines(0, 4).ToList());
        // A pickup as long as a bar is no pickup; every change is one step to undo.
        roll.SetTime(new TimeSignature(2, 4), 2);
        Assert.Equal(0.0, roll.Pickup);
        roll.Undo();
        Assert.Equal((new TimeSignature(6, 8), 0.5), (roll.TimeSignature, roll.Pickup));
        roll.Undo();
        Assert.Equal((new TimeSignature(3, 4), 1.0), (roll.TimeSignature, roll.Pickup));

        // 4/4 without a pickup keeps a bar every four beats, as before.
        roll.LoadFromMelody(new Melody { Bpm = 120, Notes = [new Note("C", 5, 8)] });
        Assert.Equal([(0.0, 1), (4.0, 2), (8.0, 3)], roll.BarLines(0, 8).ToList());
        Assert.Equal((2, 2), roll.PositionOf(5));
    });

    [Fact]
    public void TheClick_AccentsTheFirstBeatOfEachBar_AfterThePickup()
    {
        var waltz = new PhraseSource(new byte[8820], 120, 0, null, false, true, barBeats: 3, pickup: 1);
        Assert.Equal([false, true, false, false, true, false, false, true], Enumerable.Range(0, 8).Select(waltz.IsDownbeat));
        var common = new PhraseSource(new byte[8820], 120, 0, null, false, true);
        Assert.Equal([true, false, false, false, true], Enumerable.Range(0, 5).Select(common.IsDownbeat));
    }

    [Fact]
    public void TheSheetWindow_SetsTheTimeAndThePickup_OfTheSlot_AndRedrawsTheBars() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        using (var dialog = form.BuildSheetMusicDialog(Waltz(), "Waltz M1"))
        {
            dialog.StartPosition = FormStartPosition.Manual;
            dialog.Location = new Point(-32000, -32000);
            dialog.ShowInTaskbar = false;
            dialog.Show();
            Application.DoEvents();
            var bar = dialog.Controls.OfType<Panel>().Single(panel => panel.Controls.OfType<ComboBox>().Any());
            var time = bar.Controls.OfType<ComboBox>().Single();
            var pickup = bar.Controls.OfType<NumericUpDown>().Single();
            var names = bar.Controls.OfType<CheckBox>().Single();
            var view = dialog.Controls.OfType<Panel>().SelectMany(panel => panel.Controls.OfType<SheetMusicView>()).Single();
            Assert.True(names.Right < time.Left && time.Right < pickup.Left);
            Assert.All(bar.Controls.OfType<DarkButton>().Where(button => button.Left > names.Right),
                button => Assert.True(button.Left > pickup.Right, button.Text));
            Assert.Equal(("3/4", 1m, 2.75m), (time.SelectedItem, pickup.Value, pickup.Maximum));
            Assert.Equal(new TimeSignature(3, 4), view.Arrangement!.Time.Signature);

            time.SelectedItem = "6/8";
            Assert.Equal((new TimeSignature(6, 8), 960), (view.Arrangement!.Time.Signature, view.Arrangement.Time.PickupTicks));
            pickup.Value = 0;
            Assert.Equal(0, view.Arrangement!.Time.PickupTicks);
            time.SelectedItem = "4/4";
            Assert.Equal((TimeSignature.Common, 3.75m), (view.Arrangement!.Time.Signature, pickup.Maximum));
            dialog.Close();
        }

        // From Export → Sheet music… the window sets the bars of the slot being edited.
        using var slot = form.BuildSheetMusicDialog(form.ActiveSlotMelody, "M1", editsSlot: true);
        var slotTime = slot.Controls.OfType<Panel>().SelectMany(panel => panel.Controls.OfType<ComboBox>()).Single();
        slotTime.SelectedItem = "3/4";
        Assert.Equal(new TimeSignature(3, 4), form.ActiveSlotMelody.TimeSignature);
    });
}
