using System.Reflection;
using System.Windows.Forms;
using NAudio;
using PrinterMelody.App;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.Tests;

/// <summary>A MIDI keyboard works like the PC keyboard: keys sound, and with STEP on they are recorded.</summary>
public class MidiKeyboardTests
{
    private sealed class FakeKeyboard(string name) : IMidiKeyboard
    {
        public string Name { get; } = name;
        public bool Started { get; private set; }
        public bool Disposed { get; private set; }
        public bool Listened => KeyPressed != null && KeyReleased != null;

        public event Action<int>? KeyPressed;

        public event Action<int>? KeyReleased;

        public void Start() => Started = true;

        public void Dispose() => Disposed = true;
    }

    private static T Field<T>(MainForm form, string name) =>
        (T)typeof(MainForm).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;

    private static string Status(MainForm form) => Field<Label>(form, "_statusLeft").Text;

    [Fact]
    public void Keys_SoundAndRecord_InTheEditorsRange() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        var keyboard = new FakeKeyboard("Arturia MiniLab");
        form.MidiDevices = () => [keyboard.Name];
        form.OpenMidi = device => device == 0 ? keyboard : throw new InvalidOperationException("Only one keyboard here.");

        form.StartMidiKeyboard(0);
        Assert.True(keyboard.Started);
        Assert.True(keyboard.Listened);
        Assert.Equal("Arturia MiniLab", form.MidiKeyboardName);
        Assert.StartsWith("MIDI keyboard Arturia MiniLab: ", Status(form));

        var roll = Field<PianoRollControl>(form, "_pianoRoll");
        roll.ClearAll();
        roll.StepRecordEnabled = true;
        // C3 and E7 are outside C4–C7: they move by octaves to C4 and E6.
        foreach (int key in new[] { 48, 100, 72 }) form.PlayMidiKey(key);
        Assert.Equal(["C4", "E6", "C5"], roll.ExportToMelody(120).Notes.Where(n => !n.IsRest).Select(n => n.Name + n.Octave));

        form.StopMidiKeyboard();
        Assert.True(keyboard.Disposed);
        Assert.Null(form.MidiKeyboardName);
        Assert.Equal("MIDI keyboard off.", Status(form));
        form.PlayMidiKey(76);
        Assert.Equal(3, roll.ExportToMelody(120).Notes.Count(n => !n.IsRest));
    });

    [Fact]
    public void TheCreateMenu_ListsTheKeyboards_AndExplainsWhenThereIsNone() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        string[] Items() => form.BuildComposeMenu().Items.OfType<ToolStripMenuItem>().Select(item => item.Text ?? "").ToArray();

        form.MidiDevices = () => [];
        Assert.Contains("Play from a MIDI keyboard (none connected)", Items());
        form.StartMidiKeyboard(0);
        Assert.Equal("No MIDI keyboard found. Connect one, wait for Windows to set it up, then try again.", Status(form));

        var keyboards = new[] { new FakeKeyboard("Arturia MiniLab"), new FakeKeyboard("Launchkey 25") };
        form.MidiDevices = () => keyboards.Select(k => k.Name).ToList();
        form.OpenMidi = device => keyboards[device];
        Assert.Contains(F("Play from the MIDI keyboard  ·  {0}", "Launchkey 25"), Items());

        // Choosing the second one opens it; the menu then offers to stop it, and choosing again switches cleanly.
        form.StartMidiKeyboard(1);
        Assert.Equal("Launchkey 25", form.MidiKeyboardName);
        Assert.Contains(F("Stop the MIDI keyboard  ·  {0}", "Launchkey 25"), Items());
        form.StartMidiKeyboard(0);
        Assert.True(keyboards[1].Disposed);
        Assert.Equal("Arturia MiniLab", form.MidiKeyboardName);
    });

    [Fact]
    public void AKeyboardInUse_IsExplained_AndLeftClosed() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        form.MidiDevices = () => ["Arturia MiniLab"];
        form.OpenMidi = _ => throw new MmException(MmResult.AlreadyAllocated, "midiInOpen");
        form.StartMidiKeyboard(0);
        Assert.Null(form.MidiKeyboardName);
        Assert.StartsWith("The MIDI keyboard could not be opened. Another program may be using it.", Status(form));
    });
}
