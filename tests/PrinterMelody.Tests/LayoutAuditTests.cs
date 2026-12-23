using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using PrinterMelody.App;
using PrinterMelody.Core;

namespace PrinterMelody.Tests;

/// <summary>
/// The geometry of every dialog of the studio, in English and in Italian: each visible control lies inside its
/// container, no two neighbours overlap, and every text fits its button, label or list.
/// </summary>
public class LayoutAuditTests
{
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    private const int ShowNoActivate = 4;

    /// <summary>Off screen and without taking the keyboard, so every control reports its own visibility.</summary>
    private static void ShowQuietly(Form dialog)
    {
        dialog.StartPosition = FormStartPosition.Manual;
        dialog.Location = new Point(-32000, -32000);
        dialog.ShowInTaskbar = false;
        ShowWindow(dialog.Handle, ShowNoActivate);
        Application.DoEvents();
    }

    private static string Describe(Control control)
    {
        string text = control.Text.ReplaceLineEndings(" ");
        if (text.Length > 36) text = text[..36] + "…";
        return $"{control.GetType().Name} '{text}' {control.Bounds}";
    }

    /// <summary>Text that does not fit its control, or null.</summary>
    private static string? Clipped(Control control)
    {
        const TextFormatFlags line = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        switch (control)
        {
            case DarkButton { SlotMusic: null } button when button.Text.Length > 0:
                int needed = TextRenderer.MeasureText(button.Text, button.Font, Size.Empty, line).Width + 6;
                return needed > button.Width ? $"{needed} > {button.Width} wide" : null;
            case Label { AutoSize: false } label when label.Text.Length > 0:
                int height = TextRenderer.MeasureText(label.Text, label.Font, new Size(label.Width, int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
                return height > label.Height ? $"{height} > {label.Height} high" : null;
            case ComboBox combo:
                foreach (var item in combo.Items)
                {
                    // The text and the drop-down arrow.
                    int width = TextRenderer.MeasureText(item?.ToString() ?? "", combo.Font, Size.Empty, line).Width + 22;
                    if (width > combo.Width) return $"item '{item}' {width} > {combo.Width} wide";
                }
                return null;
            default:
                return null;
        }
    }

    internal static List<string> Audit(Control parent)
    {
        var problems = new List<string>();
        var area = new Rectangle(Point.Empty, parent.ClientSize);
        var visible = parent.Controls.Cast<Control>().Where(c => c.Visible && c.Width > 0 && c.Height > 0).ToList();
        bool scrolls = parent is ScrollableControl { AutoScroll: true };
        foreach (var control in visible)
        {
            if (!scrolls && !area.Contains(control.Bounds))
                problems.Add($"outside {parent.GetType().Name} {parent.ClientSize}: {Describe(control)}");
            if (Clipped(control) is { } clipped)
                problems.Add($"clipped: {Describe(control)} needs {clipped}");
        }
        for (int i = 0; i < visible.Count; i++)
        {
            for (int j = i + 1; j < visible.Count; j++)
            {
                if (visible[i].Bounds.IntersectsWith(visible[j].Bounds))
                    problems.Add($"overlap: {Describe(visible[i])} × {Describe(visible[j])}");
            }
        }
        foreach (var control in visible)
        {
            if (control is not (TextBoxBase or ComboBox or NumericUpDown or ListBox or DarkButton) && control.Controls.Count > 0)
                problems.AddRange(Audit(control));
        }
        return problems;
    }

    [Theory]
    [InlineData(Localizer.English)]
    [InlineData(Localizer.Italian)]
    public void EveryDialog_KeepsItsControlsInside_WithoutOverlapsOrClippedText(string language) => Sta.Run(() =>
    {
        using var scope = Localizer.Scope(language);
        using var form = new MainForm(offline: true);
        var problems = new List<string>();
        foreach (var (name, build) in Dialogs(form))
        {
            using var dialog = build();
            ShowQuietly(dialog);
            problems.AddRange(Audit(dialog).Select(problem => $"{name}: {problem}"));
        }
        Assert.True(problems.Count == 0, $"{problems.Count} problem(s) in {language}:\n" + string.Join("\n", problems));
    });

    /// <summary>
    /// Fields, lists and buttons that a screen reader could only read as a symbol or not at all: an input without an
    /// accessible name, or a button whose text has no word, such as ⋯, ? or ×2.
    /// </summary>
    internal static List<string> Unnamed(Control parent)
    {
        var problems = new List<string>();
        foreach (Control control in parent.Controls)
        {
            bool input = control is TextBoxBase or ComboBox or NumericUpDown or TrackBar;
            bool symbols = control is ButtonBase or DarkButton && !Theme.HasWord(control.Text);
            if ((input || symbols) && string.IsNullOrWhiteSpace(control.AccessibleName))
                problems.Add($"no accessible name: {Describe(control)} in {parent.GetType().Name}");
            if (control is not (NumericUpDown or ComboBox)) problems.AddRange(Unnamed(control));
        }
        return problems;
    }

    [Theory]
    [InlineData(Localizer.English)]
    [InlineData(Localizer.Italian)]
    public void EveryFieldAndSymbolButton_HasANameForScreenReaders(string language) => Sta.Run(() =>
    {
        using var scope = Localizer.Scope(language);
        using var form = new MainForm(offline: true);
        var problems = Unnamed(form).Select(problem => $"studio: {problem}").ToList();
        foreach (var (name, build) in Dialogs(form))
        {
            using var dialog = build();
            problems.AddRange(Unnamed(dialog).Select(problem => $"{name}: {problem}"));
        }
        Assert.True(problems.Count == 0, $"{problems.Count} problem(s) in {language}:\n" + string.Join("\n", problems));
    });

    [Fact]
    public void ASymbolButton_TakesItsNameFromItsTip_AndEveryTipDescribesItsButton() => Sta.Run(() =>
    {
        using var tips = new ToolTip();
        using var more = Theme.CreateButton("⋯", (_, _) => { }, 32, 30, "More printer actions", tips);
        using var down = Theme.CreateButton("−1", (_, _) => { }, 34, 28, "Semitone down · hover to preview", tips);
        using var listen = Theme.CreateButton("Listen", (_, _) => { }, 56, 28, "Play the selected phrase · Ctrl+Space", tips);
        Assert.Equal(("More printer actions", "More printer actions"), (more.AccessibleName, more.AccessibleDescription));
        Assert.Equal("Semitone down", down.AccessibleName);
        // A button with words keeps them as its name; its tip still tells what it does.
        Assert.Null(listen.AccessibleName);
        Assert.Equal("Play the selected phrase · Ctrl+Space", listen.AccessibleDescription);
    });

    /// <summary>Every dialog of the studio, filled with the data a user would see in it.</summary>
    private static (string Name, Func<Form> Build)[] Dialogs(MainForm form)
    {
        var tune = GcodeTones.Import("M300 S440 P200\nM300 S523 P200").Melody;
        var installed = ScriptGenerator.ReadInstalled("#!/bin/sh\nmode1_sequence()\n{\n    echo one\n}\n");
        var record = new InstallRecord(DateTimeOffset.Now, "sparkx-i7 (192.168.1.50)", [1, 2],
        [
            new InstalledSound(1, InstalledKind.Exact, tune, new QuietHours(22, 7)),
            new InstalledSound(2, InstalledKind.Stock, null),
            new InstalledSound(3, InstalledKind.Missing, null),
        ]);
        var silence = BuzzerCalibration.Analyze(new float[44100 * 12], 44100, CalibrationPlan.Default);
        var birthday = MelodyPresets.ToMelody(MelodyPresets.All.Single(preset => preset.Name == "✓ Happy Birthday"));
        var midi = MelodyStudioTools.ReadMidi(MelodyStudioTools.ExportMidi(birthday));
        var dialogs = new (string Name, Func<Form> Build)[]
        {
            ("installed sounds", () => form.BuildInstalledDialog(installed)),
            ("G-code export", () => form.BuildGcodeDialog(tune)),
            ("G-code import", () => form.BuildGcodeImportDialog("M300 S440 P200", _ => { }, out _)),
            ("ABC export", () => form.BuildAbcDialog(tune)),
            ("ABC import", () => form.BuildAbcImportDialog("X:1\nT:Scala\nK:G\nGABc|").Dialog),
            ("hum", () => form.BuildHumDialog(() => throw new InvalidOperationException("No recording in this test."))),
            ("quiet hours", form.BuildQuietHoursDialog),
            ("empty install history", () => form.BuildHistoryDialog([])),
            ("install history", () => form.BuildHistoryDialog([record])),
            ("what's new", form.BuildWhatsNewDialog),
            ("live recording", () => form.BuildLiveDialog(new SilentLiveSound())),
            ("calibration", () => form.BuildCalibrationDialog(silence)),
            ("MIDI import", () => new MidiImportDialog(midi, "Happy Birthday.mid", _ => { }, () => { })),
            ("WAV transcription", () => WavImportTests.Example(form)),
            ("WAV saved score", () => WavScoreTests.Example(form)),
            ("MusicXML import", () => MusicXmlTests.Example(form)),
            ("sheet music", () => SheetMusicTests.Example(form)),
        };
        return dialogs;
    }
}
