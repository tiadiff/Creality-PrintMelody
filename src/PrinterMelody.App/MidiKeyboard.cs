using NAudio;
using NAudio.Midi;

namespace PrinterMelody.App;

/// <summary>A MIDI keyboard that reports its pressed keys; tests stand in for it.</summary>
internal interface IMidiKeyboard : IDisposable
{
    string Name { get; }

    /// <summary>Raised on the MIDI driver's thread with the note number of each key pressed.</summary>
    event Action<int>? KeyPressed;

    /// <summary>Raised on the MIDI driver's thread with the note number of each key let go.</summary>
    event Action<int>? KeyReleased;

    void Start();
}

/// <summary>A Windows MIDI input device (USB keyboards included), through NAudio.</summary>
internal sealed class MidiKeyboard : IMidiKeyboard
{
    // General MIDI puts drums on channel 10: drum pads are not melody notes.
    private const int DrumChannel = 10;
    private readonly MidiIn _input;

    public string Name { get; }

    public event Action<int>? KeyPressed;

    public event Action<int>? KeyReleased;

    private MidiKeyboard(int device)
    {
        Name = MidiIn.DeviceInfo(device).ProductName;
        _input = new MidiIn(device);
        _input.MessageReceived += (_, e) =>
        {
            if (ReadKey(e.MidiEvent) is not { } key) return;
            if (key.Pressed) KeyPressed?.Invoke(key.Pitch);
            else KeyReleased?.Invoke(key.Pitch);
        };
    }

    /// <summary>Key messages only: many devices encode note-off as note-on with zero velocity.</summary>
    internal static (int Pitch, bool Pressed)? ReadKey(MidiEvent? message)
    {
        if (message is not NoteEvent note || note.Channel == DrumChannel) return null;
        if (note.CommandCode is not (MidiCommandCode.NoteOn or MidiCommandCode.NoteOff)) return null;
        return (note.NoteNumber, note.CommandCode == MidiCommandCode.NoteOn && note.Velocity > 0);
    }

    /// <summary>The names of the MIDI inputs Windows knows, in device order.</summary>
    public static IReadOnlyList<string> Devices()
    {
        try
        {
            return Enumerable.Range(0, MidiIn.NumberOfDevices).Select(i => MidiIn.DeviceInfo(i).ProductName).ToList();
        }
        catch (MmException)
        {
            return [];
        }
    }

    /// <summary>Opens a device; throws <see cref="MmException"/> when another program holds it.</summary>
    public static IMidiKeyboard Open(int device) => new MidiKeyboard(device);

    public void Start() => _input.Start();

    public void Dispose()
    {
        try { _input.Stop(); }
        catch (MmException) { /* Unplugged meanwhile: closing is all that is left. */ }
        _input.Dispose();
    }
}
