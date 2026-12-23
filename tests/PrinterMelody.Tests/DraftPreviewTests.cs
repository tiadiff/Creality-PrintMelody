using System.Reflection;
using System.Windows.Forms;
using PrinterMelody.App;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.Tests;

/// <summary>Shift+click on Test: the draft plays on the printer from a temporary copy, and nothing is installed.</summary>
public class DraftPreviewTests
{
    private const string Script = "#!/bin/sh\nmode1_sequence()\n{\n    echo one\n}\n" +
        "mode2_sequence()\n{\n    echo two\n}\nmode3_sequence()\n{\n    echo three\n}\n";

    private sealed class Shell : IPrinterShell
    {
        public List<string> Commands { get; } = new();

        public CommandResult Execute(string command)
        {
            Commands.Add(command);
            return new CommandResult(0, command == $"cat {PrinterClient.ScriptPath}" ? Script : "", "");
        }

        public void Dispose() { }
    }

    private static Melody Draft() => new()
    {
        Bpm = 140,
        Notes = [new Note("C", 5, 0.5), new Note("E", 5, 0.5), new Note("R", 0, 0.25), new Note("G", 5, 1)],
    };

    [Fact]
    public void Preview_PlaysTheDraftFromATemporaryCopy_AndInstallsNothing()
    {
        var draft = Draft();
        var job = PrinterJob.Preview(draft, 2);
        Assert.Equal(PrinterOperation.Preview, job.Kind);
        Assert.Null(job.Review);
        Assert.False(job.ReadOnly);
        Assert.Equal(F("Playing the draft of slot {0} on the printer...", 2), job.Status);

        // What is played is the draft as it was when asked for, not later edits.
        draft.Notes.Clear();
        var shell = new Shell();
        string result = job.Execute(new PrinterClient(() => shell));

        Assert.Equal(F("Played the draft of slot {0} on the printer. Nothing was installed.", 2), result);
        string temp = shell.Commands.Single(c => c.StartsWith("sh " + PrinterClient.TestScriptPrefix, StringComparison.Ordinal))[3..^2];
        Assert.Equal($"sh {temp} 3", shell.Commands.Single(c => c.StartsWith("sh ", StringComparison.Ordinal)));
        Assert.Equal($"rm -f {temp}", shell.Commands[^1]);
        string staged = string.Concat(shell.Commands.Where(c => c.StartsWith($"cat >> {temp}", StringComparison.Ordinal)));
        foreach (string note in new[] { "C", "E", "G" })
        {
            long period = (long)Math.Round(1e9 / Melody.Frequency(note, 5));
            Assert.Contains($"play {period} {period / 2} ", staged);
        }
        Assert.DoesNotContain("printmelody_hour", staged);
        Assert.DoesNotContain(shell.Commands, c => c.StartsWith("mv -f", StringComparison.Ordinal) || c.Contains(PrinterClient.BackupDir));
    }

    private static T Field<T>(MainForm form, string name) =>
        (T)typeof(MainForm).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;

    [Fact]
    public void Studio_ExplainsWhyADraftCannotBePlayedOnThePrinter() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        var replace = typeof(MainForm).GetMethod("ReplaceComposition", BindingFlags.Instance | BindingFlags.NonPublic)!;

        replace.Invoke(form, [new Melody { Bpm = 120, Notes = [new Note("R", 0, 2)] }]);
        Assert.True(form.PreviewOnPrinterAsync().IsCompleted);
        Assert.Equal("Add notes before playing them on the printer.", Field<Label>(form, "_statusLeft").Text);

        // A note shorter than the buzzer's 10 ms is refused with the reason.
        replace.Invoke(form, [new Melody { Bpm = 150, Notes = [new Note("C", 5, 1.0 / 64), new Note("E", 5, 1)] }]);
        Assert.True(form.PreviewOnPrinterAsync().IsCompleted);
        Assert.EndsWith("contains notes under 10 ms. Slow down or lengthen amber notes before playing them on the printer.",
            Field<Label>(form, "_statusLeft").Text);

        // A playable draft goes to the printer workflow, which the offline view never lets out.
        replace.Invoke(form, [new Melody { Bpm = 120, Notes = [new Note("C", 5, 1), new Note("E", 5, 1)] }]);
        var sent = Assert.IsAssignableFrom<Task<bool>>(form.PreviewOnPrinterAsync());
        Assert.True(sent.IsCompleted);
        Assert.False(sent.Result);
    });
}
