using System.Diagnostics;
using NAudio.Wave;
using PrinterMelody.Core;

namespace PrinterMelody.App;

/// <summary>Local preview: renders melodies and single audition tones as square waves matching the printer buzzer.</summary>
public sealed class Previewer : IDisposable
{
    private const int SampleRate = 44100;
    private WaveOutEvent? _output;
    private WaveOutEvent? _toneOutput;
    private readonly Stopwatch _clock = new();
    private double _startBeatOffset;
    private int _activeBpm = 120;
    private bool _userStopped;

    public bool IsPlaying => _output?.PlaybackState == PlaybackState.Playing;

    public double CurrentBeat =>
        IsPlaying ? _startBeatOffset + (_clock.Elapsed.TotalSeconds * _activeBpm / 60.0) : -1;

    public static byte[] Render(Melody melody)
    {
        var samples = new List<short>();
        foreach (var note in melody.Notes)
        {
            double seconds = note.Beats * melody.BeatSeconds;
            int total = (int)(seconds * SampleRate);
            int gap = note.IsRest ? total : Math.Min(total, (int)(ScriptGenerator.GapSeconds * SampleRate));
            int tone = total - gap;

            if (!note.IsRest)
            {
                double freq = Melody.Frequency(note.Name, note.Octave);
                int fadeIn = Math.Min(tone / 4, (int)(0.003 * SampleRate));
                int fadeOut = Math.Min(tone / 4, (int)(0.006 * SampleRate));
                for (int i = 0; i < tone; i++)
                {
                    double phase = (i * freq / SampleRate) % 1.0;
                    double env = 1.0;
                    if (fadeIn > 0 && i < fadeIn) env = i / (double)fadeIn;
                    else if (fadeOut > 0 && i > tone - fadeOut) env = (tone - i) / (double)fadeOut;
                    samples.Add((short)((phase < 0.5 ? 4800 : -4800) * env));
                }
            }
            for (int i = 0; i < gap; i++) samples.Add(0);
        }

        var bytes = new byte[samples.Count * 2];
        Buffer.BlockCopy(samples.ToArray(), 0, bytes, 0, bytes.Length);
        return bytes;
    }

    public void Play(Melody melody, double startBeat = 0, Action? onFinished = null)
    {
        Stop();
        byte[] pcm = Render(melody);
        if (pcm.Length == 0)
        {
            onFinished?.Invoke();
            return;
        }

        _userStopped = false;
        _activeBpm = Math.Max(1, melody.Bpm);
        _startBeatOffset = Math.Max(0, startBeat);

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

    /// <summary>Plays a short instant tone for piano-key / note-placement auditioning.</summary>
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
            int fade = Math.Min(total / 4, (int)(0.012 * SampleRate));

            for (int i = 0; i < total; i++)
            {
                double phase = (i * freq / SampleRate) % 1.0;
                double env = 1.0;
                if (fade > 0 && i > total - fade)
                    env = (total - i) / (double)fade;
                samples[i] = (short)((phase < 0.5 ? 4500 : -4500) * env);
            }

            var bytes = new byte[samples.Length * 2];
            Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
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
