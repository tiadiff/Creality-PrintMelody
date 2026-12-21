using System.Text;
using System.Text.RegularExpressions;
using PrinterMelody.Core;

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
public static class MelodyStudioTools
{
    private static readonly string[] NoteMap =
        { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };

    // ---------- 1. RTTTL PARSER (Nokia Ring Tone Text Transfer Language) ----------
    public static Melody ParseRtttl(string rtttl)
    {
        if (string.IsNullOrWhiteSpace(rtttl))
            throw new FormatException("RTTTL string is empty.");

        string clean = rtttl.Trim().Replace("\r", "").Replace("\n", "");
        var parts = clean.Split(':');
        if (parts.Length < 3)
            throw new FormatException("Invalid RTTTL format. Expected 'Name:d=4,o=5,b=120:notes'.");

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
            if (!m.Success) continue;

            int dur = !string.IsNullOrEmpty(m.Groups["dur"].Value) ? int.Parse(m.Groups["dur"].Value) : defaultDur;
            double beats = 4.0 / dur;
            if (m.Groups["dot1"].Value == "." || m.Groups["dot2"].Value == ".") beats *= 1.5;
            beats = Math.Max(0.25, Math.Round(beats * 4.0) / 4.0);

            string noteStr = m.Groups["note"].Value.ToUpperInvariant();
            if (noteStr == "P")
            {
                melody.Notes.Add(new Note("R", 0, beats));
                continue;
            }

            if (Array.IndexOf(Melody.NoteNames, noteStr) < 0) continue;
            int oct = !string.IsNullOrEmpty(m.Groups["oct"].Value) ? int.Parse(m.Groups["oct"].Value) : defaultOct;
            oct = Math.Clamp(oct, 4, 7);
            melody.Notes.Add(new Note(noteStr, oct, beats));
        }

        if (melody.Notes.Count == 0)
            throw new FormatException("No playable notes found in RTTTL string.");

        return melody;
    }

    // ---------- 2. STANDARD MIDI FILE (.mid) LEAD-LINE IMPORTER ----------
    public static Melody ImportMidiFile(string filePath)
    {
        byte[] data = File.ReadAllBytes(filePath);
        return ImportMidiBytes(data);
    }

    public static Melody ImportMidiBytes(byte[] data)
    {
        if (data.Length < 14 || Encoding.ASCII.GetString(data, 0, 4) != "MThd")
            throw new FormatException("Not a valid Standard MIDI File (.mid).");

        int headerLen = ReadBE32(data, 4);
        int trackCount = ReadBE16(data, 10);
        int ppq = ReadBE16(data, 12);
        if (ppq <= 0 || (ppq & 0x8000) != 0) ppq = 480;

        int pos = 8 + headerLen;
        int bpm = 120;
        var allEvents = new List<(long StartTick, long EndTick, int Midi)>();

        for (int t = 0; t < trackCount && pos + 8 <= data.Length; t++)
        {
            if (Encoding.ASCII.GetString(data, pos, 4) != "MTrk") break;
            int trackLen = ReadBE32(data, pos + 4);
            int p = pos + 8;
            int trackEnd = Math.Min(data.Length, p + trackLen);

            long tick = 0;
            int runningStatus = 0;
            var active = new Dictionary<int, long>();
            var trackNotes = new List<(long StartTick, long EndTick, int Midi)>();

            while (p < trackEnd)
            {
                tick += ReadVarLen(data, ref p, trackEnd);
                if (p >= trackEnd) break;

                byte b = data[p];
                int status;
                if ((b & 0x80) != 0)
                {
                    status = b;
                    p++;
                    if (status < 0xF0) runningStatus = status;
                }
                else
                {
                    status = runningStatus;
                }

                int type = status & 0xF0;
                if (status == 0xFF) // Meta event
                {
                    if (p >= trackEnd) break;
                    byte metaType = data[p++];
                    int len = (int)ReadVarLen(data, ref p, trackEnd);
                    if (metaType == 0x51 && len == 3 && p + 3 <= trackEnd)
                    {
                        int usPerQuarter = (data[p] << 16) | (data[p + 1] << 8) | data[p + 2];
                        if (usPerQuarter > 0)
                            bpm = Math.Clamp((int)Math.Round(60_000_000.0 / usPerQuarter), 30, 300);
                    }
                    p += len;
                }
                else if (status == 0xF0 || status == 0xF7) // SysEx
                {
                    int len = (int)ReadVarLen(data, ref p, trackEnd);
                    p += len;
                }
                else if (type == 0x90) // Note On
                {
                    if (p + 2 > trackEnd) break;
                    int note = data[p++];
                    int vel = data[p++];
                    if (vel > 0)
                        active[note] = tick;
                    else if (active.Remove(note, out long start))
                        trackNotes.Add((start, Math.Max(start + 1, tick), note));
                }
                else if (type == 0x80) // Note Off
                {
                    if (p + 2 > trackEnd) break;
                    int note = data[p++];
                    p++; // velocity
                    if (active.Remove(note, out long start))
                        trackNotes.Add((start, Math.Max(start + 1, tick), note));
                }
                else if (type is 0xC0 or 0xD0)
                {
                    p += 1;
                }
                else
                {
                    p += 2;
                }
            }

            // Pick the richest track as lead melody (if multiple tracks have notes)
            if (trackNotes.Count > allEvents.Count)
                allEvents = trackNotes;

            pos = trackEnd;
        }

        if (allEvents.Count == 0)
            throw new FormatException("No note events found inside MIDI file.");

        // Convert to monophonic skyline (keep highest pitch on overlapping chords, cap to 64 notes for buzzer sanity)
        var ordered = allEvents
            .OrderBy(e => e.StartTick)
            .ThenByDescending(e => e.Midi)
            .ToList();

        var melody = new Melody { Bpm = bpm };
        double cursorBeats = 0;

        // Auto-transpose into buzzer sweet spot if median pitch is outside C4-C7
        var sortedPitches = ordered.Select(e => e.Midi).OrderBy(x => x).ToList();
        int median = sortedPitches[sortedPitches.Count / 2];
        int octaveShift = 0;
        while (median + octaveShift < 66) octaveShift += 12;
        while (median + octaveShift > 86) octaveShift -= 12;

        long lastStartTick = -1;
        foreach (var ev in ordered)
        {
            if (melody.Notes.Count >= 96) break;
            if (ev.StartTick == lastStartTick) continue; // skyline chord filter
            lastStartTick = ev.StartTick;

            double startBeats = Math.Round((ev.StartTick / (double)ppq) * 4.0) / 4.0;
            double durBeats = Math.Max(0.25, Math.Round(((ev.EndTick - ev.StartTick) / (double)ppq) * 4.0) / 4.0);
            if (startBeats < cursorBeats) continue;

            double gap = startBeats - cursorBeats;
            if (gap >= 0.25)
                melody.Notes.Add(new Note("R", 0, Math.Round(gap, 4)));

            int midi = Math.Clamp(ev.Midi + octaveShift, 60, 96);
            melody.Notes.Add(new Note(NoteMap[midi % 12], (midi / 12) - 1, Math.Min(durBeats, 4.0)));
            cursorBeats = startBeats + Math.Min(durBeats, 4.0);
        }

        return melody;
    }

    private static int ReadBE16(byte[] d, int off) => (d[off] << 8) | d[off + 1];
    private static int ReadBE32(byte[] d, int off) => (d[off] << 24) | (d[off + 1] << 16) | (d[off + 2] << 8) | d[off + 3];

    private static long ReadVarLen(byte[] d, ref int p, int end)
    {
        long value = 0;
        while (p < end)
        {
            byte b = d[p++];
            value = (value << 7) | (uint)(b & 0x7F);
            if ((b & 0x80) == 0) break;
        }
        return value;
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
