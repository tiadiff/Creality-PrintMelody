using NAudio;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.App;

// Create → Play from a MIDI keyboard: its keys work like the PC keyboard's Z–M and Q–I.
public sealed partial class MainForm
{
    private IMidiKeyboard? _midi;

    /// <summary>The MIDI inputs Windows knows; replaced by tests.</summary>
    internal Func<IReadOnlyList<string>> MidiDevices { get; set; } = MidiKeyboard.Devices;

    /// <summary>Opens a MIDI input by device number; replaced by tests.</summary>
    internal Func<int, IMidiKeyboard> OpenMidi { get; set; } = MidiKeyboard.Open;

    internal string? MidiKeyboardName => _midi?.Name;

    private void AddMidiItems(ContextMenuStrip menu)
    {
        if (_midi != null)
        {
            AddItem(menu, F("Stop the MIDI keyboard  ·  {0}", _midi.Name), StopMidiKeyboard);
            return;
        }
        var devices = MidiDevices();
        if (devices.Count == 0) AddItem(menu, "Play from a MIDI keyboard (none connected)", () => StartMidiKeyboard(0));
        for (int i = 0; i < devices.Count; i++)
        {
            int device = i;
            AddItem(menu, F("Play from the MIDI keyboard  ·  {0}", devices[i]), () => StartMidiKeyboard(device));
        }
    }

    private void ToggleMidiKeyboard()
    {
        if (_midi != null) StopMidiKeyboard();
        else StartMidiKeyboard(0);
    }

    internal void StartMidiKeyboard(int device)
    {
        StopMidiKeyboard(announce: false);
        if (device >= MidiDevices().Count)
        {
            SetStatus("No MIDI keyboard found. Connect one, wait for Windows to set it up, then try again.");
            return;
        }
        IMidiKeyboard? keyboard = null;
        try
        {
            keyboard = OpenMidi(device);
            keyboard.KeyPressed += midi => QueueMidiKey(keyboard, midi, pressed: true);
            keyboard.KeyReleased += midi => QueueMidiKey(keyboard, midi, pressed: false);
            keyboard.Start();
            _midi = keyboard;
            SetStatus(F("MIDI keyboard {0}: keys play the buzzer preview, and with STEP on they are recorded at the grid length.", keyboard.Name));
        }
        catch (Exception ex) when (ex is MmException or InvalidOperationException)
        {
            keyboard?.Dispose();
            SetStatus(F("The MIDI keyboard could not be opened. Another program may be using it. {0}", ex.Message));
        }
    }

    // The driver calls from another thread. A queued press belongs to the window it was played in:
    // in particular, closing a take must not let it reach the editor with STEP still on.
    private void QueueMidiKey(IMidiKeyboard keyboard, int midi, bool pressed)
    {
        var destination = _live;
        PostToUi(() =>
        {
            if (keyboard != _midi || destination != _live) return;
            if (pressed) PlayMidiKey(midi);
            else ReleaseMidiKey(midi);
        });
    }

    internal void StopMidiKeyboard() => StopMidiKeyboard(announce: true);

    private void StopMidiKeyboard(bool announce)
    {
        if (_midi == null) return;
        var closing = _midi;
        _midi = null;
        closing.Dispose();
        if (announce) SetStatus("MIDI keyboard off.");
    }

    /// <summary>
    /// A key of the MIDI keyboard: notes outside C4–C7 move by octaves into the editor's range. While the Record
    /// live window is open, the key plays there instead.
    /// </summary>
    internal void PlayMidiKey(int midi)
    {
        if (_midi == null || _closing.IsCancellationRequested) return;
        midi = Math.Clamp(midi, 0, 127);
        if (_live is { } live) live.Press(midi, fromMidi: true);
        else if (Enabled) _pianoRoll.InsertStepNote(PitchRange.Fold(midi));
    }

    /// <summary>A key of the MIDI keyboard let go: only the Record live window times how long keys are held.</summary>
    internal void ReleaseMidiKey(int midi)
    {
        if (_midi == null || _closing.IsCancellationRequested) return;
        _live?.Release(Math.Clamp(midi, 0, 127), fromMidi: true);
    }
}
