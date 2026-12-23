using PrinterMelody.Core;

namespace PrinterMelody.App;

/// <summary>Keys sound in C4–C7. Between Record and Stop the output clock times them against the clicks.</summary>
internal sealed class LiveSession(ILiveSound sound, int bpm, TimeSignature signature) : IDisposable
{
    private bool _disposed;
    private double _lastTime;
    private (int Pitch, bool FromMidi)? _held;

    /// <summary>The time signature of the clicks and of the take.</summary>
    public TimeSignature Signature => signature;

    /// <summary>The clicks before a take in this time signature.</summary>
    public int CountInBeats => LiveTake.CountIn(signature);

    public bool Recording { get; private set; }
    public bool OutputLost { get; private set; }
    public LiveTake? Take { get; private set; }

    /// <summary>Never run backwards. Keep the last usable position if the device is unplugged.</summary>
    public double Seconds
    {
        get
        {
            if (Recording && !OutputLost)
            {
                double position = sound.Seconds;
                if (double.IsFinite(position)) _lastTime = Math.Max(_lastTime, position);
                else OutputLost = true;
            }
            return _lastTime;
        }
    }

    public bool Expired => Recording && (Seconds >= Take!.EndSeconds || OutputLost);

    public void Record()
    {
        if (_disposed || OutputLost || Recording) return;
        ReleaseHeld();
        Take = new LiveTake(bpm, signature);
        _lastTime = 0;
        sound.StartClicks(bpm, signature.BarBeats, Take.CountInBeats);
        Recording = true;
    }

    public void Stop()
    {
        if (!Recording) return;
        Take!.End(Seconds);
        Recording = false;
        sound.StopClicks();
        ReleaseHeld();
    }

    public void Press(int pitch, bool fromMidi = false)
    {
        if (_disposed || OutputLost) return;
        // Read the clock before generating the waveform for a new pitch.
        if (Recording)
        {
            double now = Seconds;
            if (OutputLost || now >= Take!.EndSeconds) return;
            Take.Press(pitch, now);
        }
        _held = (pitch, fromMidi);
        sound.NoteOn(PitchRange.Fold(pitch));
    }

    public void Release(int pitch, bool fromMidi = false)
    {
        // Two different keys can sound the same pitch after folding; PC and MIDI can also play the same key.
        if (_held == (pitch, fromMidi)) ReleaseHeld();
    }

    public void ReleaseHeld()
    {
        if (_held is not { } key) return;
        if (Recording) Take!.Release(key.Pitch, Seconds);
        sound.NoteOff(PitchRange.Fold(key.Pitch));
        _held = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        ReleaseHeld();
        sound.Dispose();
    }
}
