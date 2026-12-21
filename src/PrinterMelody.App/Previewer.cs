using System.Diagnostics;
using NAudio.Wave;
using PrinterMelody.Core;

namespace PrinterMelody.App;

public enum PreviewToneMode
{
    Soft,
    Piezo
}

/// <summary>
/// Local preview renderer & player: supports faithful raw Piezo square wave and a gentle Soft filtered mode,
/// plus volume control, instant single-tone auditioning, and WAV file export.
/// </summary>
public sealed class Previewer : IDisposable
{
    private const int SampleRate = 44100;
    private WaveOutEvent? _output;
    private WaveOutEvent? _toneOutput;
    private readonly Stopwatch _clock = new();
    private double _startBeatOffset;
    private int _activeBpm = 120;
    private bool _userStopped;
    private byte[] _activePcm = Array.Empty<byte>();
    private byte[] _tonePcm = Array.Empty<byte>();
    private readonly Stopwatch _toneClock = new();
    private double _toneDurationSeconds;

    public PreviewToneMode ToneMode { get; set; } = PreviewToneMode.Soft;
    public double Volume { get; set; } = 0.72;

    public bool IsPlaying => _output?.PlaybackState == PlaybackState.Playing;

    public double CurrentBeat =>
        IsPlaying ? _startBeatOffset + (_clock.Elapsed.TotalSeconds * _activeBpm / 60.0) : -1;

    /// <summary>Returns normalized [-1..1] waveform samples at the live playback cursor for oscilloscope rendering.</summary>
    public float[] GetLiveWaveform(int sampleCount = 160)
    {
        byte[] buf;
        int startSample;

        if (IsPlaying && _activePcm.Length >= 4)
        {
            buf = _activePcm;
            double offsetSec = _startBeatOffset * (60.0 / _activeBpm) + _clock.Elapsed.TotalSeconds;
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
            result[i] = Math.Clamp(s / 8000f, -1f, 1f);
        }
        return result;
    }

    public static byte[] Render(Melody melody) => Render(melody, PreviewToneMode.Piezo, 0.72);

    public static byte[] Render(Melody melody, PreviewToneMode mode, double volume)
    {
        double clampedVol = Math.Clamp(volume, 0.0, 1.0);
        double peak = (mode == PreviewToneMode.Piezo ? 5400.0 : 7200.0) * clampedVol;
        double lp = 0.0;
        const double alpha = 0.22; // gentle 1-pole low-pass for Soft preview mode

        var samples = new List<short>();
        foreach (var note in melody.Notes)
        {
            double seconds = note.Beats * melody.BeatSeconds;
            int total = (int)(seconds * SampleRate);
            int gap = note.IsRest ? total : Math.Min(total, (int)(ScriptGenerator.GapSeconds * SampleRate));
            int tone = Math.Max(0, total - gap);

            if (!note.IsRest && tone > 0)
            {
                double freq = Melody.Frequency(note.Name, note.Octave);
                int fadeIn = Math.Min(tone / 4, (int)(0.004 * SampleRate));
                int fadeOut = Math.Min(tone / 3, (int)((mode == PreviewToneMode.Soft ? 0.016 : 0.006) * SampleRate));

                for (int i = 0; i < tone; i++)
                {
                    double phase = (i * freq / SampleRate) % 1.0;
                    double raw = phase < 0.5 ? peak : -peak;
                    double val;
                    if (mode == PreviewToneMode.Soft)
                    {
                        lp += alpha * (raw - lp);
                        val = lp;
                    }
                    else
                    {
                        val = raw;
                    }

                    double env = 1.0;
                    if (fadeIn > 0 && i < fadeIn) env = i / (double)fadeIn;
                    else if (fadeOut > 0 && i > tone - fadeOut) env = (tone - i) / (double)fadeOut;
                    samples.Add((short)Math.Clamp(val * env, short.MinValue, short.MaxValue));
                }
            }

            lp = 0.0;
            for (int i = 0; i < gap; i++) samples.Add(0);
        }

        var bytes = new byte[samples.Count * 2];
        Buffer.BlockCopy(samples.ToArray(), 0, bytes, 0, bytes.Length);
        return bytes;
    }

    public static void ExportWav(Melody melody, string outputPath, PreviewToneMode mode, double volume)
    {
        byte[] pcm = Render(melody, mode, volume);
        using var writer = new WaveFileWriter(outputPath, new WaveFormat(SampleRate, 16, 1));
        writer.Write(pcm, 0, pcm.Length);
    }

    public void Play(Melody melody, double startBeat = 0, Action? onFinished = null)
    {
        Stop();
        byte[] pcm = Render(melody, ToneMode, Volume);
        if (pcm.Length == 0)
        {
            onFinished?.Invoke();
            return;
        }

        _userStopped = false;
        _activeBpm = Math.Max(1, melody.Bpm);
        _startBeatOffset = Math.Max(0, startBeat);
        _activePcm = pcm;

        var stream = new RawSourceWaveStream(new MemoryStream(pcm), new WaveFormat(SampleRate, 16, 1));
        if (startBeat > 0)
        {
            long byteOffset = (long)(startBeat * (60.0 / _activeBpm) * SampleRate) * 2;
            byteOffset -= byteOffset % 2;
            if (byteOffset < stream.Length)
                stream.Position = byteOffset;
        }

        _output = new WaveOutEvent();
        _output.Init(stream);
        _output.PlaybackStopped += (_, _) =>
        {
            _clock.Stop();
            if (!_userStopped)
                onFinished?.Invoke();
        };
        _clock.Restart();
        _output.Play();
    }

    /// <summary>Plays a short instant tone for piano-key / note-placement / keyboard auditioning.</summary>
    public void PlayTone(string noteName, int octave, double seconds = 0.14)
    {
        try
        {
            _toneOutput?.Stop();
            _toneOutput?.Dispose();
            _toneOutput = null;

            double freq = Melody.Frequency(noteName, octave);
            int total = (int)(seconds * SampleRate);
            var samples = new short[total];
            double peak = (ToneMode == PreviewToneMode.Piezo ? 4600.0 : 6200.0) * Math.Clamp(Volume, 0.0, 1.0);
            int fadeIn = Math.Min(total / 4, (int)(0.004 * SampleRate));
            int fadeOut = Math.Min(total / 2, (int)(0.022 * SampleRate));
            double lp = 0.0;

            for (int i = 0; i < total; i++)
            {
                double phase = (i * freq / SampleRate) % 1.0;
                double raw = phase < 0.5 ? peak : -peak;
                double val = ToneMode == PreviewToneMode.Soft ? (lp += 0.22 * (raw - lp)) : raw;
                double env = 1.0;
                if (fadeIn > 0 && i < fadeIn) env = i / (double)fadeIn;
                else if (fadeOut > 0 && i > total - fadeOut) env = (total - i) / (double)fadeOut;
                samples[i] = (short)Math.Clamp(val * env, short.MinValue, short.MaxValue);
            }

            var bytes = new byte[samples.Length * 2];
            Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
            _tonePcm = bytes;
            _toneDurationSeconds = seconds;
            _toneClock.Restart();
            var stream = new RawSourceWaveStream(new MemoryStream(bytes), new WaveFormat(SampleRate, 16, 1));
            _toneOutput = new WaveOutEvent();
            _toneOutput.Init(stream);
            _toneOutput.Play();
        }
        catch { }
    }

    public void Stop()
    {
        _userStopped = true;
        _clock.Stop();
        if (_output != null)
        {
            try { _output.Stop(); } catch { }
            try { _output.Dispose(); } catch { }
            _output = null;
        }
    }

    public void Dispose()
    {
        Stop();
        try { _toneOutput?.Stop(); _toneOutput?.Dispose(); } catch { }
        _toneOutput = null;
    }
}
