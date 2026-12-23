using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.Core;

/// <summary>
/// Keys played live against the metronome, one at a time as on the buzzer: a new key ends the note before it.
/// Times are seconds from the first click as it was heard. A count-in in the bars of the slot's time signature
/// comes first, and a note played during it is kept as a pickup. <see cref="Place"/> puts the take on a grid,
/// again for every grid asked, with the time signature and the pickup that keep its bars on the clicks.
/// </summary>
internal sealed class LiveTake(int bpm, TimeSignature signature)
{
    public LiveTake(int bpm) : this(bpm, TimeSignature.Common)
    {
    }

    /// <summary>The time signature the clicks count and the take is written in.</summary>
    public TimeSignature Signature { get; } = signature;

    /// <summary>The clicks before the take: whole bars of the time signature, as <see cref="CountIn"/> counts them.</summary>
    public int CountInBeats { get; } = CountIn(signature);

    /// <summary>How long a take can last after the count-in.</summary>
    public const double MaxSeconds = 60;

    private readonly List<TimedPitch> _notes = [];
    private int _held = -1;
    private double _heldSince;

    public int Bpm { get; } = bpm;

    public double BeatSeconds => 60.0 / Bpm;

    /// <summary>When the take stops by itself: after the count-in and <see cref="MaxSeconds"/>.</summary>
    public double EndSeconds => CountInBeats * BeatSeconds + MaxSeconds;

    /// <summary>The keys ended so far, without the one still held.</summary>
    public int Count => _notes.Count;

    /// <summary>
    /// Whole beats of clicks before the take: the fewest whole bars that last at least three beats and end on a
    /// click, so 4 in 4/4, 3 in 3/4 and 6/8, 4 in 2/4 and 9 in 9/8; four beats when no such count of at most twelve
    /// beats exists, as in 13/16.
    /// </summary>
    public static int CountIn(TimeSignature signature)
    {
        for (int bars = 1; bars <= 12; bars++)
        {
            double beats = bars * signature.BarBeats;
            if (beats > 12 + 1e-9) break;
            if (beats >= 3 - 1e-9 && Math.Abs(beats - Math.Round(beats)) < 1e-9) return (int)Math.Round(beats);
        }
        return 4;
    }

    /// <summary>The bar and beat of a position after the count-in, from 1, as the recording shows them.</summary>
    public (int Bar, int Beat) BarAndBeat(double beat)
    {
        double length = Signature.BarBeats;
        int bar = (int)Math.Floor(beat / length + 1e-9);
        return (bar + 1, (int)Math.Floor(beat - bar * length + 1e-9) + 1);
    }

    /// <summary>Whether a beat after the count-in starts a bar of the time signature.</summary>
    public bool IsBarStart(double beat) => StartsBar(Signature, beat);

    /// <summary>Whether a beat counted from a downbeat starts a bar: every bar length before or after it.</summary>
    public static bool StartsBar(TimeSignature signature, double beat)
    {
        double bars = beat / signature.BarBeats;
        return Math.Abs(bars - Math.Round(bars)) * signature.BarBeats < 1e-6;
    }

    /// <summary>Beats from the downbeat after the count-in; negative during the count-in.</summary>
    public double BeatAt(double seconds) => seconds / BeatSeconds - CountInBeats;

    /// <summary>A key goes down: the note still sounding ends here.</summary>
    public void Press(int pitch, double seconds)
    {
        // The UI timer can run late. Bound the musical data, not just the on-screen counter.
        End(seconds);
        if (seconds >= EndSeconds) return;
        _held = pitch;
        _heldSince = Math.Max(0, seconds);
    }

    /// <summary>Ends the note of this key; a key let go after a newer one took over changes nothing.</summary>
    public void Release(int pitch, double seconds)
    {
        if (pitch != _held) return;
        _notes.Add(new TimedPitch(_held, _heldSince, Math.Clamp(seconds, _heldSince, EndSeconds)));
        _held = -1;
    }

    /// <summary>Ends the take: a key still held ends now.</summary>
    public void End(double seconds)
    {
        if (_held >= 0) Release(_held, seconds);
    }

    /// <summary>The keys played so far in beats from the downbeat; a key still held lasts until <paramref name="now"/>.</summary>
    public IReadOnlyList<(int Pitch, double Start, double End)> Played(double now)
    {
        var played = _notes.Select(note => (note.Pitch, BeatAt(note.Start), BeatAt(note.End))).ToList();
        if (_held >= 0) played.Add((_held, BeatAt(_heldSince), BeatAt(Math.Clamp(now, _heldSince, EndSeconds))));
        return played;
    }

    /// <summary>
    /// Place again from the raw key times, relative to the downbeat after the count-in. The melody starts on its
    /// first note, so its pickup is what lies between that note and the next bar line of the clicks.
    /// </summary>
    public QuantizedMelody Place(double gridBeats)
    {
        if (_notes.Count == 0)
            return QuantizedMelody.Missing(T("No notes were played. Press Record, wait for the bar of count-in, then play along with the clicks."));
        var placed = NoteTiming.Place(_notes, Bpm, gridBeats, CountInBeats * BeatSeconds, fitRange: false);
        if (placed.Melody is { } melody)
        {
            double length = Signature.BarBeats;
            double pickup = Math.Round(((-placed.StartBeats % length) + length) % length * 960) / 960;
            melody.TimeSignature = Signature;
            melody.Pickup = pickup < length - 1e-9 ? pickup : 0;
        }
        return placed;
    }
}
