using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Windows.Forms;
using PrinterMelody.App;
using PrinterMelody.Core;

namespace PrinterMelody.Tests;

/// <summary>Each row of the melody library says what it holds: as a tip, to screen readers and to the search box.</summary>
public class PresetLibraryTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    private static MelodyPresets.Preset Preset(string name) => MelodyPresets.All.Single(p => p.Name == name);

    private static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, Hidden)!.GetValue(owner)!;

    [Fact]
    public void Details_GiveTheTimePickupTempoLengthRangeAndStatus()
    {
        string[] brahms = PresetBrowserControl.Details(Preset("✓ Brahms' Lullaby")).Split('\n');
        Assert.Equal(
        [
            "Brahms' Lullaby",
            string.Format(CultureInfo.CurrentCulture, "3/4 · pickup of 1 beat · 104 BPM · {0:0.0} s", 25 * 60 / 104.0),
            "27 notes · F5–D#6",
            "Checked note for note against a published transcription.",
        ], brahms);
        // 4/4 without a pickup, a half-beat upbeat, and a tune adapted for the buzzer.
        Assert.StartsWith("4/4 · 150 BPM · ", PresetBrowserControl.Details(Preset("✓ Startup Chime")).Split('\n')[1]);
        Assert.Contains(string.Format(CultureInfo.CurrentCulture, "6/8 · pickup of {0:0.#} beats · 100 BPM", 0.5),
            PresetBrowserControl.Details(Preset("✓ Greensleeves")));
        Assert.StartsWith("Adapted: ", PresetBrowserControl.Details(Preset("Windows XP Startup (ATT)")).Split('\n')[^1]);
    }

    [Fact]
    public void Details_SpeakItalian_WithDoReMi()
    {
        using var italian = Localizer.Scope(Localizer.Italian);
        using var names = NoteNaming.Scope(NoteNameStyle.Solfege);
        string[] brahms = PresetBrowserControl.Details(Preset("✓ Brahms' Lullaby")).Split('\n');
        Assert.StartsWith("3/4 · levare di 1 movimento · 104 BPM", brahms[1]);
        Assert.Equal("27 note · Fa5–Re#6", brahms[2]);
        Assert.Equal("Verificata nota per nota su una trascrizione pubblicata.", brahms[3]);
    }

    [Fact]
    public void LibraryRows_AreNamedListItems_ForScreenReaders() => Sta.Run(() =>
    {
        using var browser = new PresetBrowserControl { Size = new Size(240, 600) };
        browser.CreateControl();
        var list = Field<Control>(browser, "_list");
        var library = list.AccessibilityObject;
        Assert.Equal(AccessibleRole.List, library.Role);
        Assert.Equal(MelodyPresets.All.Length, library.GetChildCount());

        var first = library.GetChild(0)!;
        Assert.Equal((AccessibleRole.ListItem, "Startup Chime", "Load slot"), (first.Role, first.Name, first.DefaultAction));
        Assert.StartsWith("4/4 · 150 BPM · ", first.Description);
        Assert.False(first.State.HasFlag(AccessibleStates.Selected));

        // Selecting a row through accessibility makes it the current one, as a click does.
        first.Select(AccessibleSelection.TakeSelection);
        Assert.True(library.GetChild(0)!.State.HasFlag(AccessibleStates.Selected));
        Assert.Equal("Startup Chime", library.GetSelected()!.Name);
        Assert.Equal("Print Complete", first.Navigate(AccessibleNavigation.Next)!.Name);

        // The last row lies below the visible rows until it is selected, which scrolls it into view.
        int last = MelodyPresets.All.Length - 1;
        Assert.True(library.GetChild(last)!.State.HasFlag(AccessibleStates.Offscreen));
        library.GetChild(last)!.Select(AccessibleSelection.TakeSelection);
        Assert.False(library.GetChild(last)!.State.HasFlag(AccessibleStates.Offscreen));
        Assert.True(library.GetChild(last)!.State.HasFlag(AccessibleStates.Selected));
    });

    [Fact]
    public void EveryCheckedPreset_PassesTheBuzzerCheck_WithoutAWarning()
    {
        // The install review runs the same check: a checked preset installs without a warning, in particular with most
        // of its notes in the buzzer's loudest octave.
        var warned = MelodyPresets.All
            .Where(preset => preset.Name.StartsWith('✓'))
            .Select(preset => (preset.Name, Findings: MelodyCheck.Analyze(MelodyPresets.ToMelody(preset))
                .Where(finding => finding.Level != FindingLevel.Info).Select(finding => finding.Text).ToList()))
            .Where(result => result.Findings.Count > 0)
            .Select(result => $"{result.Name}: {string.Join("; ", result.Findings)}");
        Assert.Empty(warned);
    }

    [Fact]
    public void Search_AlsoFindsTheTunesOfATimeSignature() => Sta.Run(() =>
    {
        using var browser = new PresetBrowserControl();
        Field<TextBox>(browser, "_search").Text = "6/8";
        var shown = Field<List<MelodyPresets.Preset>>(Field<Control>(browser, "_list"), "_items");
        Assert.Equal(["✓ Silent Night", "✓ Greensleeves", "✓ Funiculi Funicula", "✓ Game of Thrones", "✓ Pirates of the Caribbean"], shown.Select(p => p.Name));
        Field<TextBox>(browser, "_search").Text = "brahms";
        Assert.Equal(["✓ Brahms' Lullaby"], Field<List<MelodyPresets.Preset>>(Field<Control>(browser, "_list"), "_items").Select(p => p.Name));
    });
}
