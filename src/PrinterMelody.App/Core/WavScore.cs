using System.Buffers.Binary;
using System.Security.Cryptography;
using NAudio.Utils;
using NAudio.Wave;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.Core;

/// <summary>
/// Optional RIFF chunk after the ordinary PCM data. The digest detects stale edits and corruption,
/// not the origin of a file. The reader bounds and validates all fields even when the digest matches.
/// </summary>
internal static class WavScore
{
    public const int SampleRate = 44100;
    public const int MaxSeconds = 600;
    internal const int MaxEvents = 100000;

    // pmly, little endian: version, BPM and event count (uint32). Version 2 adds the time signature, beats and beat
    // type (uint32), and the pickup in beats (double). Then MIDI byte (0 = rest) and double beats per event.
    // SHA-256 covers that payload followed by the original PCM bytes. A score in 4/4 without a pickup is written
    // as version 1, as before.
    private const int Plain = 1, Timed = 2;
    private const int PlainHeader = 12, TimedHeader = 28, EventSize = 9, DigestSize = 32;
    private const int MaxPayload = TimedHeader + MaxEvents * EventSize + DigestSize;

    /// <summary>Write beside the destination first so a failed export cannot leave a half-written WAV.</summary>
    public static void Save(string path, byte[] pcm, Melody? score)
    {
        string target = Path.GetFullPath(path);
        string temp = Path.Combine(Path.GetDirectoryName(target)!, Path.GetRandomFileName());
        bool created = false;
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                Write(file, pcm, score);
            }
            File.Move(temp, target, overwrite: true);
        }
        finally
        {
            if (created && File.Exists(temp)) File.Delete(temp);
        }
    }

    internal static void Write(Stream output, byte[] pcm, Melody? score)
    {
        byte[]? payload = score == null ? null : Encode(score, pcm);
        // WaveFileWriter owns only the PCM data. Finish its header before appending metadata so
        // the chunk is never included in the audio length or played as noise by ordinary readers.
        using (var wrapper = new IgnoreDisposeStream(output) { IgnoreDispose = true })
        using (var writer = new WaveFileWriter(wrapper, new WaveFormat(SampleRate, 16, 1)))
            writer.Write(pcm, 0, pcm.Length);
        if (payload == null) return;

        output.Position = output.Length;
        output.Write("pmly"u8);
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size, payload.Length);
        output.Write(size);
        output.Write(payload);
        if ((payload.Length & 1) != 0) output.WriteByte(0);
        output.Position = 4;
        BinaryPrimitives.WriteUInt32LittleEndian(size, checked((uint)(output.Length - 8)));
        output.Write(size);
        output.Position = output.Length;
    }

    private static byte[] Encode(Melody score, ReadOnlySpan<byte> pcm)
    {
        score.Validate(allowEmpty: false);
        if (score.Notes.Count > MaxEvents)
            throw new InvalidDataException(T("This score has too many notes or rests. Choose WAV audio only instead."));
        bool timed = score.TimeSignature != TimeSignature.Common || score.Pickup > 0;
        int header = timed ? TimedHeader : PlainHeader;
        byte[] payload = new byte[header + EventSize * score.Notes.Count + DigestSize];
        BinaryPrimitives.WriteInt32LittleEndian(payload, timed ? Timed : Plain);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(4), score.Bpm);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(8), score.Notes.Count);
        if (timed)
        {
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(12), score.TimeSignature.Beats);
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(16), score.TimeSignature.BeatType);
            BinaryPrimitives.WriteDoubleLittleEndian(payload.AsSpan(20), score.Pickup);
        }
        int offset = header;
        foreach (var note in score.Notes)
        {
            int pitch = note.IsRest ? 0 : 12 * (note.Octave + 1) + Array.IndexOf(Melody.NoteNames, note.Name.ToUpperInvariant());
            payload[offset] = (byte)pitch;
            BinaryPrimitives.WriteDoubleLittleEndian(payload.AsSpan(offset + 1), note.Beats);
            offset += EventSize;
        }
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(payload.AsSpan(0, offset));
        hash.AppendData(pcm);
        hash.GetHashAndReset(payload.AsSpan(offset));
        return payload;
    }

    /// <summary>Leave the reader ready for normal audio import on every path, including stale metadata.</summary>
    public static Melody? Read(WaveFileReader reader, CancellationToken token, out bool ignored)
    {
        token.ThrowIfCancellationRequested();
        var chunks = reader.ExtraChunks.Where(chunk => chunk.IdentifierAsString == "pmly").Take(2).ToArray();
        ignored = chunks.Length != 0;
        if (chunks.Length != 1) return null;
        var chunk = chunks[0];
        var format = reader.WaveFormat;
        if (format.Encoding != WaveFormatEncoding.Pcm || format.BitsPerSample != 16 || format.Channels != 1 ||
            format.SampleRate != SampleRate || format.BlockAlign != 2 || reader.Length is <= 0 or > SampleRate * 2L * MaxSeconds ||
            chunk.Length is < PlainHeader + EventSize + DigestSize or > MaxPayload) return null;
        try
        {
            byte[] data = reader.GetChunkData(chunk);
            int version = data.Length == chunk.Length ? BinaryPrimitives.ReadInt32LittleEndian(data) : 0;
            if (version is not (Plain or Timed)) return null;
            int header = version == Timed ? TimedHeader : PlainHeader;
            int bpm = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
            int count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8));
            if (bpm is < 30 or > 300 || count is < 1 or > MaxEvents || data.Length != header + count * EventSize + DigestSize)
                return null;
            var signature = TimeSignature.Common;
            double pickup = 0;
            if (version == Timed)
            {
                int beats = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(12));
                int beatType = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(16));
                pickup = BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(20));
                if (!TimeSignature.IsValid(beats, beatType)) return null;
                signature = new TimeSignature(beats, beatType);
                if (!double.IsFinite(pickup) || pickup < 0 || pickup >= signature.BarBeats - 1e-9) return null;
            }

            // Check the actual, unresampled samples. An editor may have changed the sound but kept its chunks.
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(data.AsSpan(0, data.Length - DigestSize));
            reader.Position = 0;
            var buffer = new byte[65536];
            while (reader.Position < reader.Length)
            {
                token.ThrowIfCancellationRequested();
                int read = reader.Read(buffer, 0, buffer.Length);
                if (read == 0) return null;
                hash.AppendData(buffer, 0, read);
            }
            if (!hash.GetHashAndReset().AsSpan().SequenceEqual(data.AsSpan(data.Length - DigestSize))) return null;

            var melody = new Melody { Bpm = bpm, TimeSignature = signature, Pickup = pickup };
            double frames = 0;
            for (int i = 0; i < count; i++)
            {
                int offset = header + EventSize * i;
                int pitch = data[offset];
                double beats = BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(offset + 1));
                if (pitch != 0 && (pitch < PitchRange.Lowest || pitch > PitchRange.Highest)) return null;
                if (!double.IsFinite(beats) || beats < 0.0001) return null;
                frames += beats * melody.BeatSeconds * SampleRate;
                melody.Notes.Add(pitch == 0 ? new Note("R", 0, beats) : PitchRange.ToNote(pitch, beats));
            }
            if (Math.Round(frames) * 2 != reader.Length || melody.TotalSeconds > MaxSeconds) return null;
            melody.Validate(allowEmpty: false);
            ignored = false;
            return melody;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or ArgumentException)
        {
            return null;
        }
        finally
        {
            reader.Position = 0;
        }
    }
}
