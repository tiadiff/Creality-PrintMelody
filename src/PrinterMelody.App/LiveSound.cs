using System.Diagnostics;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using PrinterMelody.Core;

namespace PrinterMelody.App;

/// <summary>The sound of the Record live window: the metronome and the key being played, with the clock they share.</summary>
internal interface ILiveSound : IDisposable
{
    /// <summary>Seconds from the first click, possibly negative while queued; NaN if the audio clock is lost.</summary>
    double Seconds { get; }

    /// <summary>
    /// Starts the clicks at this tempo from now, accented on the first beat of each bar: bars of
    /// <paramref name="barBeats"/> beats, counted from the end of a count-in of <paramref name="countIn"/> beats.
    /// </summary>
    void StartClicks(int bpm, double barBeats = 4, int countIn = 4);

    void StopClicks();

    /// <summary>Plays this key until <see cref="NoteOff"/>: one at a time, as on the buzzer.</summary>
    void NoteOn(int pitch);

    /// <summary>Silences this key, unless a newer one took over.</summary>
    void NoteOff(int pitch);
}

/// <summary>
/// The clicks and the key being played, made sample by sample in the preview's tone. The clicks count from the
/// sample where they started, so the sound card's own position is also the clock of the take.
/// </summary>
internal sealed class LiveSource(ToneSynth synth, double volume) : ISampleProvider
{
    public const int Rate = 44100;

    // 24 ms ticks, as the transport's metronome.
    private const int TickLength = 1058;

    // Notes fade in and out over 4 ms, so they start and stop without a click.
    private const double FadeSamples = 0.004 * Rate;

    private readonly object _gate = new();
    private long _written;
    private long _clickOrigin = -1;
    private double _barBeats = 4;
    private int _countIn = 4;
    private double _samplesPerBeat = Rate / 2.0;
    private int _pitch = -1;
    private double _hz = 440;
    private float[]? _table;
    private double _phase, _gain, _lowPass;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate, 1);

    /// <summary>Starts the clicks with the next sample made, and returns that sample.</summary>
    public long StartClicks(int bpm, double barBeats = 4, int countIn = 4)
    {
        lock (_gate)
        {
            _samplesPerBeat = Rate * 60.0 / Math.Max(1, bpm);
            _barBeats = barBeats > 0 ? barBeats : 4;
            _countIn = Math.Max(0, countIn);
            _clickOrigin = _written;
            return _clickOrigin;
        }
    }

    public void StopClicks()
    {
        lock (_gate) _clickOrigin = -1;
    }

    public void NoteOn(int pitch)
    {
        double hz = Melody.Frequency(Melody.NoteNames[pitch % 12], pitch / 12 - 1);
        // The buzzer's wave table is made on the caller's thread, so the sound card's thread never waits for it.
        float[]? table = synth.Mode == PreviewToneMode.Buzzer ? synth.Table(hz) : null;
        lock (_gate)
        {
            _pitch = pitch;
            _hz = hz;
            _table = table;
        }
    }

    public void NoteOff(int pitch)
    {
        lock (_gate)
        {
            if (_pitch == pitch) _pitch = -1;
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        lock (_gate)
        {
            double peak = synth.Peak / 32768.0 * 0.86;
            for (int i = 0; i < count; i++)
            {
                _gain = Math.Clamp(_gain + (_pitch >= 0 ? 1 : -1) / FadeSamples, 0, 1);
                double tone = 0;
                if (_gain > 0)
                {
                    _phase = (_phase + _hz / Rate) % 1.0;
                    tone = Shape(_phase) * peak * _gain;
                }
                buffer[offset + i] = (float)((tone + Click(_written + i)) * volume);
            }
            _written += count;
        }
        return count;
    }

    private double Shape(double phase)
    {
        if (_table != null)
        {
            double position = phase * _table.Length;
            int index = (int)position;
            double fraction = position - index;
            return _table[index] + fraction * (_table[(index + 1) % _table.Length] - _table[index]);
        }
        double raw = phase < 0.5 ? 1.0 : -1.0;
        return synth.Mode == PreviewToneMode.Soft ? (_lowPass += 0.22 * (raw - _lowPass)) : raw;
    }

    /// <summary>Whether a click starts a bar: the downbeat after the count-in and every bar before or after it.</summary>
    internal bool IsDownbeat(long beat)
    {
        double bars = (beat - _countIn) / _barBeats;
        return Math.Abs(bars - Math.Round(bars)) * _barBeats < 1e-6;
    }

    private double Click(long sample)
    {
        if (_clickOrigin < 0 || sample < _clickOrigin) return 0;
        double position = sample - _clickOrigin;
        long beat = (long)(position / _samplesPerBeat);
        double offset = position - Math.Round(beat * _samplesPerBeat);
        if (offset is < 0 or >= TickLength) return 0;
        double frequency = IsDownbeat(beat) ? 1550 : 980;
        return 4800.0 / 32768 * Math.Sin(2 * Math.PI * frequency * offset / Rate) * Math.Exp(-5.0 * offset / TickLength);
    }
}

/// <summary>The live sound on the PC's speakers with little delay; its clock is what has already been heard.</summary>
internal sealed class LiveSound : ILiveSound
{
    private readonly LiveSource _source;
    private readonly WaveOutEvent _output = new() { DesiredLatency = 45, NumberOfBuffers = 3 };
    private long _origin;
    private bool _disposed;

    /// <summary>Opens the sound card; throws <see cref="NAudio.MmException"/> when there is no sound output.</summary>
    public LiveSound(PreviewToneMode mode, BuzzerProfile profile, double volume)
    {
        _source = new LiveSource(new ToneSynth(mode, profile), volume);
        try
        {
            _output.Init(new SampleToWaveProvider16(_source));
            _output.Play();
        }
        catch
        {
            _output.Dispose();
            throw;
        }
    }

    // The played position counts bytes of 16-bit mono sound, two per sample.
    public double Seconds
    {
        get
        {
            if (_output.PlaybackState != PlaybackState.Playing) return double.NaN;
            try
            {
                return (_output.GetPosition() / 2 - _origin) / (double)LiveSource.Rate;
            }
            catch (Exception ex) when (ex is NAudio.MmException or InvalidOperationException)
            {
                // A disconnected output must not throw from the timer, a key handler or Paint.
                return double.NaN;
            }
        }
    }

    public void StartClicks(int bpm, double barBeats = 4, int countIn = 4) => _origin = _source.StartClicks(bpm, barBeats, countIn);

    public void StopClicks() => _source.StopClicks();

    public void NoteOn(int pitch) => _source.NoteOn(pitch);

    public void NoteOff(int pitch) => _source.NoteOff(pitch);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _output.Stop(); }
        catch (NAudio.MmException) { /* The device went away meanwhile: closing is all that is left. */ }
        _output.Dispose();
    }
}

/// <summary>The offline view's live sound: silent, and timed by the PC's clock.</summary>
internal sealed class SilentLiveSound : ILiveSound
{
    private readonly Stopwatch _clock = new();

    public double Seconds => _clock.Elapsed.TotalSeconds;

    public void StartClicks(int bpm, double barBeats = 4, int countIn = 4) => _clock.Restart();

    public void StopClicks() => _clock.Stop();

    public void NoteOn(int pitch) { }

    public void NoteOff(int pitch) { }

    public void Dispose() { }
}
