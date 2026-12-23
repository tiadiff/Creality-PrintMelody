using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.App;

public enum MelodyMood
{
    Triumph,
    SciFi,
    Retro8Bit,
    Alert,
    Calm,
    Playful
}

/// <summary>
/// Pure-C# RTTTL ringtone parser, Standard MIDI File (.mid) lead-melody importer,
/// and algorithmic musical phrase composer for monophonic 3D printer buzzers.
/// </summary>
internal enum ChordMode { Highest, Lowest, Arpeggio }

internal sealed record MidiTrack(int Index, string Name, List<(long Start, long End, int Pitch)> Notes, int Drums, long End)
{
    public override string ToString()
    {
        string title = Name.Length > 0 ? Name : F("Track {0}", Index + 1);
        string number = (Index + 1).ToString("00", CultureInfo.InvariantCulture);
        if (Notes.Count == 0) return $"{number}   {title}   ·   " + (Drums > 0 ? F("{0} drum hits", Drums) : T("no notes"));
        return $"{number}   {title}   ·   " + F("{0} notes", Notes.Count) + "   ·   " + NoteNaming.Range(Notes.Min(n => n.Pitch), Notes.Max(n => n.Pitch));
    }
}

/// <summary>A read MIDI file; Signature and Pickup come from its time signature events, 4/4 without a pickup when it has none.</summary>
internal sealed record MidiScore(int Ppq, SortedDictionary<long, int> Tempos, List<MidiTrack> Tracks, int Unmatched,
    TimeSignature? Signature = null, double Pickup = 0)
{
    public int DefaultTrack => Tracks.Where(t => t.Notes.Count > 0).OrderByDescending(t => t.Notes.Count).First().Index;
}

public static class MelodyStudioTools
{
    private static readonly string[] NoteMap =
        { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };

    // ---------- 1. RTTTL PARSER (Nokia Ring Tone Text Transfer Language) ----------
    public static Melody ParseRtttl(string rtttl)
    {
        if (string.IsNullOrWhiteSpace(rtttl))
            throw new FormatException(T("RTTTL string is empty."));

        string clean = rtttl.Trim().Replace("\r", "").Replace("\n", "");
        var parts = clean.Split(':');
        if (parts.Length < 3)
            throw new FormatException(T("Invalid RTTTL format. Expected 'Name:d=4,o=5,b=120:notes'."));

        int defaultDur = 4;
        int defaultOct = 5;
        int bpm = 120;

        foreach (var token in parts[1].Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = token.Trim().Split('=');
            if (kv.Length != 2) continue;
            string key = kv[0].Trim().ToLowerInvariant();
            if (!int.TryParse(kv[1].Trim(), out int val)) continue;
            if (key == "d" && val is 1 or 2 or 4 or 8 or 16 or 32) defaultDur = val;
            else if (key == "o" && val is >= 3 and <= 7) defaultOct = val;
            else if (key == "b" && val is >= 25 and <= 350) bpm = val;
        }

        var melody = new Melody { Bpm = Math.Clamp(bpm, 30, 300) };
        var regex = new Regex(@"^(?<dur>1|2|4|8|16|32)?(?<note>[a-gpA-GP]#?)(?<dot1>\.?)(?<oct>[3-8]?)(?<dot2>\.?)$");

        foreach (var raw in parts[2].Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var m = regex.Match(raw.Trim());
            if (!m.Success) throw new FormatException(F("Invalid RTTTL note: {0}.", raw.Trim()));

            int dur = !string.IsNullOrEmpty(m.Groups["dur"].Value) ? int.Parse(m.Groups["dur"].Value) : defaultDur;
            double beats = 4.0 / dur;
            if (m.Groups["dot1"].Value == "." || m.Groups["dot2"].Value == ".") beats *= 1.5;

            string noteStr = m.Groups["note"].Value.ToUpperInvariant();
            if (noteStr == "P")
            {
                melody.Notes.Add(new Note("R", 0, beats));
                continue;
            }

            if (Array.IndexOf(Melody.NoteNames, noteStr) < 0) throw new FormatException(F("Unsupported note: {0}.", noteStr));
            int oct = !string.IsNullOrEmpty(m.Groups["oct"].Value) ? int.Parse(m.Groups["oct"].Value) : defaultOct;
            melody.Notes.Add(new Note(noteStr, oct, beats));
        }

        if (melody.Notes.Count == 0)
            throw new FormatException(T("No playable notes found in RTTTL string."));
        melody.Validate();

        return melody;
    }

    // ---------- 2. STANDARD MIDI FILE (.mid) LEAD-LINE IMPORTER ----------
    public static Melody ImportMidiFile(string path) => ImportMidiFile(path, out _);
    public static Melody ImportMidiFile(string path, out string report) => ImportMidiBytes(File.ReadAllBytes(path), out report);
    public static Melody ImportMidiBytes(byte[] data) => ImportMidiBytes(data, out _);

    /// <summary>Automatic import: richest pitched track, highest note of each chord.</summary>
    internal static Melody ImportMidiBytes(byte[] data, out string report)
    {
        var score = ReadMidi(data);
        return ConvertMidi(score, score.DefaultTrack, ChordMode.Highest, null, out report);
    }

    internal static MidiScore ReadMidi(byte[] data)
    {
        if (data.Length < 14 || Encoding.ASCII.GetString(data, 0, 4) != "MThd")
            throw new FormatException(T("Not a Standard MIDI File."));
        int headerLen = ReadBE32(data, 4);
        int trackCount = ReadBE16(data, 10);
        int ppq = ReadBE16(data, 12);
        if (headerLen < 6 || headerLen > data.Length - 8 || trackCount < 1 || ReadBE16(data, 8) > 1 || ppq is 0 or >= 32768)
            throw new FormatException(T("Use a type 0 or 1 MIDI file with a beat-based clock."));

        var tempos = new SortedDictionary<long, int> { [0] = 500000 };
        var meters = new SortedDictionary<long, TimeSignature>();
        var tracks = new List<MidiTrack>();
        int pos = 8 + headerLen;
        int unmatched = 0;
        for (int t = 0; t < trackCount; t++)
        {
            if (pos > data.Length - 8 || Encoding.ASCII.GetString(data, pos, 4) != "MTrk")
                throw new FormatException(T("Missing MIDI track."));
            int len = ReadBE32(data, pos + 4);
            pos += 8;
            if (len < 0 || len > data.Length - pos) throw new FormatException(T("Truncated MIDI track."));
            int end = pos + len;
            long tick = 0;
            int running = 0, drums = 0;
            string name = "";
            var active = new Dictionary<(int Channel, int Pitch), Queue<long>>();
            var notes = new List<(long Start, long End, int Pitch)>();
            while (pos < end)
            {
                tick += ReadVarLen(data, ref pos, end);
                if (pos >= end) throw new FormatException(T("Missing MIDI event."));
                int status = (data[pos] & 128) != 0 ? data[pos++] : running;
                if (status < 0x80) throw new FormatException(T("Missing MIDI running status."));
                if (status is 0xFF or 0xF0 or 0xF7)
                {
                    running = 0;
                    if (pos >= end) throw new FormatException(T("Incomplete MIDI metadata."));
                    int meta = status == 0xFF ? data[pos++] : -1;
                    int count = ReadVarLen(data, ref pos, end);
                    if (count > end - pos) throw new FormatException(T("Truncated MIDI metadata."));
                    if (meta == 0x51 && count == 3)
                    {
                        int micros = data[pos] << 16 | data[pos + 1] << 8 | data[pos + 2];
                        if (micros > 0) tempos[tick] = micros;
                    }
                    else if (meta == 0x58 && count >= 2 && data[pos + 1] <= 5 && TimeSignature.IsValid(data[pos], 1 << data[pos + 1]))
                    {
                        meters.TryAdd(tick, new TimeSignature(data[pos], 1 << data[pos + 1]));
                    }
                    else if (meta == 0x03 && name.Length == 0)
                    {
                        name = new string(Encoding.Latin1.GetString(data, pos, Math.Min(count, 64))
                            .Where(c => !char.IsControl(c)).ToArray()).Trim();
                    }
                    pos += count;
                    if (meta == 0x2F) break;
                    continue;
                }

                if (status >= 0xF0) throw new FormatException(T("Unexpected MIDI system event."));
                running = status;
                int type = status & 0xF0;
                int channel = status & 0x0F;
                int bytes = type is 0xC0 or 0xD0 ? 1 : 2;
                if (pos + bytes > end) throw new FormatException(T("Truncated MIDI channel event."));
                int pitch = data[pos++];
                int velocity = bytes == 2 ? data[pos++] : 0;
                if (pitch > 127 || velocity > 127) throw new FormatException(T("Invalid MIDI channel value."));
                if (type is not (0x80 or 0x90)) continue;
                var key = (channel, pitch);
                if (type == 0x90 && velocity != 0)
                {
                    if (!active.TryGetValue(key, out var starts)) active[key] = starts = new Queue<long>();
                    starts.Enqueue(tick);
                }
                else if (active.TryGetValue(key, out var starts) && starts.TryDequeue(out long start))
                {
                    if (channel == 9) drums++;
                    else if (tick > start) notes.Add((start, tick, pitch));
                }
            }
            unmatched += active.Values.Sum(q => q.Count);
            tracks.Add(new MidiTrack(t, name, notes, drums, tick));
            pos = end;
        }
        if (tracks.All(track => track.Notes.Count == 0))
            throw new FormatException(T("No pitched notes found outside the percussion channel."));
        var (signature, pickup) = Meter(meters, ppq);
        return new MidiScore(ppq, tempos, tracks, unmatched, signature, pickup);
    }

    /// <summary>
    /// The time signature at the start; a first bar shorter than the signature that follows it, as notation programs
    /// write a pickup, becomes the pickup in beats.
    /// </summary>
    private static (TimeSignature? Signature, double Pickup) Meter(SortedDictionary<long, TimeSignature> meters, int ppq)
    {
        if (!meters.TryGetValue(0, out var first)) return (null, 0);
        var next = meters.Where(meter => meter.Key > 0).Select(meter => (Tick: meter.Key, Signature: meter.Value)).FirstOrDefault();
        long firstBar = (long)first.Beats * 4 * ppq / first.BeatType;
        if (next.Tick == firstBar && next.Signature.BarBeats > first.BarBeats) return (next.Signature, first.BarBeats);
        return (first, 0);
    }

    /// <summary>Flattens one track to a monophonic line. Octave null chooses the smallest in-range shift.</summary>
    internal static Melody ConvertMidi(MidiScore score, int trackIndex, ChordMode mode, int? octaves, out string report)
    {
        var track = score.Tracks[trackIndex];
        if (track.Notes.Count == 0) throw new FormatException(T("This track has no pitched notes."));
        var tempos = score.Tempos;
        int ppq = score.Ppq;

        // One editor BPM, with every tempo change preserved as elapsed time.
        int bpm = Math.Clamp((int)Math.Round(60000000.0 / tempos[0]), 30, 300);
        var segments = new List<(long Tick, double Beat, double Rate)>();
        double elapsed = 0;
        foreach (var (tick, micros) in tempos)
        {
            if (segments.Count > 0) elapsed += (tick - segments[^1].Tick) * segments[^1].Rate;
            segments.Add((tick, elapsed, micros * (double)bpm / (60000000.0 * ppq)));
        }
        double BeatAt(long tick)
        {
            var part = segments.Last(s => s.Tick <= tick);
            double beat = part.Beat + (tick - part.Tick) * part.Rate;
            if (segments.Count == 1 && Math.Abs(tempos[0] - 60000000.0 / bpm) <= 0.5)
                beat = tick / (double)ppq;
            return Math.Round(beat, 8);
        }

        var groups = track.Notes.GroupBy(n => n.Start).OrderBy(g => g.Key).ToArray();
        var line = new List<(long Start, long End, int Pitch)>();
        int represented = 0;
        for (int g = 0; g < groups.Length && line.Count < 96; g++)
        {
            long next = g + 1 < groups.Length ? groups[g + 1].Key : long.MaxValue;
            int[] pitches = groups[g].Select(n => n.Pitch).Distinct().OrderBy(p => p).ToArray();
            long finish = Math.Min(groups[g].Max(n => n.End), next);
            long slice = (finish - groups[g].Key) / pitches.Length;
            if (mode == ChordMode.Arpeggio && pitches.Length > 1 && slice >= Math.Max(1, ppq / 8))
            {
                // Ascending broken chord inside the chord's own time span.
                for (int k = 0; k < pitches.Length && line.Count < 96; k++)
                    line.Add((groups[g].Key + k * slice, k == pitches.Length - 1 ? finish : groups[g].Key + (k + 1) * slice, pitches[k]));
                represented += groups[g].Count();
                continue;
            }
            int chosen = mode == ChordMode.Lowest ? pitches[0] : pitches[^1];
            line.Add((groups[g].Key, groups[g].Where(n => n.Pitch == chosen).Max(n => n.End), chosen));
            represented++;
        }

        int shift = octaves.HasValue ? octaves.Value * 12 : PitchRange.BestShift(line.Select(n => n.Pitch).ToList());
        var melody = new Melody { Bpm = bpm, TimeSignature = score.Signature ?? TimeSignature.Common, Pickup = score.Pickup };
        double cursor = 0;
        int clipped = 0, folded = 0;
        for (int i = 0; i < line.Count; i++)
        {
            var ev = line[i];
            long end = ev.End;
            if (i + 1 < line.Count && end > line[i + 1].Start)
            {
                end = line[i + 1].Start;
                clipped++;
            }
            double start = BeatAt(ev.Start);
            double stop = BeatAt(end);
            if (stop - start < 0.0001) throw new FormatException(T("MIDI attacks are too close to represent accurately."));
            if (start > cursor + 1e-8) melody.Notes.Add(new Note("R", 0, Math.Round(start - cursor, 8)));
            int midi = ev.Pitch + shift;
            int placed = PitchRange.Fold(midi);
            if (placed != midi) folded++;
            melody.Notes.Add(new Note(NoteMap[placed % 12], placed / 12 - 1, Math.Round(stop - start, 8)));
            cursor = stop;
        }
        // Keep a short final rest from the end-of-track marker, capped so stray tails cannot stall the buzzer.
        double tail = Math.Min(8, BeatAt(track.End) - cursor);
        if (line.Count == groups.Length && tail >= 0.0001)
            melody.Notes.Add(new Note("R", 0, Math.Round(tail, 8)));
        melody.Validate(false);

        var messages = new List<string>();
        int total = score.Tracks.Sum(t => t.Notes.Count + t.Drums) + score.Unmatched;
        if (total - represented > 0) messages.Add(F("{0} omitted · other tracks, drums, chords", total - represented));
        if (line.Count >= 96 && represented < track.Notes.Count) messages.Add(T("trimmed to the first 96 notes"));
        if (clipped > 0) messages.Add(F("{0} overlaps shortened", clipped));
        if (shift != 0) messages.Add(F("moved {0:+0;-0} octave(s)", shift / 12));
        if (folded > 0) messages.Add(F("{0} octave shifts", folded));
        if (tempos.Count > 1) messages.Add(F("{0} tempo changes preserved as durations", tempos.Count - 1));
        report = string.Join("; ", messages);
        return melody;
    }

    /// <summary>Nokia RTTTL text. Durations without an RTTTL value are rounded to the nearest one.</summary>
    public static string ToRtttl(Melody melody, string name, out int approximated)
    {
        melody.Validate(false);
        var options = new[] { 1, 2, 4, 8, 16, 32 }
            .SelectMany(d => new[] { (Value: d, Dot: false, Beats: 4.0 / d), (Value: d, Dot: true, Beats: 6.0 / d) })
            .ToArray();
        var picks = melody.Notes.Select(n => options.OrderBy(o => Math.Abs(o.Beats - n.Beats)).ThenBy(o => o.Dot).First()).ToArray();
        approximated = melody.Notes.Where((n, i) => Math.Abs(picks[i].Beats - n.Beats) > 1e-6).Count();
        int defaultDuration = picks.GroupBy(p => p.Value).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;
        int defaultOctave = melody.Notes.Where(n => !n.IsRest).Select(n => n.Octave)
            .GroupBy(o => o).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.Key).DefaultIfEmpty(5).First();
        string title = new string((name ?? "").Where(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '_' or '-').ToArray()).Trim();
        if (title.Length == 0) title = "PrintMelody";
        if (title.Length > 20) title = title[..20].Trim();
        var tokens = melody.Notes.Select((n, i) =>
        {
            string duration = picks[i].Value == defaultDuration ? "" : picks[i].Value.ToString(CultureInfo.InvariantCulture);
            string pitch = n.IsRest ? "p" : n.Name.ToLowerInvariant();
            string octave = n.IsRest || n.Octave == defaultOctave ? "" : n.Octave.ToString(CultureInfo.InvariantCulture);
            return duration + pitch + octave + (picks[i].Dot ? "." : "");
        });
        return $"{title}:d={defaultDuration},o={defaultOctave},b={melody.Bpm}:{string.Join(",", tokens)}";
    }

    /// <summary>Keeps the rhythm, the bars and the melody's own pitch set; moves some inner notes by one or two steps.</summary>
    public static Melody Vary(Melody source, int seed = -1)
    {
        source.Validate(false);
        var rng = seed >= 0 ? new Random(seed) : new Random();
        static int Midi(Note n) => 12 * (n.Octave + 1) + Array.IndexOf(Melody.NoteNames, n.Name.ToUpperInvariant());
        var pitched = source.Notes.Select((n, i) => (Note: n, Index: i)).Where(x => !x.Note.IsRest).ToArray();
        if (pitched.Length < 3) throw new InvalidDataException(T("A variation needs at least three notes."));
        var classes = pitched.Select(x => Midi(x.Note) % 12).ToHashSet();
        int low = Math.Max(60, pitched.Min(x => Midi(x.Note)) - 5);
        int high = Math.Min(96, pitched.Max(x => Midi(x.Note)) + 5);
        int[] ladder = Enumerable.Range(low, high - low + 1).Where(m => classes.Contains(m % 12)).ToArray();
        var notes = source.Notes.ToList();
        bool changed = false;
        for (int attempt = 0; attempt < 8 && !changed; attempt++)
        {
            for (int k = 1; k < pitched.Length - 1; k++)
            {
                if (rng.NextDouble() > 0.55) continue;
                int at = Array.IndexOf(ladder, Midi(pitched[k].Note));
                int step = rng.Next(1, 3) * (rng.Next(2) == 0 ? -1 : 1);
                int midi = ladder[Math.Clamp(at + step, 0, ladder.Length - 1)];
                if (midi == Midi(pitched[k].Note)) continue;
                notes[pitched[k].Index] = pitched[k].Note with { Name = NoteMap[midi % 12], Octave = midi / 12 - 1 };
                changed = true;
            }
        }
        if (!changed) throw new InvalidDataException(T("This melody has too little pitch material for a variation."));
        return new Melody { Bpm = source.Bpm, Meter = source.Meter, Pickup = source.Pickup, Notes = notes };
    }

    private static int ReadBE16(byte[] d, int off) => (d[off] << 8) | d[off + 1];
    private static int ReadBE32(byte[] d, int off) => (d[off] << 24) | (d[off + 1] << 16) | (d[off + 2] << 8) | d[off + 3];

    private static int ReadVarLen(byte[] data, ref int pos, int end)
    {
        int value = 0;
        for (int i = 0; i < 4 && pos < end; i++)
        {
            int b = data[pos++];
            value = (value << 7) | (b & 0x7F);
            if ((b & 0x80) == 0) return value;
        }
        throw new FormatException(T("Invalid MIDI variable-length field."));
    }

    /// <summary>
    /// A pickup as a time signature of its own, as notation programs write it in MIDI: 1/4 for one beat, 3/8 for one
    /// and a half. Null without a pickup or for one no such signature can hold, such as a triplet.
    /// </summary>
    private static TimeSignature? PickupSignature(double pickup)
    {
        if (pickup <= 0) return null;
        foreach (int beatType in new[] { 4, 8, 16, 32 })
        {
            double beats = pickup * beatType / 4;
            int rounded = (int)Math.Round(beats);
            if (rounded >= 1 && Math.Abs(beats - rounded) < 1e-9 && TimeSignature.IsValid(rounded, beatType))
                return new TimeSignature(rounded, beatType);
        }
        return null;
    }

    /// <summary>Format 0 MIDI, with absolute boundary rounding to avoid accumulated drift.</summary>
    public static byte[] ExportMidi(Melody melody)
    {
        melody.Validate(false);
        const int ppq = 960;
        using var track = new MemoryStream();
        int tempo = (int)Math.Round(60000000.0 / melody.Bpm);
        track.Write([0, 0xFF, 0x51, 3, (byte)(tempo >> 16), (byte)(tempo >> 8), (byte)tempo]);
        // The key signature of the sheet music, as a major key, so notation programs spell the notes as it does.
        track.Write([0, 0xFF, 0x59, 2, unchecked((byte)ScoreLayout.Key(melody)), 0]);
        // 4/4 is what a file without a time signature means; a pickup is written as a short first bar.
        var signature = melody.TimeSignature;
        var opening = PickupSignature(melody.Pickup);
        int pickupTicks = (int)Math.Round(melody.Pickup * ppq);
        void WriteMeter(TimeSignature meter) =>
            track.Write([0xFF, 0x58, 4, (byte)meter.Beats, (byte)System.Numerics.BitOperations.Log2((uint)meter.BeatType), 24, 8]);
        if (opening != null || signature != TimeSignature.Common)
        {
            track.WriteByte(0);
            WriteMeter(opening ?? signature);
        }
        bool pending = opening != null;
        int previous = 0;
        double beat = 0;
        void WriteTime(int tick)
        {
            // The bars of the time signature start where the pickup ends.
            if (pending && tick >= pickupTicks)
            {
                pending = false;
                WriteTime(pickupTicks);
                WriteMeter(signature);
            }
            int delta = tick - previous;
            if (delta < 0) throw new InvalidDataException(T("MIDI events cannot move backwards."));
            Span<byte> buffer = stackalloc byte[4];
            int p = 3;
            buffer[p] = (byte)(delta & 127);
            while ((delta >>= 7) != 0) buffer[--p] = (byte)((delta & 127) | 128);
            track.Write(buffer[p..]);
            previous = tick;
        }
        foreach (var n in melody.Notes)
        {
            int start = (int)Math.Round(beat * ppq);
            beat += n.Beats;
            if (n.IsRest) continue;
            int end = (int)Math.Round(beat * ppq);
            if (end <= start) throw new InvalidDataException(T("One note is shorter than a MIDI tick."));
            byte pitch = (byte)(12 * (n.Octave + 1) + Array.IndexOf(Melody.NoteNames, n.Name.ToUpperInvariant()));
            WriteTime(start);
            track.Write([0x90, pitch, 98]);
            WriteTime(end);
            track.Write([0x80, pitch, 0]);
        }
        WriteTime((int)Math.Round(beat * ppq));
        track.Write([0xFF, 0x2F, 0]);
        using var result = new MemoryStream();
        result.Write("MThd"u8);
        result.Write([0, 0, 0, 6, 0, 0, 0, 1, (byte)(ppq >> 8), (byte)(ppq & 255)]);
        result.Write("MTrk"u8);
        int length = (int)track.Length;
        result.Write([(byte)(length >> 24), (byte)(length >> 16), (byte)(length >> 8), (byte)length]);
        track.WriteTo(result);
        return result.ToArray();
    }

    // ---------- 3. ALGORITHMIC MUSICAL COMPOSER ----------
    public static Melody Generate(MelodyMood mood, int seed = -1)
    {
        var rng = seed >= 0 ? new Random(seed) : new Random();

        (int rootMidi, int[] scale, int bpm, double[] durations, int targetNotes) = mood switch
        {
            MelodyMood.Triumph => (72, new[] { 0, 2, 4, 7, 9, 12, 16 }, 152, new[] { 0.5, 0.5, 1.0 }, 8),
            MelodyMood.SciFi   => (74, new[] { 0, 2, 3, 6, 7, 10, 12 }, 138, new[] { 0.5, 0.25, 0.5, 0.75 }, 10),
            MelodyMood.Retro8Bit => (72, new[] { 0, 2, 4, 5, 7, 9, 11, 12 }, 176, new[] { 0.5, 0.25, 0.5 }, 12),
            MelodyMood.Alert   => (76, new[] { 0, 5, 7, 12 }, 168, new[] { 0.5, 0.5 }, 6),
            MelodyMood.Calm    => (72, new[] { 0, 2, 4, 7, 9, 12 }, 108, new[] { 1.0, 0.5, 1.5 }, 7),
            _                  => (72, new[] { 0, 2, 4, 7, 9, 12, 14 }, 162, new[] { 0.5, 0.25, 0.5 }, 10),
        };

        // Transposition variety (+0, +2, +5, or -3 semitones) while staying in C5-C6 sweet spot
        int[] trans = { 0, 2, 5, -3 };
        rootMidi = Math.Clamp(rootMidi + trans[rng.Next(trans.Length)], 68, 76);

        var melody = new Melody { Bpm = bpm };
        int scaleIdx = 0;

        for (int i = 0; i < targetNotes; i++)
        {
            // Insert tasteful rests in Alert / Retro / SciFi
            if (mood == MelodyMood.Alert && i == 2)
            {
                melody.Notes.Add(new Note("R", 0, 0.5));
            }
            else if (i > 0 && i < targetNotes - 1 && mood is MelodyMood.Retro8Bit or MelodyMood.Playful && rng.NextDouble() < 0.16)
            {
                melody.Notes.Add(new Note("R", 0, 0.5));
            }

            // Musical stepwise motion + occasional chord leap + strong cadence ending
            if (i == 0)
                scaleIdx = mood == MelodyMood.Triumph ? 0 : rng.Next(Math.Min(3, scale.Length));
            else if (i == targetNotes - 1)
                scaleIdx = mood is MelodyMood.Triumph or MelodyMood.Calm ? scale.Length - 1 : 0;
            else
            {
                int step = rng.Next(-2, 3);
                if (step == 0) step = rng.NextDouble() < 0.5 ? 1 : -1;
                scaleIdx = Math.Clamp(scaleIdx + step, 0, scale.Length - 1);
            }

            int midi = Math.Clamp(rootMidi + scale[scaleIdx], 60, 96);
            double dur = i == targetNotes - 1
                ? (mood is MelodyMood.Calm or MelodyMood.Triumph ? 1.5 : 1.0)
                : durations[rng.Next(durations.Length)];

            melody.Notes.Add(new Note(NoteMap[midi % 12], (midi / 12) - 1, dur));
        }

        return melody;
    }
}
