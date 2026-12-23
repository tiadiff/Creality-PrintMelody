using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.Core;

/// <summary>
/// Turns a microphone recording or a WAV selection into notes: the YIN pitch tracker (de Cheveigné and Kawahara, 2002) finds the
/// fundamental every 10 ms, steady stretches become notes, and their start and end snap to the editor's grid.
/// </summary>
internal static class HumTranscriber
{
    public const double MaxSeconds = 15;
    public const double FrameSeconds = 0.01;

    /// <summary>From a low hum to a high whistle.</summary>
    private const double LowestHz = 70, HighestHz = 2500;

    /// <summary>YIN's absolute threshold on the normalised difference: lower is stricter about what counts as pitched.</summary>
    private const double Aperiodicity = 0.15;

    /// <summary>A note must last this long; shorter pieces are glides between notes or noise.</summary>
    private const double MinimumNoteSeconds = 0.06;

    /// <summary>The pitch must stay this far from the note for <see cref="ChangeFrames"/> frames to start a new one.</summary>
    private const double ChangeSemitones = 0.75;

    private const int ChangeFrames = 4, BridgeFrames = 3;

    /// <summary>The fundamental frequency of each 10 ms frame, or 0 where nothing pitched sounds.</summary>
    public static double[] Track(ReadOnlySpan<float> samples, int rate, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        // A voice or a whistle stays well below half the rate: halving it makes the search four times faster.
        int factor = rate >= 32000 ? 2 : 1;
        var x = new float[samples.Length / factor];
        for (int i = 0; i < x.Length; i++)
        {
            float sum = 0;
            for (int k = 0; k < factor; k++) sum += samples[i * factor + k];
            x[i] = sum / factor;
        }
        double sr = rate / (double)factor;
        int window = (int)(sr * 0.025);
        int maxLag = (int)Math.Ceiling(sr / LowestHz);
        int minLag = Math.Max(2, (int)Math.Floor(sr / HighestHz));
        // Frames start every 10 ms exactly, rounded to the nearest sample, so their times never drift.
        double hop = sr * FrameSeconds;
        int frames = Math.Max(0, (int)Math.Floor((x.Length - window - maxLag - 2) / hop) + 1);
        var pitch = new double[frames];
        var rms = new double[frames];
        var difference = new double[maxLag + 2];
        var normalised = new double[maxLag + 2];
        for (int frame = 0; frame < frames; frame++)
        {
            cancellation.ThrowIfCancellationRequested();
            int start = (int)Math.Round(frame * hop);
            double energy = 0;
            for (int j = 0; j < window; j++) energy += x[start + j] * x[start + j];
            rms[frame] = Math.Sqrt(energy / window);
            if (energy <= 0) continue;

            for (int lag = 1; lag <= maxLag + 1; lag++)
            {
                double sum = 0;
                for (int j = 0; j < window; j++)
                {
                    double delta = x[start + j] - x[start + j + lag];
                    sum += delta * delta;
                }
                difference[lag] = sum;
            }
            double running = 0;
            normalised[0] = 1;
            for (int lag = 1; lag <= maxLag + 1; lag++)
            {
                running += difference[lag];
                normalised[lag] = running > 0 ? difference[lag] * lag / running : 1;
            }

            // The first dip under the threshold, followed to its bottom, is the period.
            int found = -1;
            for (int lag = minLag; lag <= maxLag; lag++)
            {
                if (normalised[lag] >= Aperiodicity) continue;
                while (lag < maxLag && normalised[lag + 1] < normalised[lag]) lag++;
                found = lag;
                break;
            }
            if (found < 0) continue;
            double a = normalised[found - 1], b = normalised[found], c = normalised[found + 1];
            double curve = a - 2 * b + c;
            double period = Math.Abs(curve) > 1e-12 ? found + 0.5 * (a - c) / curve : found;
            pitch[frame] = sr / period;
        }

        // Frames far quieter than the loudest are breath and room noise.
        double gate = Math.Max(0.002, 0.06 * (rms.Length > 0 ? rms.Max() : 0));
        for (int frame = 0; frame < frames; frame++)
            if (rms[frame] < gate) pitch[frame] = 0;
        return pitch;
    }

    /// <summary>Notes from a recording, at the editor's tempo and grid, moved by whole octaves into C4–C7.</summary>
    public static QuantizedMelody Transcribe(ReadOnlySpan<float> samples, int rate, int bpm, double gridBeats)
    {
        if (samples.Length < rate / 2)
            return QuantizedMelody.Missing(T("The recording is too short. Hum or whistle for at least a second."));
        int clipped = 0;
        foreach (float sample in samples)
            if (Math.Abs(sample) >= 0.99f) clipped++;
        if (clipped > samples.Length / 200)
            return QuantizedMelody.Missing(T("The recording is overloaded. Move away from the microphone or lower its level in Windows."));

        var notes = Detect(samples, rate);
        if (notes.Length == 0)
            return QuantizedMelody.Missing(T("No steady pitch was heard. Hum or whistle closer to the microphone, one note at a time."));
        return NoteTiming.Place(notes, bpm, gridBeats, notes[0].Start, fitRange: true, keepAll: true);
    }

    /// <summary>Keep raw times separate from the grid: moving the tempo control does not run YIN again.</summary>
    internal static TimedPitch[] Detect(ReadOnlySpan<float> samples, int rate, CancellationToken cancellation = default,
        bool bridgeDropouts = true)
    {
        double[] midi = Track(samples, rate, cancellation)
            .Select(hz => hz > 0 ? 69 + 12 * Math.Log2(hz / 440) : double.NaN).ToArray();
        // The 30 ms gaps separating repeated attacks in a buzzer WAV should not be bridged as voice dropouts.
        var notes = Segment(Smooth(midi), bridgeDropouts ? BridgeFrames : 0, cancellation);
        if (notes.Count == 0) return [];
        // Round after removing the common tuning offset to preserve intervals of a slightly off-key voice.
        double tuning = Tuning(notes.Select(note => (note.Centre, note.End - note.Start)));
        return notes.Select(note => new TimedPitch(
            (int)Math.Round(note.Centre - tuning, MidpointRounding.AwayFromZero), note.Start, note.End)).ToArray();
    }

    /// <summary>A five-frame median over pitched frames removes single-frame octave jumps.</summary>
    private static double[] Smooth(double[] midi)
    {
        var smooth = (double[])midi.Clone();
        for (int i = 0; i < midi.Length; i++)
        {
            if (double.IsNaN(midi[i])) continue;
            var near = new List<double>(5);
            for (int k = Math.Max(0, i - 2); k <= Math.Min(midi.Length - 1, i + 2); k++)
                if (!double.IsNaN(midi[k])) near.Add(midi[k]);
            smooth[i] = Median(near);
        }
        return smooth;
    }

    /// <summary>
    /// The offset, in semitones between -0.5 and 0.5, shared by the notes: their circular mean around the semitone
    /// grid, weighted by length, so 0.45 and -0.45 average to 0.5 rather than to 0.
    /// </summary>
    private static double Tuning(IEnumerable<(double Centre, double Seconds)> notes)
    {
        double sin = 0, cos = 0;
        foreach (var (centre, seconds) in notes)
        {
            double angle = 2 * Math.PI * (centre - Math.Round(centre));
            sin += seconds * Math.Sin(angle);
            cos += seconds * Math.Cos(angle);
        }
        return sin == 0 && cos == 0 ? 0 : Math.Atan2(sin, cos) / (2 * Math.PI);
    }

    /// <summary>Steady stretches of pitch, in seconds, with their median pitch in fractional semitones.</summary>
    private static List<(double Start, double End, double Centre)> Segment(double[] midi, int bridgeFrames, CancellationToken cancellation)
    {
        var notes = new List<(double Start, double End, double Centre)>();
        int i = 0;
        while (i < midi.Length)
        {
            if (double.IsNaN(midi[i]))
            {
                i++;
                continue;
            }
            int first = i;
            var values = new List<double> { midi[i++] };
            double centre = values[0];
            while (i < midi.Length)
            {
                if (double.IsNaN(midi[i]))
                {
                    // A short dropout inside a held note, such as a crackle, does not end it.
                    int resume = i;
                    while (resume < midi.Length && resume - i < bridgeFrames && double.IsNaN(midi[resume])) resume++;
                    if (resume < midi.Length && !double.IsNaN(midi[resume]) && Math.Abs(midi[resume] - centre) < ChangeSemitones)
                    {
                        i = resume;
                        continue;
                    }
                    break;
                }
                if (Math.Abs(midi[i] - centre) >= ChangeSemitones && Moved(midi, i, centre)) break;
                cancellation.ThrowIfCancellationRequested();
                values.Add(midi[i++]);
                centre = Median(values);
            }
            if ((i - first) * FrameSeconds >= MinimumNoteSeconds - 1e-9)
                notes.Add((first * FrameSeconds, i * FrameSeconds, centre));
        }
        return notes;
    }

    /// <summary>The pitch stays away from the note for the next frames: a new note, not a wobble.</summary>
    private static bool Moved(double[] midi, int from, double centre)
    {
        for (int k = from; k < Math.Min(midi.Length, from + ChangeFrames); k++)
            if (double.IsNaN(midi[k]) || Math.Abs(midi[k] - centre) < ChangeSemitones) return false;
        return true;
    }

    private static double Median(List<double> values)
    {
        var sorted = values.OrderBy(value => value).ToArray();
        int middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }
}
