using System.Buffers.Binary;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.Core;

internal enum WavChannel { Auto, Left, Right }

/// <summary>An interval in hundredths of a second, shared by the waveform and the numeric fields.</summary>
internal readonly record struct WavSelection(int Start, int Length)
{
    public const int Minimum = 50;
    public const int Maximum = (int)(HumTranscriber.MaxSeconds * 100);
    public int End => Start + Length;

    public static WavSelection At(int total, int start, int length)
    {
        if (total < Minimum) throw new ArgumentOutOfRangeException(nameof(total));
        start = Math.Clamp(start, 0, total - Minimum);
        return new WavSelection(start, Math.Clamp(length, Minimum, Math.Min(total - start, Maximum)));
    }

    public static WavSelection Drag(int total, int anchor, int pointer)
    {
        anchor = Math.Clamp(anchor, 0, total);
        pointer = Math.Clamp(pointer, 0, total);
        int length = Math.Clamp(Math.Abs(pointer - anchor), Minimum, Math.Min(total, Maximum));
        int start = pointer < anchor ? anchor - length : anchor;
        return At(total, Math.Min(start, total - length), length);
    }
}

/// <summary>A selected channel and its detected pitches. The original sound is not normalized for playback.</summary>
internal sealed record WavExcerpt(float[] Samples, WavChannel Channel, TimedPitch[] Pitches)
{
    /// <summary>Found with the pitches, on the analysis thread: the dialog only offers it.</summary>
    public TempoGuess? Tempo { get; } = TempoFinder.Estimate(Pitches);

    public QuantizedMelody Place(int bpm, double grid) => Pitches.Length == 0
        ? QuantizedMelody.Missing(T("No steady notes found. Try another passage or channel with one clear voice or instrument."))
        : NoteTiming.Place(Pitches, bpm, grid, Pitches[0].Start, fitRange: true);

    public byte[] Pcm(double volume)
    {
        double gain = Math.Clamp(volume, 0, 1) * short.MaxValue;
        var pcm = new byte[Samples.Length * sizeof(short)];
        for (int i = 0; i < Samples.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2), (short)Math.Round(Samples[i] * gain));
        return pcm;
    }
}

/// <summary>
/// Bounded, in-memory WAV recording. Decode and resample in blocks on a worker thread. The file can be
/// closed before any selection or pitch analysis, and no input samples are written to the melody library.
/// </summary>
internal sealed class WavAudio
{
    public const int Rate = 22050;
    public const int MaxSeconds = 180;
    private const long MaxBytes = 300L * 1024 * 1024;
    private readonly float[] _audio;
    private readonly float[] _peaks;

    public int OriginalRate { get; }
    public int Channels { get; }
    public int Duration { get; }
    public Melody? Score { get; private init; }
    public bool IgnoredScore { get; private init; }
    public bool CanTranscribe { get; private init; }

    /// <summary>The full original sound for comparison in score mode. Scored files are always mono.</summary>
    public WavExcerpt WholeRecording() => Score != null
        ? new WavExcerpt(_audio, WavChannel.Left, [])
        : throw new InvalidOperationException();

    private WavAudio(float[] audio, int channels, int originalRate, int duration, CancellationToken cancellation)
    {
        _audio = audio;
        OriginalRate = originalRate;
        Channels = channels;
        Duration = duration;
        // Cache one envelope sample per millisecond per channel. Repainting a selection never scans the file.
        int bins = duration * 10;
        _peaks = new float[bins * channels];
        for (int bin = 0; bin < bins; bin++)
        {
            if (bin % 1024 == 0) cancellation.ThrowIfCancellationRequested();
            int start = (int)((long)bin * Rate / 1000);
            int end = Math.Min(audio.Length / channels, (int)((long)(bin + 1) * Rate / 1000));
            for (int ch = 0; ch < channels; ch++)
            {
                float peak = 0;
                for (int i = start; i < end; i++) peak = Math.Max(peak, Math.Abs(audio[i * channels + ch]));
                _peaks[bin * channels + ch] = peak;
            }
        }
    }

    public static WavAudio Open(string path, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        using var stream = File.OpenRead(path);
        return Read(stream, cancellation);
    }

    // Extensible PCM and float have the same sample layout as their standard counterparts.
    private sealed class StandardWave(WaveFileReader reader, WaveFormat format) : IWaveProvider
    {
        public WaveFormat WaveFormat => format;
        public int Read(byte[] buffer, int offset, int count) => reader.Read(buffer, offset, count);
    }

    // WaveFileReader also exposes WAVEFORMATEXTENSIBLE as WaveFormatExtraData. Its 22-byte
    // extension contains the valid bits, channel mask and finally the 16-byte PCM or IEEE subtype.
    private static WaveFormat StandardFormat(WaveFormat format)
    {
        if (format is WaveFormatExtensible extended) return extended.ToStandardWaveFormat();
        if (format is not WaveFormatExtraData extra || format.Encoding != WaveFormatEncoding.Extensible) return format;
        if (extra.ExtraSize < 22 || BinaryPrimitives.ReadUInt16LittleEndian(extra.ExtraData) > format.BitsPerSample)
            throw Damaged();
        var subtype = new Guid(extra.ExtraData.AsSpan(6, 16));
        if (subtype == new Guid("00000001-0000-0010-8000-00aa00389b71"))
            return new WaveFormat(format.SampleRate, format.BitsPerSample, format.Channels);
        if (subtype == new Guid("00000003-0000-0010-8000-00aa00389b71") && format.BitsPerSample == 32)
            return WaveFormat.CreateIeeeFloatWaveFormat(format.SampleRate, format.Channels);
        return format;
    }

    public static WavAudio Read(Stream stream, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!stream.CanSeek || stream.Length > MaxBytes) throw TooLong();
        try
        {
            using var reader = new WaveFileReader(stream);
            var format = StandardFormat(reader.WaveFormat);
            int channels = format.Channels, rate = format.SampleRate;
            bool pcm = format.Encoding == WaveFormatEncoding.Pcm && format.BitsPerSample is 8 or 16 or 24 or 32;
            bool floating = format.Encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32;
            if ((!pcm && !floating) || channels is < 1 or > 2 || rate is < 8000 or > 192000)
                throw new InvalidDataException(T("Use a mono or stereo WAV (8–192 kHz): 8, 16, 24 or 32-bit PCM or 32-bit float."));

            int align = channels * (format.BitsPerSample / 8);
            if (reader.WaveFormat.BlockAlign != align || reader.Length % align != 0 || reader.Length > stream.Length)
                throw Damaged();
            long frames = reader.Length / align;
            // A valid score needs no pitch analysis. Even a short beep or a full ten-minute
            // export can be restored without changing the limits on ordinary audio transcription.
            var score = WavScore.Read(reader, cancellation, out bool ignoredScore);
            if (score == null && frames > (long)MaxSeconds * rate) throw TooLong();
            int duration = Math.Max(1, (int)(frames * 100 / rate));
            if (score == null && duration < WavSelection.Minimum)
                throw new InvalidDataException(T("Choose a WAV file at least half a second long."));

            ISampleProvider samples = new StandardWave(reader, format).ToSampleProvider();
            if (rate != Rate) samples = new WdlResamplingSampleProvider(samples, Rate);
            int size = (int)Math.Ceiling(frames * (double)Rate / rate) * channels;
            var audio = new float[size];
            int read = 0;
            while (read < size)
            {
                cancellation.ThrowIfCancellationRequested();
                int count = samples.Read(audio, read, Math.Min(8192, size - read));
                if (count == 0) break;
                for (int i = read; i < read + count; i++)
                {
                    if (!float.IsFinite(audio[i])) throw Damaged();
                    audio[i] = Math.Clamp(audio[i], -1, 1);
                }
                read += count;
            }
            // A resampler can have a few filter samples left at EOF; do not accept an incomplete recording.
            if (read < size - 32 * channels) throw Damaged();
            return new WavAudio(audio, channels, rate, duration, cancellation)
            {
                Score = score,
                IgnoredScore = ignoredScore,
                CanTranscribe = duration >= WavSelection.Minimum && frames <= (long)MaxSeconds * rate,
            };
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or EndOfStreamException
            or InvalidOperationException or NotSupportedException or OverflowException or IndexOutOfRangeException)
        {
            throw Damaged();
        }
    }

    private static InvalidDataException TooLong() => new(F("Choose a WAV file up to {0} minutes long (300 MB maximum).", MaxSeconds / 60));
    private static InvalidDataException Damaged() => new(T("The WAV file is incomplete or cannot be read. Try exporting it again as PCM."));

    public float[] Envelope(int width, WavChannel channel)
    {
        int bins = _peaks.Length / Channels;
        var result = new float[width];
        for (int x = 0; x < width; x++)
        {
            int first = (int)((long)x * bins / width);
            int last = Math.Max(first + 1, (int)((long)(x + 1) * bins / width));
            for (int i = first; i < last; i++)
            {
                float value = _peaks[i * Channels];
                if (Channels == 2 && channel != WavChannel.Left)
                {
                    float right = _peaks[i * Channels + 1];
                    value = channel == WavChannel.Right ? right : Math.Max(value, right);
                }
                result[x] = Math.Max(result[x], value);
            }
        }
        return result;
    }

    /// <summary>Use one channel rather than summing stereo. Even an out-of-phase recording remains audible.</summary>
    public WavExcerpt Analyze(WavSelection selection, WavChannel channel, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!CanTranscribe) throw new InvalidOperationException();
        selection = WavSelection.At(Duration, selection.Start, selection.Length);
        int start = (int)Math.Round(selection.Start * Rate / 100.0);
        int count = (int)Math.Round(selection.End * Rate / 100.0) - start;
        int chosen = 0;
        if (Channels == 2 && (channel == WavChannel.Right || channel == WavChannel.Auto && Energy(1) > Energy(0)))
            chosen = 1;

        double Energy(int ch)
        {
            double sum = 0, squares = 0;
            for (int i = start; i < start + count; i++)
            {
                double sample = _audio[i * Channels + ch];
                sum += sample;
                squares += sample * sample;
            }
            return squares - sum * sum / count;
        }

        var mono = new float[count];
        double total = 0;
        for (int i = 0; i < count; i++)
        {
            mono[i] = _audio[(start + i) * Channels + chosen];
            total += mono[i];
        }

        // Remove DC and normalize quiet recordings for detection only; preview keeps the original level.
        float mean = (float)(total / count);
        float peak = 0;
        foreach (float value in mono) peak = Math.Max(peak, Math.Abs(value - mean));
        TimedPitch[] pitches = [];
        if (peak > 0.00001f)
        {
            var adjusted = new float[count];
            for (int i = 0; i < count; i++) adjusted[i] = (mono[i] - mean) / peak;
            pitches = HumTranscriber.Detect(adjusted, Rate, cancellation, bridgeDropouts: false);
        }
        return new WavExcerpt(mono, chosen == 0 ? WavChannel.Left : WavChannel.Right, pitches);
    }
}
