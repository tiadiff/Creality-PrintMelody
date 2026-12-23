using System.Reflection;
using System.Windows.Forms;
using PrinterMelody.App;
using PrinterMelody.Core;

namespace PrinterMelody.Tests;

/// <summary>Do Re Mi or C D E: only the interface changes, never what is written to files or the printer.</summary>
public class NoteNamingTests
{
    private static T Field<T>(MainForm form, string name) =>
        (T)typeof(MainForm).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;

    [Fact]
    public void AutoFollowsTheLanguage_AndAChoiceOverridesIt()
    {
        using var naming = NoteNaming.Scope(NoteNameStyle.Auto);
        Assert.Equal("C4", NoteNaming.Of(60));
        Assert.Equal("F#5–C7", NoteNaming.Range(78, 96));
        using (Localizer.Scope(Localizer.Italian))
        {
            Assert.True(NoteNaming.Solfege);
            Assert.Equal(["Do4", "Do#4", "Re4", "Mi4", "Fa#5", "Sol#5", "La#6", "Si6", "Do7"],
                new[] { 60, 61, 62, 64, 78, 80, 94, 95, 96 }.Select(NoteNaming.Of));
            NoteNaming.Use(NoteNameStyle.Letters);
            Assert.Equal("G#5", NoteNaming.Of(80));
        }
        NoteNaming.Use(NoteNameStyle.Solfege);
        Assert.Equal("Sol", NoteNaming.Pitch(7));
        Assert.Equal("Si", NoteNaming.Pitch(-1));
    }

    [Fact]
    public void AChoiceInsideATestScope_StaysThere()
    {
        using (NoteNaming.Scope(NoteNameStyle.Auto))
        {
            NoteNaming.Use(NoteNameStyle.Solfege);
            Assert.Equal("Do4", NoteNaming.Of(60));
        }
        Assert.Equal(NoteNameStyle.Auto, NoteNaming.Style);
        Assert.Equal("C4", NoteNaming.Of(60));
    }

    [Theory]
    [InlineData("Auto", null)]
    [InlineData("Letters", "letters")]
    [InlineData("Solfege", "solfege")]
    public void ThePreference_IsStoredAndReadBack(string name, string? stored)
    {
        var style = Enum.Parse<NoteNameStyle>(name);
        Assert.Equal(stored, NoteNaming.Store(style));
        Assert.Equal(style, NoteNaming.Parse(stored));
    }

    [Fact]
    public void ReportsUseTheChosenNames_ButScoresAndExportsKeepLetters()
    {
        using var naming = NoteNaming.Scope(NoteNameStyle.Solfege);
        var take = new LiveTake(120);
        take.Press(48, 2.0);
        take.Release(48, 2.5);
        var placed = take.Place(0.25);
        Assert.Contains("Do4–Do7", placed.Report);
        Assert.Equal("C", placed.Melody!.Notes[0].Name);
        Assert.Contains("\"Name\": \"C\"", placed.Melody.ToJson());
        Assert.DoesNotContain("Do", placed.Melody.ToJson());
        string rtttl = MelodyStudioTools.ToRtttl(placed.Melody, "scala", out _);
        Assert.DoesNotContain("do", rtttl.Split(':')[2]);
        Assert.Contains("c", rtttl.Split(':')[2]);
        Assert.DoesNotContain("Do", AbcNotation.Export(placed.Melody, "Scala").Split("K:")[1]);
    }

    [Fact]
    public void TheStudio_OffersBothNamings_AndRelabelsKeyboardAndRootAtOnce() => Sta.Run(() =>
    {
        using var italian = Localizer.Scope(Localizer.Italian);
        using var naming = NoteNaming.Scope(NoteNameStyle.Auto);
        using var form = new MainForm(offline: true);
        var root = Field<ComboBox>(form, "_scaleRoot");
        var session = Field<StudioSession>(form, "_session");
        Assert.Equal("Do", root.Items[0]);
        string[] Items() => form.BuildHelpMenu().Items.OfType<ToolStripMenuItem>().Select(item => item.Text ?? "").ToArray();
        Assert.Contains("✓  Nomi delle note · Do Re Mi", Items());
        Assert.Contains("Nomi delle note · C D E", Items());

        root.SelectedIndex = 7;
        form.ChooseNoteNames(NoteNameStyle.Letters);
        Assert.Equal("letters", session.NoteNames);
        Assert.Equal(["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"], root.Items.Cast<string>());
        Assert.Equal(7, root.SelectedIndex);
        Assert.Contains("✓  Nomi delle note · C D E", Items());
        Assert.Equal("C4", new PianoRollControl.RollNote { Midi = 60 }.Label);

        // Back to the language's own names: no preference is stored, so a language change still brings its names.
        form.ChooseNoteNames(NoteNameStyle.Solfege);
        Assert.Null(session.NoteNames);
        Assert.Equal("Sol", root.Items[7]);
        Assert.Equal("Do4", new PianoRollControl.RollNote { Midi = 60 }.Label);
    });
}
