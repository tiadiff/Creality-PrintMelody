using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using PrinterMelody.App;
using PrinterMelody.Core;

namespace PrinterMelody.Tests;

/// <summary>The Italian catalogue covers every text of the studio, keeps every value placeholder and is complete.</summary>
public class LocalizationTests
{
    private static readonly Regex Literal = new(@"(\$@|@\$|\$|@)?""((?:[^""\\\n]|\\.)*)""");
    private static readonly Regex Hole = new(@"\{[^{}]*\}");
    private static readonly Regex KeyCall = new(@"\b(?:T|F)\(\s*""((?:[^""\\\n]|\\.)*)""");
    private static readonly Regex StepCall = new(@"Run\(shell, ""((?:[^""\\\n]|\\.)*)""");
    private static readonly Regex SearchTags = new(@"yield return new\((?:[^""]|""(?:[^""\\]|\\.)*"")*?,\s*(""(?:[^""\\]|\\.)*"")");
    private static readonly Regex Placeholder = new(@"\{\d+(?:[:,][^{}]*)?\}");

    // Names of products, keys and units read the same in every language.
    private static readonly HashSet<string> Technical =
    [
        "Ctrl", "Alt", "Shift", "BPM", "MIDI", "WAV", "RTTTL", "SSH", "Moonraker", "PrintMelody", "SparkX", "SPARKX",
        "Creality", "Hz", "dB", "SHA256", "Piezo", "Buzzer", "Klipper", "GitHub", "IPv4", "LAN", "DPAPI",
    ];

    // Shell code, data and formats: only their T()/F() keys are checked.
    private static readonly HashSet<string> KeysOnly =
    [
        "PrinterClient.cs", "ScriptGenerator.cs", "MelodyPresets.cs", "MelodyLibrary.cs", "OperationLog.cs",
        "UpdateChecker.cs", "Localizer.cs", "Program.cs", "GcodeTones.cs", "AbcNotation.cs", "NoteNaming.cs", "MusicXml.cs",
        "ScoreLayout.cs", "PdfPages.cs", "PdfCanvas.cs", "TimeSignature.cs",
    ];

    // Literals that are never shown as prose: file and folder names, fonts, formats, patterns, brand and log fields.
    private static readonly HashSet<string> NotUiText =
    [
        "SparkXMelodyStudio", "State", "Print", "English", "Italiano", "Creality SparkX Melody Studio  •  ",
        "Demo:d=4,o=5,b=150:8c,8e,8g,8b,c6.", "; Arpeggio\nM300 S523 P150\nM300 S659 P150\nM300 S784 P150\nM300 S1047 P400", "Melodies",
        "X:1\nT:Ode to Joy\nM:4/4\nL:1/4\nQ:1/4=120\nK:D\nFFGA|AGFE|DDEF|F>EE2|]", "Resources", "SPARKX   /   STUDIO", "Segoe UI", "Segoe UI Symbol", "Consolas",
        @"^[^:\r\n]{0,40}:[^:]*\b[dob]\s*=\s*\d+[^:]*:\s*\S",
        @"^(?<dur>1|2|4|8|16|32)?(?<note>[a-gpA-GP]#?)(?<dot1>\.?)(?<oct>[3-8]?)(?<dot2>\.?)$",
        @"^ssh-rsa [A-Za-z0-9+/]+={0,3} [A-Za-z0-9@._-]{1,64}$",
        "MThd", "MTrk", ", tokens)}", "{title}:d={defaultDuration},o={defaultOctave},b={melody.Bpm}:{string.Join(",
        " (ATT)", "(ATT)", "A sound pack has three slots.", "Missing exponent.", "Missing modulus.", "Not an OpenSSH public key line.",
        "PRIVATE KEY", "SHA256:", "SSH key {Fingerprint}", "SparkXMelodyStudio/ssh-key/1", "{User} ({(UsesKey ? ",
    ];

    private static string SourceRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder != null && !File.Exists(Path.Combine(folder.FullName, "PrinterMelody.slnx"))) folder = folder.Parent;
        Assert.NotNull(folder);
        return Path.Combine(folder!.FullName, "src", "PrinterMelody.App");
    }

    private static string Unescape(string value)
    {
        var text = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] != '\\' || i + 1 >= value.Length)
            {
                text.Append(value[i]);
                continue;
            }
            char next = value[++i];
            switch (next)
            {
                case 'n': text.Append('\n'); break;
                case 't': text.Append('\t'); break;
                case 'r': text.Append('\r'); break;
                case '0': text.Append('\0'); break;
                case 'u':
                    text.Append((char)int.Parse(value.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                    i += 4;
                    break;
                case '"' or '\\' or '\'': text.Append(next); break;
                default: text.Append('\\').Append(next); break;
            }
        }
        return text.ToString();
    }

    private static bool IsUiText(string prefix, string value)
    {
        string textual = prefix.Contains('$') ? Hole.Replace(value, "") : value;
        string plain = prefix.Contains('@') ? textual : Unescape(textual);
        bool words = Regex.Matches(plain, "[A-Za-z]+").Any(m => m.Value.Length >= 3 && !Technical.Contains(m.Value));
        if (!words) return false;
        string trimmed = plain.Trim();
        bool singleToken = !trimmed.Contains(' ');
        return !(singleToken && (trimmed == trimmed.ToLowerInvariant() ||
            (Regex.IsMatch(trimmed, @"^[\w.\-/{}:]+$") && trimmed.Contains('.'))));
    }

    /// <summary>Every English text a user can see, read from the source the way a translator would.</summary>
    private static SortedSet<string> SourceTexts()
    {
        var texts = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string file in Directory.EnumerateFiles(SourceRoot(), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") ||
                file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")) continue;
            bool keysOnly = KeysOnly.Contains(Path.GetFileName(file));
            foreach (string line in File.ReadLines(file))
            {
                if (line.TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
                foreach (Match match in KeyCall.Matches(line)) texts.Add(Unescape(match.Groups[1].Value));
                foreach (Match match in StepCall.Matches(line)) texts.Add(Unescape(match.Groups[1].Value));
                if (keysOnly) continue;
                var tags = SearchTags.Matches(line).Select(m => (m.Groups[1].Index, End: m.Groups[1].Index + m.Groups[1].Length)).ToArray();
                foreach (Match match in Literal.Matches(line))
                {
                    if (tags.Any(t => match.Index >= t.Index && match.Index + match.Length <= t.End)) continue;
                    string prefix = match.Groups[1].Value, value = match.Groups[2].Value;
                    if (!IsUiText(prefix, value)) continue;
                    string full = prefix.Contains('@') ? value : Unescape(value);
                    if (!NotUiText.Contains(full)) texts.Add(full);
                }
            }
        }
        return texts;
    }

    [Fact]
    public void EveryTextOfTheStudio_HasAnItalianTranslation_AndNoneIsLeftOver()
    {
        var catalogue = Localizer.Strings(Localizer.Italian);
        var texts = SourceTexts();
        Assert.True(texts.Count > 600, $"Only {texts.Count} texts found: is the source scan broken?");
        // Listed in full, so one failing run names every text to fix.
        string[] untranslated = texts.Where(text => !catalogue.ContainsKey(text)).ToArray();
        string[] leftovers = catalogue.Keys.Where(key => !texts.Contains(key)).ToArray();
        Assert.Empty(untranslated);
        Assert.Empty(leftovers);
    }

    [Fact]
    public void ItalianCatalogue_KeepsEveryValue_AndTranslatesOnlyOnce()
    {
        var catalogue = Localizer.Strings(Localizer.Italian);
        var args = Enumerable.Range(0, 6).Select(i => (object)(i + 0.5)).ToArray();
        foreach (var (english, italian) in catalogue)
        {
            Assert.False(string.IsNullOrWhiteSpace(italian), english);
            Assert.Equal(Placeholder.Matches(english).Select(m => m.Value).Order(), Placeholder.Matches(italian).Select(m => m.Value).Order());
            Assert.Equal(english.Count(c => c == '\n'), italian.Count(c => c == '\n'));
            if (Placeholder.IsMatch(english)) _ = string.Format(CultureInfo.InvariantCulture, italian, args);
            // An Italian text must never be the key of another translation, so translating twice is harmless.
            Assert.True(!catalogue.TryGetValue(italian, out var again) || again == italian, italian);
        }
    }

    [Fact]
    public void Language_FollowsThePreferenceOrWindows_AndCanBeScopedForATest()
    {
        Assert.Equal("it", Localizer.Resolve(null, new CultureInfo("it-IT")));
        Assert.Equal("en", Localizer.Resolve(null, new CultureInfo("de-DE")));
        Assert.Equal("en", Localizer.Resolve("en", new CultureInfo("it-IT")));
        Assert.Equal("it", Localizer.Resolve("it", new CultureInfo("en-US")));
        Assert.Equal("en", Localizer.Resolve("fr", new CultureInfo("fr-FR")));

        Assert.Equal("Play", Localizer.T("Play"));
        using (Localizer.Scope(Localizer.Italian))
        {
            Assert.Equal("it", Localizer.Language);
            Assert.Equal("Riproduci", Localizer.T("Play"));
            Assert.Equal("Riproduci", Localizer.T(Localizer.T("Play")));
            Assert.Equal("Un testo senza traduzione", Localizer.T("Un testo senza traduzione"));
            Assert.Equal(string.Format(CultureInfo.CurrentCulture, "Volume {0:P0}", 0.5), Localizer.F("Volume {0:P0}", 0.5));
            Assert.Equal("Modalità 2 suonata sulla stampante.", PrinterJob.Test(2).Execute(new PrinterClient(() => new NullShell())));
        }
        Assert.Equal("en", Localizer.Language);
    }

    private sealed class NullShell : IPrinterShell
    {
        public CommandResult Execute(string command) => new(0, "", "");
        public void Dispose() { }
    }

    private static readonly Regex English = new(@"\b(the|and|your|with|from|this|that|for|not|are|into|only|when|before|after|will|can|has|have|you|its|been|was)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [Fact]
    public void ItalianStudio_ShowsNoEnglishSentences() => Sta.Run(() =>
    {
        using var italian = Localizer.Scope(Localizer.Italian);
        using var form = new MainForm(offline: true)
        {
            ShowQuietly = true, ShowInTaskbar = false, Opacity = 0,
            StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000), Size = new Size(1360, 790),
        };
        form.Show();
        Application.DoEvents();
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var tips = (ToolTip)typeof(MainForm).GetField("_tips", flags)!.GetValue(form)!;
        var texts = new List<string>();
        void Walk(Control control)
        {
            texts.Add(control.Text);
            texts.Add(control.AccessibleName ?? "");
            texts.Add(tips.GetToolTip(control) ?? "");
            if (control is TextBox box) texts.Add(box.PlaceholderText);
            if (control is ComboBox combo) texts.AddRange(combo.Items.Cast<object>().Select(item => item.ToString() ?? ""));
            foreach (Control child in control.Controls) Walk(child);
        }
        Walk(form);
        // The menu host releases the previous menu when it creates the next one: read each one at once.
        form.MidiDevices = () => ["Arturia MiniLab"];
        foreach (var build in new Func<ContextMenuStrip>[] { form.BuildHelpMenu, form.BuildDeviceMenu, form.BuildComposeMenu, form.BuildExportMenu })
            texts.AddRange(build().Items.OfType<ToolStripMenuItem>().Select(item => item.Text ?? ""));
        foreach (var step in form.BuildTour())
        {
            texts.Add(Localizer.T(step.Chapter));
            texts.Add(Localizer.T(step.Title));
            texts.Add(Localizer.T(step.Body));
            texts.AddRange(step.Tips.Select(Localizer.T));
            if (step.Task != null) texts.Add(Localizer.T(step.Task));
        }
        var commands = (System.Collections.IEnumerable)typeof(MainForm).GetMethod("Commands", flags)!.Invoke(form, null)!;
        texts.AddRange(commands.Cast<object>().Select(command => command.ToString() ?? ""));
        var installed = ScriptGenerator.ReadInstalled("#!/bin/sh\nmode1_sequence()\n{\n    echo one\n}\n");
        using (var dialog = form.BuildInstalledDialog(installed)) Walk(dialog);
        var tune = GcodeTones.Import("M300 S440 P200\nM300 S523 P200").Melody;
        using var gcodeExport = form.BuildGcodeDialog(tune);
        using var gcodeImport = form.BuildGcodeImportDialog("M300 S440 P200", _ => { }, out _);
        using var abcExport = form.BuildAbcDialog(tune);
        using var abcImport = form.BuildAbcImportDialog("X:1\nT:Scala\nK:G\nGABc|").Dialog;
        using var hum = form.BuildHumDialog(() => throw new InvalidOperationException("No recording in this test."));
        using var quietHours = form.BuildQuietHoursDialog();
        using var noHistory = form.BuildHistoryDialog([]);
        using var history = form.BuildHistoryDialog([new InstallRecord(DateTimeOffset.Now, "sparkx-i7 (192.168.1.50)", [1, 2],
        [
            new InstalledSound(1, InstalledKind.Exact, tune, new QuietHours(22, 7)),
            new InstalledSound(2, InstalledKind.Stock, null),
            new InstalledSound(3, InstalledKind.Missing, null),
        ])]);
        using var news = form.BuildWhatsNewDialog();
        using var live = form.BuildLiveDialog(new SilentLiveSound());
        using var wav = WavImportTests.Example(form);
        using var savedScore = WavScoreTests.Example(form);
        using var musicXml = MusicXmlTests.Example(form);
        using var sheet = SheetMusicTests.Example(form);
        Form[] formatDialogs = [gcodeExport, gcodeImport, abcExport, abcImport, hum, quietHours, noHistory, history, news, live, wav, savedScore, musicXml, sheet];
        foreach (var dialog in formatDialogs)
        {
            // G-code and ABC are machine and music text, not interface text.
            texts.Add(dialog.Text);
            foreach (Control control in dialog.Controls)
                if (control is not TextBox) Walk(control);
        }

        var english = texts.Where(t => !string.IsNullOrWhiteSpace(t) && English.IsMatch(t)).Distinct().ToList();
        Assert.Empty(english);

        // Longer Italian words must still fit the fixed-width buttons, without an ellipsis.
        var clipped = new List<string>();
        void Fits(Control control)
        {
            if (control is DarkButton { SlotMusic: null } button && button.Text.Length > 0)
            {
                int needed = TextRenderer.MeasureText(button.Text, button.Font, Size.Empty, TextFormatFlags.NoPrefix).Width + 6;
                if (needed > button.Width) clipped.Add($"{button.Text} ({needed} > {button.Width})");
            }
            foreach (Control child in control.Controls) Fits(child);
        }
        Fits(form);
        using (var dialog = form.BuildInstalledDialog(installed)) Fits(dialog);
        foreach (var dialog in formatDialogs)
        {
            Fits(dialog);
            foreach (Control control in dialog.Controls)
            {
                bool fits = control switch
                {
                    Label { AutoSize: true } or CheckBox { AutoSize: true } => control.Left + control.PreferredSize.Width <= dialog.ClientSize.Width - 8,
                    Label label => TextRenderer.MeasureText(label.Text, label.Font, new Size(label.Width, int.MaxValue),
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height <= label.Height,
                    _ => true,
                };
                if (!fits) clipped.Add(control.Text);
            }
        }
        Assert.True(clipped.Count == 0, "Clipped: " + string.Join(" | ", clipped));
        Assert.Contains("▶  Riproduci", texts);
        Assert.Contains("INIZIO · M1", texts);
        Assert.Contains("Cerca aggiornamenti", texts);
        Assert.True(texts.Count(t => t.Length > 0) > 150);
    });
}
