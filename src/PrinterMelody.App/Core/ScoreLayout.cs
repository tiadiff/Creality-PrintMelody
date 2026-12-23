namespace PrinterMelody.Core;

/// <summary>A written note or rest inside one bar, in 1/960 of a quarter note; Tuplet is 3 or 5 under a bracket.</summary>
internal sealed record ScoreNote(int Start, int Length, int? Pitch, bool TieStop, bool TieStart, string Type, int Dots, int Tuplet)
{
    public bool TupletStart { get; init; }
    public bool TupletStop { get; init; }

    /// <summary>How many notes of the written value the tuplet takes the time of: 2 for a triplet, 4 for seven 16ths in a beat.</summary>
    public int Normal { get; init; }
    public bool WholeBar { get; init; }

    /// <summary>"sharp", "flat" or "natural" when the note shows an accidental, by the rules of its bar.</summary>
    public string? Accidental { get; init; }

    /// <summary>A black key written as the flat of the letter above, such as B-flat, instead of the sharp below.</summary>
    public bool Flat { get; init; }

    /// <summary>The place of the note among the melody's sounding notes, which decides its spelling; -1 for a rest.</summary>
    public int Source { get; init; } = -1;

    /// <summary>The written alteration: 1 for a sharp, -1 for a flat, 0 for a white key or a rest.</summary>
    public int Alter => Pitch is int pitch && Melody.NoteNames[pitch % 12].Length > 1 ? (Flat ? -1 : 1) : 0;

    public bool IsRest => Pitch == null;

    /// <summary>Flags or beams of the value: one for an eighth, two for a sixteenth, and so on.</summary>
    public int Beams => Type switch
    {
        "eighth" => 1, "16th" => 2, "32nd" => 3, "64th" => 4, "128th" => 5, _ => 0,
    };
}

/// <summary>
/// The melody written as a score in its time signature, after its pickup: notes crossing a bar line are tied, in
/// compound time such as 6/8 they show each dotted beat, a beat on thirds becomes eighth-note
/// triplets, one on fifths sixteenth-note quintuplets and notes of one free length a tuplet such as seven 16ths in the
/// time of four, the key signature and the spelling of every black key are chosen to leave the fewest signs to read,
/// and each bar shows the accidentals its key signature does not already give. The MusicXML export and the sheet music
/// view share it.
/// </summary>
internal static class ScoreLayout
{
    public const int Ticks = 960;

    // Note values in 1/960 of a quarter: plain ones (with one dot) and those of eighth-note triplets.
    private static readonly (int Ticks, string Type, int Dots)[] PlainValues =
    [
        (5760, "whole", 1), (3840, "whole", 0), (2880, "half", 1), (1920, "half", 0), (1440, "quarter", 1), (960, "quarter", 0),
        (720, "eighth", 1), (480, "eighth", 0), (360, "16th", 1), (240, "16th", 0), (180, "32nd", 1), (120, "32nd", 0),
        (90, "64th", 1), (60, "64th", 0), (30, "128th", 0),
    ];

    private static readonly (int Ticks, string Type, int Dots)[] TripletValues =
    [
        (640, "quarter", 0), (480, "eighth", 1), (320, "eighth", 0), (240, "16th", 1), (160, "16th", 0), (120, "32nd", 1), (80, "32nd", 0),
    ];

    // Sixteenth-note quintuplets: five in the time of four, one beat.
    private static readonly (int Ticks, string Type, int Dots)[] QuintupletValues =
    [
        (768, "quarter", 0), (576, "eighth", 1), (384, "eighth", 0), (192, "16th", 0),
    ];

    private enum Beat { Plain, Binary, Triplet, Quintuplet, Irregular }

    /// <summary>The staff position on the treble clef in half spaces above the middle line (B4); a sharp sits on its letter.</summary>
    public static int Step(int pitch) => Step(pitch, Melody.NoteNames[pitch % 12].Length > 1 ? 1 : 0);

    /// <summary>The staff position of a pitch written with an alteration: a sharp on the letter below, a flat on the one above.</summary>
    public static int Step(int pitch, int alter)
    {
        int natural = pitch - alter;
        return (natural / 12 - 1) * 7 + "CDEFGAB".IndexOf(Melody.NoteNames[natural % 12][0]) - (4 * 7 + 6);
    }

    // Key signatures in the order they are tried, so a tie the last note does not settle goes to fewer sharps or
    // flats, then to sharps.
    private static readonly int[] Keys = [0, 1, -1, 2, -2, 3, -3, 4, -4, 5, -5, 6, -6];

    /// <summary>What one sharp or flat of a key signature weighs against an accidental written in a bar.</summary>
    private const double SignatureWeight = 0.4;

    /// <summary>
    /// The key signature, in fifths from six flats to six sharps, that leaves the score the fewest signs to read: the
    /// accidentals its bars need, each sharp or flat of the signature weighing 0.4 of one. A tie goes to the key whose
    /// major or minor tonic the tune ends on, then to fewer sharps or flats, then to sharps.
    /// </summary>
    public static int Key(Melody melody) => Spell(Unwritten(melody, out var pitches, out _), pitches).Key;

    /// <summary>
    /// The key signature of the score and, for every note of the melody, whether its black key is written as the flat
    /// of the letter above: what the ABC export needs to spell the notes as the sheet music does.
    /// </summary>
    public static (int Key, bool[] Flats) Spelling(Melody melody)
    {
        var (key, flats) = Spell(Unwritten(melody, out var pitches, out var owners), pitches);
        var byNote = new bool[melody.Notes.Count];
        for (int i = 0; i < owners.Count; i++) byNote[owners[i]] = flats[i];
        return (key, byNote);
    }

    /// <summary>The key signature and the spelling of every sounding note that read most easily.</summary>
    private static (int Key, bool[] Flats) Spell(List<List<ScoreNote>> bars, List<int> pitches)
    {
        (int Key, bool[] Flats) best = (0, []);
        double least = double.MaxValue;
        int? last = pitches.Count > 0 ? pitches[^1] % 12 : null;
        foreach (int key in Keys)
        {
            var flats = Spelling(pitches, key);
            double signs = SignatureWeight * Math.Abs(key)
                + bars.Sum(bar => Accidentals([.. bar], key, flats).Count(note => note.Accidental != null));
            bool settles = Math.Abs(signs - least) < 1e-9 && EndsOnTonic(key, last) && !EndsOnTonic(best.Key, last);
            if (signs < least - 1e-9 || settles)
            {
                least = signs;
                best = (key, flats);
            }
        }
        return best;
    }

    /// <summary>
    /// How each sounding note is written in a key, true for a flat. A black key of the key's scale takes its sign.
    /// Another one follows the step it makes to the next note, a sharp rising a semitone and a flat falling one; else
    /// the spelling those steps gave the same pitch elsewhere; else a sharp when it rises a semitone from the note
    /// before; else the spelling nearest the other notes on the circle of fifths.
    /// </summary>
    private static bool[] Spelling(List<int> pitches, int key)
    {
        var scale = Scale(key).ToHashSet();
        var alter = new int?[pitches.Count];
        for (int i = 0; i < pitches.Count; i++)
        {
            int pitch = pitches[i], step = i + 1 < pitches.Count ? pitches[i + 1] - pitch : 0;
            if (!IsBlack(pitch)) alter[i] = 0;
            else if (scale.Contains(pitch % 12)) alter[i] = key < 0 ? -1 : 1;
            else if (step == 1 || step == -1) alter[i] = step;
        }
        // The same pitch keeps the spelling its steps gave it elsewhere.
        var votes = new int?[12];
        for (int i = 0; i < pitches.Count; i++)
        {
            if (alter[i] is int sign && sign != 0 && !scale.Contains(pitches[i] % 12))
                votes[pitches[i] % 12] = (votes[pitches[i] % 12] ?? 0) + sign;
        }
        for (int i = 0; i < pitches.Count; i++)
        {
            if (alter[i] == null && votes[pitches[i] % 12] is int vote) alter[i] = vote < 0 ? -1 : 1;
        }
        for (int i = 1; i < pitches.Count; i++)
        {
            if (alter[i] == null && pitches[i] - pitches[i - 1] == 1) alter[i] = 1;
        }
        var open = Enumerable.Range(0, pitches.Count).Where(i => alter[i] == null).ToList();
        if (open.Count > 0)
        {
            var known = Enumerable.Range(0, pitches.Count).Where(i => alter[i] != null).ToList();
            double centre = known.Count > 0 ? known.Average(i => Fifths(pitches[i], alter[i]!.Value)) : key + 2;
            for (int round = 0; round < 3; round++)
            {
                foreach (int i in open)
                    alter[i] = Math.Abs(Fifths(pitches[i], -1) - centre) < Math.Abs(Fifths(pitches[i], 1) - centre) ? -1 : 1;
                centre = Enumerable.Range(0, pitches.Count).Average(i => Fifths(pitches[i], alter[i]!.Value));
            }
        }
        return alter.Select(sign => sign == -1).ToArray();
    }

    private static bool IsBlack(int pitch) => Melody.NoteNames[pitch % 12].Length > 1;

    /// <summary>Whether a tune ending on this pitch class ends on the tonic of the major key or of its relative minor.</summary>
    private static bool EndsOnTonic(int key, int? last)
    {
        int major = (key * 7 % 12 + 12) % 12;
        return last == major || last == (major + 9) % 12;
    }

    /// <summary>A written pitch's place on the circle of fifths from C: G is 1, F -1, F sharp 6, B flat -2.</summary>
    private static int Fifths(int pitch, int alter)
    {
        int natural = ((pitch - alter) % 12 + 12) % 12;
        return (natural * 7 % 12 + 5) % 12 - 5 + 7 * alter;
    }

    /// <summary>The alteration a key signature gives a letter in every octave: 1 for F in G major, -1 for B in F major.</summary>
    public static int Signature(char letter, int key) =>
        key > 0 && "FCGDAEB".IndexOf(letter) < key ? 1 : key < 0 && "BEADGCF".IndexOf(letter) < -key ? -1 : 0;

    /// <summary>The pitch classes of a major scale with this many fifths: from the fourth degree up the circle of fifths.</summary>
    private static IEnumerable<int> Scale(int fifths) => Enumerable.Range(fifths - 1, 7).Select(position => (position * 7 % 12 + 12) % 12);

    /// <summary>
    /// The melody cut into bars of its time signature, the pickup first when it has one, each bar with its written
    /// notes and rests and the accidentals it shows.
    /// </summary>
    public static List<List<ScoreNote>> Bars(Melody melody)
    {
        var bars = Unwritten(melody, out var pitches, out _);
        var (key, flats) = Spell(bars, pitches);
        foreach (var bar in bars) Accidentals(bar, key, flats);
        return bars;
    }

    /// <summary>
    /// The bars of written values before their notes are spelled, the pitches of the sounding notes in order, and the
    /// place of each of those in the melody's notes.
    /// </summary>
    private static List<List<ScoreNote>> Unwritten(Melody melody, out List<int> pitches, out List<int> owners)
    {
        var time = ScoreTime.Of(melody);
        pitches = [];
        owners = [];
        // Boundaries are rounded once on the 1/960 grid, so lengths never drift.
        var segments = new List<(long Start, long End, int? Pitch, int Source)>();
        double beats = 0;
        long previous = 0;
        for (int index = 0; index < melody.Notes.Count; index++)
        {
            var note = melody.Notes[index];
            beats += note.Beats;
            long end = (long)Math.Round(beats * Ticks);
            if (end > previous)
            {
                int? pitch = note.IsRest ? null : 12 * (note.Octave + 1) + Array.IndexOf(Melody.NoteNames, note.Name.ToUpperInvariant());
                int source = -1;
                if (pitch is int sounding)
                {
                    source = pitches.Count;
                    pitches.Add(sounding);
                    owners.Add(index);
                }
                segments.Add((previous, end, pitch, source));
                previous = end;
            }
        }
        var bars = new List<List<ScoreNote>>();
        int first = 0;
        for (int index = 0; time.BarStart(index) < previous; index++)
        {
            long barStart = time.BarStart(index), barEnd = Math.Min(time.BarStart(index + 1), previous);
            // A pickup is written as the end of a full bar.
            int lead = time.Lead(index);
            while (first < segments.Count && segments[first].End <= barStart) first++;
            var inside = new List<(int Start, int End, int? Pitch, int Source, bool From, bool To)>();
            for (int i = first; i < segments.Count && segments[i].Start < barEnd; i++)
            {
                var (start, end, pitch, source) = segments[i];
                bool fromBefore = start < barStart;
                bool goesOn = end > barEnd;
                inside.Add(((int)(Math.Max(start, barStart) - barStart) + lead, (int)(Math.Min(end, barEnd) - barStart) + lead, pitch,
                    source, fromBefore, goesOn));
            }
            bars.Add(Pieces(inside, time.Signature, lead));
        }
        return bars;
    }

    /// <summary>
    /// One bar as written values. A beat whose notes fall on thirds is written as eighth-note triplets under one
    /// bracket, and one on fifths as sixteenth-note quintuplets, so notes are cut at its edges; other beats join
    /// freely into longer values.
    /// </summary>
    private static List<ScoreNote> Pieces(List<(int Start, int End, int? Pitch, int Source, bool From, bool To)> segments, TimeSignature signature,
        int lead)
    {
        int barTicks = signature.BarTicks;
        // A full bar of rest is one whole rest in its middle, whatever the time signature.
        if (lead == 0 && segments.Count == 1 && segments[0].Pitch == null && segments[0].Start == 0 && segments[0].End == barTicks)
            return [new ScoreNote(0, barTicks, null, false, false, "whole", 0, 0) { WholeBar = true }];

        int beatCount = (barTicks + Ticks - 1) / Ticks;
        var beats = new Beat[beatCount];
        for (int beat = 0; beat < beatCount; beat++)
        {
            int low = beat * Ticks, high = low + Ticks;
            var inside = segments.SelectMany(segment => new[] { segment.Start, segment.End })
                .Where(tick => tick > low && tick < high).Select(tick => tick - low).ToList();
            beats[beat] = inside.Count == 0 ? Beat.Plain
                : inside.All(tick => tick % 30 == 0) ? Beat.Binary
                : inside.All(tick => tick % 80 == 0) ? Beat.Triplet
                : inside.All(tick => tick % 192 == 0) ? Beat.Quintuplet
                : Beat.Irregular;
        }
        bool Divided(int beat) => beats[beat] is Beat.Triplet or Beat.Quintuplet or Beat.Irregular;

        var pieces = new List<ScoreNote>();
        foreach (var (start, end, pitch, source, from, to) in segments)
        {
            var cuts = new SortedSet<int> { start, end };
            for (int tick = (start / Ticks + 1) * Ticks; tick < end; tick += Ticks)
            {
                if (Divided(tick / Ticks - 1) || Divided(tick / Ticks)) cuts.Add(tick);
            }
            if (signature.Compound) GroupCuts(cuts, start, end, signature.GroupTicks);
            var points = cuts.ToList();
            var values = new List<(int Start, int Length, string Type, int Dots, int Tuplet)>();
            for (int i = 0; i + 1 < points.Count; i++)
                values.AddRange(Values(points[i], points[i + 1] - points[i], beats[Math.Min(beatCount - 1, points[i] / Ticks)], signature));
            for (int i = 0; i < values.Count; i++)
            {
                var value = values[i];
                pieces.Add(new ScoreNote(value.Start, value.Length, pitch,
                    TieStop: pitch != null && (i > 0 || from), TieStart: pitch != null && (i < values.Count - 1 || to),
                    value.Type, value.Dots, value.Tuplet) { Normal = value.Tuplet == 3 ? 2 : value.Tuplet == 5 ? 4 : 0, Source = source });
            }
        }

        for (int beat = 0; beat < beatCount; beat++)
        {
            if (beats[beat] is not (Beat.Triplet or Beat.Quintuplet)) continue;
            int firstPiece = pieces.FindIndex(piece => piece.Tuplet > 0 && piece.Start / Ticks == beat);
            int lastPiece = pieces.FindLastIndex(piece => piece.Tuplet > 0 && piece.Start / Ticks == beat);
            if (firstPiece < 0) continue;
            pieces[firstPiece] = pieces[firstPiece] with { TupletStart = true };
            pieces[lastPiece] = pieces[lastPiece] with { TupletStop = true };
        }
        MarkFreeTuplets(pieces);
        return pieces;
    }

    /// <summary>
    /// In compound time a note shows the dotted beat it crosses: one that starts inside a beat is cut where the next
    /// beat starts, and whole beats are kept apart from what is left of a beat at the end.
    /// </summary>
    private static void GroupCuts(SortedSet<int> cuts, int start, int end, int group)
    {
        int from = start;
        if (from % group != 0)
        {
            int next = (from / group + 1) * group;
            if (next >= end) return;
            cuts.Add(next);
            from = next;
        }
        int whole = from + (end - from) / group * group;
        if (whole > from && whole < end) cuts.Add(whole);
    }

    /// <summary>
    /// Notes of one free length sharing a beat, such as seven in a beat, become a tuplet as notation writes it: in the
    /// time of the largest power of two below their count, so seven 16ths in the time of four and nine 32nds in the
    /// time of eight. Lengths rounded on the 1/960 grid may differ by a tick or two.
    /// </summary>
    private static void MarkFreeTuplets(List<ScoreNote> pieces)
    {
        for (int i = 0; i < pieces.Count; i++)
        {
            if (!Free(pieces[i])) continue;
            int beat = pieces[i].Start / Ticks, end = i;
            while (end + 1 < pieces.Count && Free(pieces[end + 1]) && pieces[end + 1].Start / Ticks == beat
                && Math.Abs(pieces[end + 1].Length - pieces[i].Length) <= 2) end++;
            int count = end - i + 1, total = pieces[end].Start + pieces[end].Length - pieces[i].Start;
            int normal = 1 << (int)Math.Log2(count);
            var value = PlainValues.FirstOrDefault(candidate => candidate.Dots == 0 && Math.Abs(candidate.Ticks * normal - total) <= count);
            if (normal < count && value.Ticks > 0)
            {
                for (int k = i; k <= end; k++)
                {
                    pieces[k] = pieces[k] with
                    {
                        Type = value.Type, Tuplet = count, Normal = normal, TupletStart = k == i, TupletStop = k == end,
                    };
                }
            }
            i = end;
        }
    }

    /// <summary>A note outside a tuplet whose length is not the one its written value and dots stand for.</summary>
    private static bool Free(ScoreNote note) => note.Tuplet == 0 && note.Length != Nominal(note.Type, note.Dots);

    /// <summary>The length a written value stands for, in 1/960 of a quarter.</summary>
    public static int Nominal(string type, int dots)
    {
        int value = type switch
        {
            "whole" => 3840, "half" => 1920, "quarter" => 960, "eighth" => 480, "16th" => 240, "32nd" => 120, "64th" => 60, _ => 30,
        };
        return value + (dots > 0 ? value / 2 : 0);
    }

    private static IEnumerable<(int Start, int Length, string Type, int Dots, int Tuplet)> Values(int start, int length, Beat beat,
        TimeSignature signature)
    {
        if (beat == Beat.Irregular)
        {
            // Free lengths, such as septuplets, keep their exact duration under the nearest plain value.
            var near = PlainValues.FirstOrDefault(value => value.Dots == 0 && value.Ticks <= length);
            yield return (start, length, near.Type ?? "128th", 0, 0);
            yield break;
        }
        var (table, tuplet) = beat switch
        {
            Beat.Triplet => (TripletValues, 3),
            Beat.Quintuplet => (QuintupletValues, 5),
            _ => (PlainValues, 0),
        };
        // Whole beats of compound time are dotted values: a dotted quarter for one beat of 6/8, a dotted half for two.
        int group = signature.GroupTicks;
        if (tuplet == 0 && signature.Compound && start % group == 0 && length % group == 0)
            table = PlainValues.Where(value => value.Ticks % group == 0).ToArray();
        int position = start, left = length;
        while (left > 0)
        {
            var value = table.FirstOrDefault(candidate => candidate.Ticks <= left);
            if (value.Ticks == 0)
            {
                yield return (position, left, table[^1].Type, 0, 0);
                yield break;
            }
            yield return (position, value.Ticks, value.Type, value.Dots, tuplet);
            position += value.Ticks;
            left -= value.Ticks;
        }
    }

    /// <summary>
    /// Writes each note as it was spelled, a sharp or a flat for a black key. A note shows a sign only where it differs
    /// from the key signature or from an earlier note on its staff position in the bar: a natural for a letter the key
    /// alters, a sharp or flat once per bar otherwise. A tied note keeps the accidental of the note it continues, so it
    /// shows none and changes nothing.
    /// </summary>
    private static List<ScoreNote> Accidentals(List<ScoreNote> bar, int key, bool[] flats)
    {
        var shown = new Dictionary<int, int>();
        for (int i = 0; i < bar.Count; i++)
        {
            if (bar[i].Pitch is not int pitch) continue;
            bar[i] = bar[i] with { Flat = bar[i].Source >= 0 && flats[bar[i].Source], Accidental = null };
            if (bar[i].TieStop) continue;
            int alter = bar[i].Alter, step = Step(pitch, alter);
            char letter = Melody.NoteNames[(pitch - alter) % 12][0];
            int current = shown.TryGetValue(step, out int value) ? value : Signature(letter, key);
            if (current != alter) bar[i] = bar[i] with { Accidental = alter switch { 1 => "sharp", -1 => "flat", _ => "natural" } };
            shown[step] = alter;
        }
        return bar;
    }
}
