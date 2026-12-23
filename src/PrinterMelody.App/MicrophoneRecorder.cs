using NAudio.Wave;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.App;

/// <summary>Records the default Windows microphone (mono, 44.1 kHz) for the buzzer calibration and hummed melodies.</summary>
internal sealed class MicrophoneRecorder : IAudioRecorder
{
    public const int Rate = 44100;
    private readonly WaveInEvent _input;
    private readonly MemoryStream _pcm = new();
    private readonly ManualResetEventSlim _stopped = new(false);
    private Exception? _failure;
    private bool _started;
    private volatile float _level;

    public MicrophoneRecorder()
    {
        _input = new WaveInEvent { WaveFormat = new WaveFormat(Rate, 16, 1), BufferMilliseconds = 50, NumberOfBuffers = 4 };
        _input.DataAvailable += (_, e) =>
        {
            lock (_pcm) _pcm.Write(e.Buffer, 0, e.BytesRecorded);
            int peak = 0;
            for (int i = 0; i + 1 < e.BytesRecorded; i += 2) peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(e.Buffer, i)));
            _level = peak / 32768f;
        };
        _input.RecordingStopped += (_, e) =>
        {
            _failure = e.Exception;
            _stopped.Set();
        };
    }

    public static bool Available => WaveInEvent.DeviceCount > 0;

    public int SampleRate => Rate;

    public float Level => _level;

    public void Start()
    {
        try
        {
            _input.StartRecording();
            _started = true;
        }
        catch (Exception ex) when (ex is NAudio.MmException or InvalidOperationException)
        {
            throw new PrinterJobProblemException(F("The microphone could not start: {0}", ex.Message));
        }
    }

    public float[] Stop()
    {
        if (_started)
        {
            _started = false;
            _input.StopRecording();
            _stopped.Wait(TimeSpan.FromSeconds(3));
        }
        if (_failure != null) throw new PrinterJobProblemException(F("The microphone stopped: {0}", _failure.Message));
        byte[] data;
        lock (_pcm) data = _pcm.ToArray();
        var samples = new float[data.Length / 2];
        for (int i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(data, 2 * i) / 32768f;
        return samples;
    }

    public void Dispose()
    {
        _input.Dispose();
        _stopped.Dispose();
        _pcm.Dispose();
    }
}
