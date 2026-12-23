using System.Reflection;
using System.Text.Json;
using System.Windows.Forms;
using PrinterMelody.App;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.Tests;

/// <summary>Install history: what the printer held after each successful install, kept on this PC.</summary>
public class InstallHistoryTests : IDisposable
{
    private const string Script = "#!/bin/sh\nmode1_sequence()\n{\n    echo one\n}\n" +
        "mode2_sequence()\n{\n    echo two\n}\nmode3_sequence()\n{\n    echo three\n}\n";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "printmelody-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); }
        catch (DirectoryNotFoundException) { }
        catch (IOException) { }
    }

    private static Melody Tune(params string[] notes) => new()
    {
        Bpm = 132,
        Notes = notes.Select(n => new Note(n[..^1], n[^1] - '0', 0.5)).ToList(),
    };

    private static InstallRecord Record(DateTimeOffset when, string first) => new(when, "sparkx-i7 (192.168.1.50)", [1],
    [
        new InstalledSound(1, InstalledKind.Exact, Tune(first, "E5")),
        new InstalledSound(2, InstalledKind.Stock, null),
        new InstalledSound(3, InstalledKind.Exact, Tune("A5"), new QuietHours(22, 7)),
    ]);

    [Fact]
    public void History_KeepsTheNewestInstallsFirst_AndOnlyTheLastOnes()
    {
        var history = new InstallHistory(_folder, keep: 3);
        var start = new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.FromHours(1));
        string[] firsts = ["C5", "D5", "E5", "F5", "G5"];
        for (int i = 0; i < firsts.Length; i++) history.Add(Record(start.AddMinutes(i), firsts[i]));

        var records = history.Load();
        Assert.Equal(["G5", "F5", "E5"], records.Select(r => r.Sounds[0].Melody!.Notes[0].Name + r.Sounds[0].Melody!.Notes[0].Octave));
        Assert.Equal(3, Directory.GetFiles(_folder).Length);
        Assert.Equal(start.AddMinutes(4), records[0].When);
        Assert.Equal(new QuietHours(22, 7), records[0].Sounds[2].Quiet);
        Assert.Equal(InstalledKind.Stock, records[0].Sounds[1].Kind);
        Assert.True(records[0].HasMelodies);
    }

    [Fact]
    public void History_SkipsDamagedFiles_AndAMissingFolderIsEmpty()
    {
        Assert.Empty(new InstallHistory(Path.Combine(_folder, "never-created")).Load());

        var history = new InstallHistory(_folder);
        history.Add(Record(DateTimeOffset.Now, "C5"));
        File.WriteAllText(Path.Combine(_folder, "install-29990101-000000-000-broken.json"), "{");
        var impossible = Record(DateTimeOffset.Now, "C5") with { Sounds = [new InstalledSound(1, InstalledKind.Exact, new Melody { Bpm = 999, Notes = [new Note("C", 5, 1)] }), new InstalledSound(2, InstalledKind.Stock, null), new InstalledSound(3, InstalledKind.Stock, null)] };
        File.WriteAllText(Path.Combine(_folder, "install-29990101-000000-000-badtune.json"), JsonSerializer.Serialize(impossible));
        File.WriteAllText(Path.Combine(_folder, "install-29990101-000000-000-twoslots.json"),
            JsonSerializer.Serialize(Record(DateTimeOffset.Now, "C5") with { Sounds = [new InstalledSound(1, InstalledKind.Stock, null)] }));

        var record = Assert.Single(history.Load());
        Assert.Equal("C", record.Sounds[0].Melody!.Notes[0].Name);
    }

    /// <summary>A printer whose script lives in memory and is replaced by a successful install.</summary>
    private sealed class Printer : IPrinterShell
    {
        public string Script { get; private set; } = InstallHistoryTests.Script;
        private string _staged = "";

        public CommandResult Execute(string command)
        {
            if (command == $"cat {PrinterClient.ScriptPath}") return new(0, Script, "");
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
    public void Install_ReportsWhatThePrinterHoldsAfterwards()
    {
        var printer = new Printer();
        int[]? written = null;
        InstalledSound[]? after = null;
        var start = Tune("C5", "G5");
        var alert = Tune("A5", "A5");
        var job = PrinterJob.Install([start, new Melody(), alert], installed: (modes, sounds) => (written, after) = (modes, sounds));

        job.Execute(new PrinterClient(() => printer));

        Assert.Equal([1, 3], written!);
        Assert.Equal(ScriptGenerator.ReadInstalled(printer.Script).Select(s => s.Kind), after!.Select(s => s.Kind));
        Assert.True(start.SameMusic(after![0].Melody!));
        Assert.Equal(InstalledKind.Stock, after[1].Kind);
        Assert.True(alert.SameMusic(after[2].Melody!));
    }

    private static T Field<T>(MainForm form, string name) =>
        (T)typeof(MainForm).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;

    private static void Click(Control button) =>
        typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, [EventArgs.Empty]);

    [Fact]
    public void Studio_RecordsInstalls_AndBringsAnEarlierSetBack() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        // The offline view keeps no history of its own; a successful install with one is recorded.
        Assert.Null(form.History);
        form.RecordInstall([1], Record(DateTimeOffset.Now, "C5").Sounds);
        form.History = new InstallHistory(_folder);
        form.RecordInstall([1, 3], Record(DateTimeOffset.Now, "D5").Sounds);
        Thread.Sleep(20); // Two installs are seconds apart; the history orders them by time.
        form.RecordInstall([1], Record(DateTimeOffset.Now, "F5").Sounds);
        var records = form.History.Load();
        Assert.Equal(2, records.Count);

        using (var dialog = form.BuildHistoryDialog(records))
        {
            var list = dialog.Controls.OfType<ListBox>().Single();
            Assert.Equal(2, list.Items.Count);
            Assert.Equal(0, list.SelectedIndex);
            Assert.Contains(records[0].Sounds[2].Describe(), dialog.Controls.OfType<Label>().Select(label => label.Text));

            Click(dialog.Controls.OfType<DarkButton>().Single(button => button.Text == "Use as A references"));
            Assert.Equal(DialogResult.OK, dialog.DialogResult);
            var session = Field<StudioSession>(form, "_session");
            Assert.True(records[0].Sounds[0].Melody!.SameMusic(session.References[0]!));
            Assert.Null(session.References[1]);
            Assert.StartsWith("The sounds installed on ", Field<Label>(form, "_statusLeft").Text);
        }

        using (var dialog = form.BuildHistoryDialog(records))
        {
            var list = dialog.Controls.OfType<ListBox>().Single();
            list.SelectedIndex = 1;
            var load = dialog.Controls.OfType<DarkButton>().Single(button => button.Text.StartsWith("Load into ", StringComparison.Ordinal));
            Assert.True(load.Enabled);
            Click(load);
            var roll = Field<PianoRollControl>(form, "_pianoRoll");
            Assert.Equal(["D5", "E5"], roll.ExportToMelody(132).Notes.Select(n => n.Name + n.Octave));
            Assert.StartsWith("Loaded the sound installed on ", Field<Label>(form, "_statusLeft").Text);
        }

        using (var empty = form.BuildHistoryDialog([]))
        {
            Assert.All(empty.Controls.OfType<DarkButton>().Where(b => b.Text != "Close"), button => Assert.False(button.Enabled));
            Assert.Contains(F("No installs yet. Each successful install from this PC is kept here, the last {0}.", InstallHistory.DefaultKeep),
                empty.Controls.OfType<Label>().Select(label => label.Text));
        }
    });

    [Fact]
    public void Studio_SaysSo_WhenTheHistoryCannotBeWritten() => Sta.Run(() =>
    {
        Directory.CreateDirectory(_folder);
        string blocker = Path.Combine(_folder, "not-a-folder");
        File.WriteAllText(blocker, "");
        using var form = new MainForm(offline: true) { History = new InstallHistory(Path.Combine(blocker, "history")) };
        form.RecordInstall([1], Record(DateTimeOffset.Now, "C5").Sounds);
        Assert.StartsWith("Installed, but the install history could not be saved: ", Field<Label>(form, "_statusLeft").Text);
    });
}
