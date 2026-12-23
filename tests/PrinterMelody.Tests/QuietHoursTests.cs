using System.Reflection;
using System.Text.Json;
using System.Windows.Forms;
using PrinterMelody.App;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.Tests;

/// <summary>Quiet hours: the installed sounds read the printer's clock and stay silent at night; Test still plays them.</summary>
public class QuietHoursTests
{
    private const string Script = "#!/bin/sh\nmode1_sequence()\n{\n    echo one\n}\n" +
        "mode2_sequence()\n{\n    echo two\n}\nmode3_sequence()\n{\n    echo three\n}\n";

    private static Melody Tune(params string[] notes) => new()
    {
        Bpm = 132,
        Notes = notes.Select(n => n == "R" ? new Note("R", 0, 0.5) : new Note(n[..^1], n[^1] - '0', 0.5)).ToList(),
    };

    [Fact]
    public void Hours_SpanMidnight_WhenTheStartComesAfterTheEnd()
    {
        var night = new QuietHours(22, 7);
        Assert.All(new[] { 22, 23, 0, 3, 6 }, hour => Assert.True(night.Contains(hour), $"{hour} should be quiet"));
        Assert.All(new[] { 7, 12, 21 }, hour => Assert.False(night.Contains(hour), $"{hour} should play"));

        var nap = new QuietHours(13, 15);
        Assert.True(nap.Contains(13));
        Assert.True(nap.Contains(14));
        Assert.False(nap.Contains(15));
        Assert.False(nap.Contains(12));

        Assert.Equal("22:00–07:00", night.ToString());
        Assert.True(night.IsValid);
        Assert.False(new QuietHours(5, 5).IsValid);
        Assert.False(new QuietHours(-1, 3).IsValid);
        Assert.False(new QuietHours(3, 24).IsValid);
        Assert.Throws<InvalidDataException>(() => new QuietHours(8, 8).Validate());
    }

    [Theory]
    [InlineData("23:15", 14, 20, -9)] // A printer nine hours ahead.
    [InlineData("05:20", 14, 20, 9)]
    [InlineData("13:59", 14, 1, 0)] // A clock two minutes slow is the same hour.
    [InlineData("00:10", 23, 50, 0)] // Twenty minutes across midnight.
    [InlineData("08:00", 20, 0, 12)]
    [InlineData("20:00", 8, 0, 12)]
    [InlineData("10:00", 15, 30, 6)] // A half-hour zone rounds to a whole hour.
    [InlineData(" 13:00\n", 14, 0, 1)]
    public void ClockOffset_IsTheWholeHoursFromThePrintersClockToThePcs(string printer, int hour, int minute, int expected) =>
        Assert.Equal(expected, QuietHours.ClockOffset(printer, new DateTime(2026, 12, 22, hour, minute, 0)));

    [Theory]
    [InlineData("")]
    [InlineData("25:00")]
    [InlineData("12:60")]
    [InlineData("1200")]
    [InlineData("ab:cd")]
    [InlineData("-1:30")]
    public void ClockOffset_RefusesAClockItCannotRead(string printer)
    {
        var error = Assert.Throws<InvalidDataException>(() => QuietHours.ClockOffset(printer, DateTime.Now));
        Assert.Equal("The printer's clock could not be read, so the quiet hours were not installed.", error.Message);
    }

    [Fact]
    public void TheGuard_TravelsWithTheSound_AndIsReadBack()
    {
        var tune = Tune("C5", "E5", "R", "G5");
        var night = new QuietHours(22, 7);
        string script = ScriptGenerator.Patch(Script, tune, [1], night, clockOffset: -2);

        var sound = ScriptGenerator.ReadInstalled(script)[0];
        Assert.Equal(InstalledKind.Exact, sound.Kind);
        Assert.True(tune.SameMusic(sound.Melody!));
        Assert.Equal(night, sound.Quiet);
        Assert.EndsWith(" · " + F("silent {0}", night), sound.Describe());

        // Two hours behind the PC: 22 is added to the printer's hour, modulo 24, and 22–7 spans midnight.
        Assert.Contains("printmelody_hour=$(( (${printmelody_hour#0} + 22) % 24 ))", script);
        Assert.Contains("if [ \"$printmelody_hour\" -ge 22 ] || [ \"$printmelody_hour\" -lt 7 ]; then return 0; fi", script);
        Assert.Contains("if [ -z \"$PRINTMELODY_TEST\" ]; then", script);
        Assert.Contains(ScriptGenerator.QuietPrefix + "22 7 22", script);

        // Older versions read the first "# printmelody " line as the score: it still comes first.
        string body = script[script.IndexOf("mode1_sequence", StringComparison.Ordinal)..];
        string first = body.Split('\n').Select(l => l.Trim()).First(l => l.StartsWith(ScriptGenerator.MetadataPrefix, StringComparison.Ordinal));
        Assert.StartsWith(ScriptGenerator.MetadataPrefix + "1 132 ", first);

        // A daytime range needs both conditions; the other modes keep their own bodies.
        string nap = ScriptGenerator.Patch(Script, tune, [2], new QuietHours(13, 15), clockOffset: 1);
        Assert.Contains("if [ \"$printmelody_hour\" -ge 13 ] && [ \"$printmelody_hour\" -lt 15 ]; then return 0; fi", nap);
        Assert.Contains("+ 1) % 24 ))", nap);
        Assert.Null(ScriptGenerator.ReadInstalled(nap)[0].Quiet);
        Assert.Equal(new QuietHours(13, 15), ScriptGenerator.ReadInstalled(nap)[1].Quiet);
    }

    [Fact]
    public void WithoutQuietHours_TheBodyIsExactlyAsBefore_AndAnEditedGuardIsNotTrusted()
    {
        var tune = Tune("A4", "B4", "C5");
        Assert.Equal(ScriptGenerator.BuildBody(tune), ScriptGenerator.BuildBody(tune, null, 5));
        Assert.DoesNotContain("printmelody_hour", ScriptGenerator.Patch(Script, tune, [3]));
        Assert.Null(ScriptGenerator.ReadInstalled(ScriptGenerator.Patch(Script, tune, [3]))[2].Quiet);

        string edited = ScriptGenerator.Patch(Script, tune, [3], new QuietHours(22, 7), 0).Replace("-ge 22", "-ge 21");
        var sound = ScriptGenerator.ReadInstalled(edited)[2];
        Assert.Null(sound.Quiet);
        Assert.Equal(InstalledKind.Exact, sound.Kind);
        Assert.True(tune.SameMusic(sound.Melody!));

        // A comment with impossible hours is ignored as well.
        string impossible = ScriptGenerator.Patch(Script, tune, [3], new QuietHours(22, 7), 0)
            .Replace(ScriptGenerator.QuietPrefix + "22 7 0", ScriptGenerator.QuietPrefix + "22 22 0");
        Assert.Null(ScriptGenerator.ReadInstalled(impossible)[2].Quiet);
    }

    [Fact]
    public void AnOlderInstall_WithAGuard_IsStillRebuiltFromItsTimings()
    {
        // A sound whose score line was lost: the guard lines are skipped, the notes are rebuilt at 120 BPM.
        var tune = new Melody { Bpm = 120, Notes = [new Note("C", 5, 1), new Note("E", 5, 1)] };
        string script = ScriptGenerator.Patch(Script, tune, [1], new QuietHours(23, 6), 0);
        script = string.Join('\n', script.Split('\n').Where(l => !l.TrimStart().StartsWith(ScriptGenerator.MetadataPrefix + "1 ", StringComparison.Ordinal)));
        var sound = ScriptGenerator.ReadInstalled(script)[0];
        Assert.Equal(InstalledKind.Reconstructed, sound.Kind);
        Assert.Equal(new QuietHours(23, 6), sound.Quiet);
        Assert.Equal(2, sound.Melody!.Notes.Count(n => !n.IsRest));
    }

    /// <summary>A printer whose script and clock live in memory.</summary>
    private sealed class Printer(string script, string clock = "21:30") : IPrinterShell
    {
        public string Script { get; private set; } = script;
        public List<string> Commands { get; } = new();
        private string _staged = "";

        public CommandResult Execute(string command)
        {
            Commands.Add(command);
            if (command == $"cat {PrinterClient.ScriptPath}") return new(0, Script, "");
            if (command == "date +%H:%M") return new(0, clock + "\n", "");
            if (command.StartsWith("cp -p ", StringComparison.Ordinal) && command.Contains(" && : > ", StringComparison.Ordinal)) _staged = "";
            int start = command.IndexOf($"<<'{PrinterClient.Marker}'\n", StringComparison.Ordinal);
            if (command.StartsWith("cat >> ", StringComparison.Ordinal) && start > 0)
            {
                string block = command[(start + PrinterClient.Marker.Length + 5)..];
                block = block[..block.LastIndexOf($"\n{PrinterClient.Marker}", StringComparison.Ordinal)];
                _staged += (_staged.Length > 0 ? "\n" : "") + block;
            }
            if (command.StartsWith("mv -f ", StringComparison.Ordinal) && command.EndsWith(PrinterClient.ScriptPath, StringComparison.Ordinal))
                Script = _staged + "\n";
            return new(0, "", "");
        }

        public void Dispose() { }
    }

    [Fact]
    public void Installing_ReadsThePrintersClock_AndAppliesTheHoursToEveryPrintMelodySound()
    {
        var first = Tune("C5", "D5");
        var second = Tune("E5", "F5", "G5");
        // Slot 1 holds an earlier PrintMelody sound, slot 3 the stock sound.
        var printer = new Printer(ScriptGenerator.Patch(Script, first, [1]), clock: "21:30");
        var client = new PrinterClient(() => printer) { LocalNow = () => new DateTime(2026, 12, 22, 22, 31, 0) };
        var night = new QuietHours(22, 7);

        string done = client.InstallPack(new Dictionary<int, Melody> { [2] = second }, night);

        Assert.Contains("date +%H:%M", printer.Commands);
        Assert.EndsWith(F("Quiet hours {0}, printer clock {1}.", night, "21:30"), done);
        var sounds = ScriptGenerator.ReadInstalled(printer.Script);
        Assert.Equal(night, sounds[0].Quiet);
        Assert.True(first.SameMusic(sounds[0].Melody!));
        Assert.Equal(night, sounds[1].Quiet);
        Assert.True(second.SameMusic(sounds[1].Melody!));
        Assert.Equal(InstalledKind.Stock, sounds[2].Kind);
        Assert.Null(sounds[2].Quiet);
        // The printer is an hour behind this PC.
        Assert.Contains(ScriptGenerator.QuietPrefix + "22 7 1", printer.Script);

        // Turning them off removes them from every sound, and says so.
        done = client.InstallPack(new Dictionary<int, Melody> { [2] = second });
        Assert.EndsWith(T("Quiet hours removed."), done);
        Assert.DoesNotContain("printmelody_hour", printer.Script);
        Assert.True(first.SameMusic(ScriptGenerator.ReadInstalled(printer.Script)[0].Melody!));

        // Without quiet hours before or after, the clock is not read and other sounds are not rewritten.
        int reads = printer.Commands.Count(c => c == "date +%H:%M");
        string before = printer.Script;
        client.InstallPack(new Dictionary<int, Melody> { [3] = first });
        Assert.Equal(reads, printer.Commands.Count(c => c == "date +%H:%M"));
        Assert.Equal(before.Split("mode2_sequence")[0], printer.Script.Split("mode2_sequence")[0]);
    }

    [Fact]
    public void AClockThatCannotBeRead_StopsTheInstall_BeforeAnythingChanges()
    {
        var printer = new Printer(Script, clock: "Thu Jan  1 00:00:00 UTC 1970");
        var client = new PrinterClient(() => printer);
        var error = Assert.Throws<InvalidDataException>(() =>
            client.InstallPack(new Dictionary<int, Melody> { [1] = Tune("C5") }, new QuietHours(22, 7)));
        Assert.Equal(T("The printer's clock could not be read, so the quiet hours were not installed."), error.Message);
        Assert.Equal(Script, printer.Script);
        Assert.Equal([$"cat {PrinterClient.ScriptPath}", "date +%H:%M"], printer.Commands);

        Assert.Throws<InvalidDataException>(() =>
            client.InstallPack(new Dictionary<int, Melody> { [1] = Tune("C5") }, new QuietHours(4, 4)));
    }

    [Fact]
    public void TheReview_NamesTheQuietHours()
    {
        var slots = new[] { Tune("C5"), new Melody(), new Melody() };
        Assert.DoesNotContain(F("Quiet hours {0}: the PrintMelody sounds on the printer stay silent then. Test still plays them.", new QuietHours(22, 7)),
            PrinterJob.Install(slots).Review!);
        Assert.EndsWith(F("Quiet hours {0}: the PrintMelody sounds on the printer stay silent then. Test still plays them.", new QuietHours(22, 7)),
            PrinterJob.Install(slots, quiet: new QuietHours(22, 7)).Review!);
    }

    [Fact]
    public void TheSession_RemembersTheHours_AndDropsImpossibleOnes()
    {
        string folder = Path.Combine(Path.GetTempPath(), "printmelody-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "session.json");
            File.WriteAllText(path, JsonSerializer.Serialize(new StudioSession { Quiet = new QuietHours(23, 6) }));
            Assert.Equal(new QuietHours(23, 6), StudioSession.Read(path).Quiet);

            File.WriteAllText(path, JsonSerializer.Serialize(new StudioSession()).Replace("\"Quiet\":null", "\"Quiet\":{\"Start\":5,\"End\":5}"));
            Assert.Contains("\"Start\":5", File.ReadAllText(path));
            Assert.Null(StudioSession.Read(path).Quiet);

            // A session written before quiet hours existed has none.
            File.WriteAllText(path, JsonSerializer.Serialize(new StudioSession()).Replace(",\"Quiet\":null", ""));
            Assert.DoesNotContain("Quiet", File.ReadAllText(path));
            Assert.Null(StudioSession.Read(path).Quiet);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void Click(Control button) =>
        typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, [EventArgs.Empty]);

    [Fact]
    public void TheDialog_SavesTheHours_RefusesAnEmptyRange_AndTurnsThemOff() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        var session = (StudioSession)typeof(MainForm).GetField("_session", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
        Assert.Null(session.Quiet);

        using (var dialog = form.BuildQuietHoursDialog())
        {
            var enabled = dialog.Controls.OfType<CheckBox>().Single();
            var fields = dialog.Controls.OfType<NumericUpDown>().ToArray();
            Assert.False(enabled.Checked);
            Assert.All(fields, field => Assert.False(field.Enabled));
            Assert.Equal([22m, 7m], fields.Select(field => field.Value));

            enabled.Checked = true;
            Assert.All(fields, field => Assert.True(field.Enabled));
            fields[1].Value = 22;
            Click(dialog.Controls.OfType<DarkButton>().Single(button => button.Text == "Save"));
            Assert.Equal(DialogResult.None, dialog.DialogResult);
            Assert.Contains(dialog.Controls.OfType<Label>(), label => label.Text == "Quiet hours need a start and an end between 0 and 23 that differ.");
            Assert.Null(session.Quiet);

            fields[0].Value = 21;
            fields[1].Value = 8;
            Click(dialog.Controls.OfType<DarkButton>().Single(button => button.Text == "Save"));
            Assert.Equal(DialogResult.OK, dialog.DialogResult);
            Assert.Equal(new QuietHours(21, 8), session.Quiet);
        }

        // The ⋯ menu shows the hours in use; reopening starts from them, and unticking turns them off.
        Assert.Contains(form.BuildDeviceMenu().Items.Cast<ToolStripItem>(), item => item.Text == F("Quiet hours  ·  {0}…", new QuietHours(21, 8)));
        using (var dialog = form.BuildQuietHoursDialog())
        {
            var enabled = dialog.Controls.OfType<CheckBox>().Single();
            Assert.True(enabled.Checked);
            Assert.Equal([21m, 8m], dialog.Controls.OfType<NumericUpDown>().Select(field => field.Value));
            enabled.Checked = false;
            Click(dialog.Controls.OfType<DarkButton>().Single(button => button.Text == "Save"));
            Assert.Null(session.Quiet);
        }
        Assert.Contains(form.BuildDeviceMenu().Items.Cast<ToolStripItem>(), item => item.Text == "Quiet hours…");
    });
}
