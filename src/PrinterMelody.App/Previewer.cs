using System.Diagnostics;
using System.Buffers.Binary;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using PrinterMelody.Core;

namespace PrinterMelody.App;

internal readonly record struct BeatRange(double Start, double End)
{
    public double Length => End - Start;
    public static BeatRange? Between(double a, double b, double limit)
    {
        double start = Math.Clamp(Math.Min(a, b), 0, limit);
        double end = Math.Clamp(Math.Max(a, b), 0, limit);
        return end - start > 0.00001 ? new BeatRange(start, end) : null;
    }
}

/// <summary>Wraps at sample boundaries inside the read callback. The source PCM never contains the click.</summary>
internal sealed class PhraseSource : IWaveProvider
{
    private const int Rate = 44100;
    private readonly byte[] _pcm;
    private readonly double _samplesPerBeat;
    private readonly int _first, _last, _initial;
    private int _cursor;
    private readonly bool _repeat;
    // The click accents the first beat of each bar of the time signature, after the pickup.
    private readonly double _barBeats, _pickup;
    public volatile bool Click;
    public WaveFormat WaveFormat { get; } = new(Rate, 16, 1);

    public PhraseSource(byte[] pcm, int bpm, double startBeat, BeatRange? range, bool repeat, bool click, double barBeats = 4, double pickup = 0)
    {
        _barBeats = barBeats > 0 ? barBeats : 4;
        _pickup = Math.Max(0, pickup);
        if (pcm.Length < 2 || bpm <= 0) throw new ArgumentOutOfRangeException(nameof(pcm));
        _pcm = pcm;
        _samplesPerBeat = Rate * 60.0 / bpm;
        int count = pcm.Length / 2;
        _first = range.HasValue ? Math.Clamp((int)Math.Round(range.Value.Start * _samplesPerBeat), 0, count - 1) : 0;
        _last = range.HasValue ? Math.Clamp((int)Math.Round(range.Value.End * _samplesPerBeat), _first + 1, count) : count;
        int requested = (int)Math.Round(startBeat * _samplesPerBeat);
        _initial = _cursor = requested >= _first && requested < _last ? requested : _first;
        _repeat = repeat;
        Click = click;
    }

    public double BeatAt(double elapsedSeconds)
    {
        var position = _initial - _first + Math.Max(0, elapsedSeconds) * Rate;
        int length = _last - _first;
        return (_first + (_repeat ? position % length : Math.Min(position, length))) / _samplesPerBeat;
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        int written = 0;
        while (count - written >= 2)
        {
            if (_cursor == _last)
            {
                if (!_repeat) break;
                _cursor = _first;
            }
            int frames = Math.Min((count - written) / 2, _last - _cursor);
            int bytes = frames * 2;
            Buffer.BlockCopy(_pcm, _cursor * 2, buffer, offset + written, bytes);
            if (Click) MixClick(buffer.AsSpan(offset + written, bytes), _cursor);
            _cursor += frames;
            written += bytes;
        }
        return written;
    }

    /// <summary>Whether a beat starts a bar: every bar of the time signature after the pickup, 0, 4, 8… in 4/4.</summary>
    internal bool IsDownbeat(int beat)
    {
        double bars = (beat - _pickup) / _barBeats;
        return beat >= _pickup - 1e-9 && Math.Abs(bars - Math.Round(bars)) * _barBeats < 1e-6;
    }

    private void MixClick(Span<byte> output, int firstFrame)
    {
        const int tickLength = 1058;
        int beat = (int)(firstFrame / _samplesPerBeat);
        while (true)
        {
            int onset = (int)Math.Round(beat * _samplesPerBeat) - firstFrame;
            if (onset >= output.Length / 2) break;
            double frequency = IsDownbeat(beat) ? 1550 : 980;
            for (int i = Math.Max(0, -onset); i < tickLength && onset + i < output.Length / 2; i++)
            {
                var target = output.Slice(2 * (onset + i), 2);
                double tick = 4800 * Math.Sin(2 * Math.PI * frequency * i / Rate) * Math.Exp(-5.0 * i / tickLength);
                double sample = BinaryPrimitives.ReadInt16LittleEndian(target) + tick;
                BinaryPrimitives.WriteInt16LittleEndian(target, (short)Math.Clamp(sample, short.MinValue, short.MaxValue));
            }
            beat++;
        }
    }
}

public enum PreviewToneMode
{
    Soft,
    Piezo,
    /// <summary>The square wave shaped by the buzzer's loudness curve: estimated, or measured with a microphone.</summary>
    Buzzer,
}

/// <summary>
/// Makes the samples of one tone. Soft filters the square wave, Piezo leaves it raw, and Buzzer builds it
/// from its odd harmonics, each scaled by the buzzer profile at its own frequency (band-limited, no aliasing).
/// </summary>
internal sealed class ToneSynth(PreviewToneMode mode, BuzzerProfile? profile)
{
    private const int SampleRate = 44100;
    private const int TableSize = 2048;
    private readonly BuzzerProfile _profile = profile ?? BuzzerProfile.Estimated;
    private readonly Dictionary<double, float[]> _tables = new();

    public PreviewToneMode Mode => mode;

    /// <summary>Peak level before the volume: the softer timbres are a little louder to sound balanced.</summary>
    public double Peak => mode switch
    {
        PreviewToneMode.Piezo => 5400.0,
        PreviewToneMode.Buzzer => 7600.0,
        _ => 7200.0,
    };

    public void Write(List<short> output, double hz, int count, double peak, int fadeIn, int fadeOut)
    {
        double lowPass = 0;
        float[]? table = mode == PreviewToneMode.Buzzer ? Table(hz) : null;
        for (int i = 0; i < count; i++)
        {
            double phase = (i * hz / SampleRate) % 1.0;
            double value;
            if (table != null)
            {
                double position = phase * TableSize;
                int index = (int)position;
                double fraction = position - index;
                value = peak * (table[index] + fraction * (table[(index + 1) % TableSize] - table[index]));
            }
            else
            {
                double raw = phase < 0.5 ? peak : -peak;
                value = mode == PreviewToneMode.Soft ? (lowPass += 0.22 * (raw - lowPass)) : raw;
            }
            double envelope = 1.0;
            if (fadeIn > 0 && i < fadeIn) envelope = i / (double)fadeIn;
            else if (fadeOut > 0 && i > count - fadeOut) envelope = (count - i) / (double)fadeOut;
            output.Add((short)Math.Clamp(value * envelope, short.MinValue, short.MaxValue));
        }
    }

    /// <summary>One period of the band-limited square wave as the buzzer would shape it.</summary>
    internal float[] Table(double hz)
    {
        if (_tables.TryGetValue(hz, out var cached)) return cached;
        var table = new float[TableSize];
        double limit = Math.Min(0.45 * SampleRate, 16000);
        for (int harmonic = 1; harmonic * hz < limit; harmonic += 2)
        {
            double amplitude = 4 / Math.PI / harmonic * _profile.Gain(harmonic * hz);
            if (amplitude < 1e-4) continue;
            for (int i = 0; i < TableSize; i++)
                table[i] += (float)(amplitude * Math.Sin(2 * Math.PI * harmonic * i / TableSize));
        }
        _tables[hz] = table;
        return table;
    }
}

/// <summary>
/// Local preview renderer & player: supports faithful raw Piezo square wave and a gentle Soft filtered mode,
/// plus volume control, instant single-tone auditioning, and WAV file export.
/// </summary>
public sealed class Previewer : IDisposable, IPreviewPlayer
{
    private const int SampleRate = WavScore.SampleRate;
    private WaveOutEvent? _output;
    private WaveOutEvent? _toneOutput;
    private readonly Stopwatch _clock = new();
    private PhraseSource? _source;
    private bool _metronome;
    public bool Metronome
    {
        get => _metronome;
        set
        {
            _metronome = value;
            if (_source != null) _source.Click = value;
        }
    }
    private int _activeBpm = 120;
    public int ActiveBpm => _activeBpm;
    private VolumeSampleProvider? _master;
    private VolumeSampleProvider? _audition;
    private double _volume = 0.72;
    private byte[] _activePcm = Array.Empty<byte>();
    private byte[] _tonePcm = Array.Empty<byte>();
    private readonly Stopwatch _toneClock = new();
    private double _toneDurationSeconds;

    public PreviewToneMode ToneMode { get; set; } = PreviewToneMode.Soft;

    /// <summary>Shapes the Buzzer mode: the estimate until a microphone calibration replaces it.</summary>
    internal BuzzerProfile Profile { get; set; } = BuzzerProfile.Estimated;
    public double Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0, 1);
            if (_master != null) _master.Volume = (float)_volume;
            if (_audition != null) _audition.Volume = (float)_volume;
        }
    }

    public bool IsPaused => _output?.PlaybackState == PlaybackState.Paused;

    public bool IsPlaying => _output?.PlaybackState == PlaybackState.Playing;

    public double CurrentBeat =>
        (IsPlaying || IsPaused) && _source != null ? _source.BeatAt(_clock.Elapsed.TotalSeconds) : -1;

    /// <summary>Returns normalized [-1..1] waveform samples at the live playback cursor for oscilloscope rendering.</summary>
    public float[] GetLiveWaveform(int sampleCount = 160)
    {
        byte[] buf;
        int startSample;

        if (IsPlaying && _activePcm.Length >= 4)
        {
            buf = _activePcm;
            double offsetSec = Math.Max(0, CurrentBeat) * (60.0 / _activeBpm);
            startSample = (int)(offsetSec * SampleRate);
        }
        else if (_tonePcm.Length >= 4 && _toneClock.IsRunning && _toneClock.Elapsed.TotalSeconds < _toneDurationSeconds)
        {
            buf = _tonePcm;
            startSample = (int)(_toneClock.Elapsed.TotalSeconds * SampleRate);
        }
        else
        {
            return Array.Empty<float>();
        }

        int totalSamples = buf.Length / 2;
        if (startSample >= totalSamples - 2) return Array.Empty<float>();

        var result = new float[sampleCount];
        int window = Math.Min(512, Math.Max(1, totalSamples - startSample));
        for (int i = 0; i < sampleCount; i++)
        {
            int idx = startSample + (int)((i / (double)sampleCount) * window);
            if (idx >= totalSamples) break;
            short s = BitConverter.ToInt16(buf, idx * 2);
            result[i] = Math.Clamp(s * (float)Volume / 8000f, -1f, 1f);
        }
        return result;
    }

    public static byte[] Render(Melody melody) => Render(melody, PreviewToneMode.Piezo, 0.72);

    public static byte[] Render(Melody melody, PreviewToneMode mode, double volume) => Render(melody, mode, volume, null);

    internal static byte[] Render(Melody melody, PreviewToneMode mode, double volume, BuzzerProfile? profile)
    {
        melody.Validate();
        if (melody.TotalSeconds > WavScore.MaxSeconds) throw new InvalidDataException(Localizer.T("Audio preview and WAV export are limited to 10 minutes."));
        var synth = new ToneSynth(mode, profile);
        double peak = synth.Peak * Math.Clamp(volume, 0.0, 1.0);

        var samples = new List<short>();
        double cumulativeFrames = 0;
        foreach (var note in melody.Notes)
        {
            double seconds = note.Beats * melody.BeatSeconds;
            cumulativeFrames += seconds * SampleRate;
            int total = Math.Max(0, (int)Math.Round(cumulativeFrames) - samples.Count);
            int gap = note.IsRest ? total : (int)(ScriptGenerator.GapFor(seconds) * SampleRate);
            int tone = Math.Max(0, total - gap);

            if (!note.IsRest && tone > 0)
            {
                int fadeIn = Math.Min(tone / 4, (int)(0.004 * SampleRate));
                int fadeOut = Math.Min(tone / 3, (int)((mode == PreviewToneMode.Soft ? 0.016 : 0.006) * SampleRate));
                synth.Write(samples, Melody.Frequency(note.Name, note.Octave), tone, peak, fadeIn, fadeOut);
            }

            for (int i = 0; i < gap; i++) samples.Add(0);
        }

        var bytes = new byte[samples.Count * 2];
        Buffer.BlockCopy(samples.ToArray(), 0, bytes, 0, bytes.Length);
        return bytes;
    }

    public static void ExportWav(Melody melody, string outputPath, PreviewToneMode mode, double volume) =>
        ExportWav(melody, outputPath, mode, volume, null);

    internal static void ExportWav(Melody melody, string outputPath, PreviewToneMode mode, double volume,
        BuzzerProfile? profile, bool includeScore = true)
    {
        byte[] pcm = Render(melody, mode, volume, profile);
        WavScore.Save(outputPath, pcm, includeScore && melody.Notes.Count > 0 ? melody : null);
    }

    public void Play(Melody melody, double startBeat = 0, Action? onFinished = null) =>
        PlayPhrase(melody, startBeat, null, false, false, onFinished);

    void IPreviewPlayer.PlayPhrase(Melody melody, double startBeat, BeatRange? range, bool repeat, bool click, Action? onFinished) =>
        PlayPhrase(melody, startBeat, range, repeat, click, onFinished);

    internal void PlayPhrase(Melody melody, double startBeat, BeatRange? range, bool repeat, bool click, Action? onFinished)
    {
        Stop();
        byte[] pcm = Render(melody, ToneMode, 1, Profile);
        if (pcm.Length == 0)
        {
            onFinished?.Invoke();
            return;
        }

        _activeBpm = Math.Max(1, melody.Bpm);
        _activePcm = pcm;
        _source = new PhraseSource(pcm, _activeBpm, startBeat, range, repeat, click, melody.TimeSignature.BarBeats, melody.Pickup);
        _master = new VolumeSampleProvider(_source.ToSampleProvider()) { Volume = (float)Volume };
        var output = new WaveOutEvent { DesiredLatency = 100 };
        _output = output;
        try
        {
            output.Init(_master.ToWaveProvider16());
            output.PlaybackStopped += (_, e) =>
            {
                // A callback from a previous stop/seek must not reset a newer playhead.
                if (!ReferenceEquals(output, _output)) return;
                _clock.Stop();
                onFinished?.Invoke();
            };
            _clock.Restart();
            output.Play();
        }
        catch
        {
            Stop();
            throw;
        }
    }

    public void Pause()
    {
        if (!IsPlaying) return;
        _output!.Pause();
        _clock.Stop();
    }

    public void Resume()
    {
        if (!IsPaused) return;
        _output!.Play();
        _clock.Start();
    }

    /// <summary>Plays a short instant tone for piano-key / note-placement / keyboard auditioning.</summary>
    public void PlayTone(string noteName, int octave, double seconds = 0.14)
    {
        try
        {
            _toneOutput?.Stop();
            _toneOutput?.Dispose();
            _toneOutput = null;

            int total = (int)(seconds * SampleRate);
            var synth = new ToneSynth(ToneMode, Profile);
            var generated = new List<short>(total);
            int fadeIn = Math.Min(total / 4, (int)(0.004 * SampleRate));
            int fadeOut = Math.Min(total / 2, (int)(0.022 * SampleRate));
            synth.Write(generated, Melody.Frequency(noteName, octave), total, synth.Peak * 0.86, fadeIn, fadeOut);
            var samples = generated.ToArray();

            var bytes = new byte[samples.Length * 2];
            Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
            _tonePcm = bytes;
            _toneDurationSeconds = seconds;
            _toneClock.Restart();
            var stream = new RawSourceWaveStream(new MemoryStream(bytes), new WaveFormat(SampleRate, 16, 1));
            _toneOutput = new WaveOutEvent();
            _audition = new VolumeSampleProvider(stream.ToSampleProvider()) { Volume = (float)Volume };
            _toneOutput.Init(_audition.ToWaveProvider16());
            _toneOutput.Play();
        }
        catch { }
    }

    public void Stop()
    {
        var output = _output;
        _output = null;
        _master = null;
        _source = null;
        _clock.Reset();
        _toneClock.Reset();
        try { output?.Stop(); } catch { }
        output?.Dispose();
        try { _toneOutput?.Stop(); } catch { }
    }

    public void Dispose()
    {
        Stop();
        try { _toneOutput?.Stop(); _toneOutput?.Dispose(); } catch { }
        _toneOutput = null;
    }
}
