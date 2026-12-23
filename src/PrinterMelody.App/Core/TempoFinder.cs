namespace PrinterMelody.Core;

/// <summary>A steady pulse found in note attacks: a tempo and the coarsest grid on which they fall.</summary>
internal readonly record struct TempoGuess(int Bpm, double GridBeats);

/// <summary>
/// Suggests a tempo for transcribed attacks. The tatum is the longest step on which nearly every attack falls
/// (within 18 % of the step and at most 50 ms), unless a half or a third of it puts more attacks on the grid.
/// The tatum becomes the beat or a binary subdivision of it, whichever tempo is closest to 115 BPM; a triplet
/// grid is used only when no binary reading lies between 50 and 200 BPM. A rhythm that can be counted in
/// several ways, such as a run of equal notes, gets one of its readings, on which every attack still lands.
/// </summary>
internal static class TempoFinder
{
    public const int MinimumAttacks = 6;
    private const double LongestStep = 1.2, ShortestStep = 0.08, MinimumSpan = 1.2;

    private static readonly (int PerBeat, double Grid, bool Binary)[] Readings =
        [(1, 1, true), (2, 0.5, true), (4, 0.25, true), (8, 0.125, true), (3, 1.0 / 3, false), (6, 1.0 / 6, false)];

    private readonly record struct StepFit(double Loss, int Fitting, long Span, int Rising);

    /// <summary>Null when the attacks are too few, too short or too irregular to suggest anything.</summary>
    public static TempoGuess? Estimate(IReadOnlyList<TimedPitch> notes)
    {
        if (notes.Count < MinimumAttacks) return null;
        double[] starts = notes.Select(note => note.Start).ToArray();
        if (starts[^1] - starts[0] < MinimumSpan) return null;
        // A few attacks may miss the grid, such as a grace note or a detection error, but fewer in short phrases.
        double limit = starts.Length <= 7 ? 0.08 : starts.Length <= 11 ? 0.13 : 0.21;
        for (double step = LongestStep; step >= ShortestStep; step *= 0.9975)
        {
            if (Fit(starts, step).Loss > limit) continue;
            double tatum = Settle(starts, step, limit);
            var fit = Fit(starts, tatum);
            if (fit.Span >= 4 && fit.Rising >= 0.85 * (starts.Length - 1)) return Read(tatum);
        }
        return null;
    }

    /// <summary>The best fit just below a fitting step, then any finer subdivision that puts more attacks on it.</summary>
    private static double Settle(double[] starts, double step, double limit)
    {
        double tatum = Nearest(starts, step);
        var fit = Fit(starts, tatum);
        for (bool finer = true; finer;)
        {
            finer = false;
            foreach (int divisor in (ReadOnlySpan<int>)[2, 3])
            {
                double candidate = Nearest(starts, tatum / divisor * 1.02);
                var candidateFit = Fit(starts, candidate);
                if (candidate < ShortestStep * 0.98 || candidateFit.Loss > limit || candidateFit.Fitting <= fit.Fitting) continue;
                (tatum, fit, finer) = (candidate, candidateFit, true);
                break;
            }
        }
        return tatum;
    }

    // Searching from long steps down, the first one that fits is only the edge of its basin.
    private static double Nearest(double[] starts, double step)
    {
        double best = step, bestLoss = Fit(starts, step).Loss;
        for (double near = step * 0.999; near >= step * 0.96; near *= 0.999)
        {
            double loss = Fit(starts, near).Loss;
            if (loss < bestLoss) (best, bestLoss) = (near, loss);
        }
        return best;
    }

    /// <summary>
    /// The grid's phase is the circular mean of the attacks; each attack then costs its squared distance to the
    /// nearest grid line in tolerances, at most 1, so a single stray attack cannot outweigh the rest.
    /// </summary>
    private static StepFit Fit(double[] starts, double step)
    {
        double sin = 0, cos = 0;
        foreach (double start in starts)
        {
            double angle = 2 * Math.PI * (start - starts[0]) / step;
            sin += Math.Sin(angle);
            cos += Math.Cos(angle);
        }
        double offset = Math.Atan2(sin, cos) / (2 * Math.PI);
        double tolerance = Math.Min(0.05, 0.18 * step);
        double loss = 0;
        int fitting = 0, rising = 0;
        long first = 0, previous = 0;
        for (int i = 0; i < starts.Length; i++)
        {
            double position = (starts[i] - starts[0]) / step - offset;
            long index = (long)Math.Round(position, MidpointRounding.ToEven);
            double error = Math.Abs(position - index) * step / tolerance;
            loss += Math.Min(error * error, 1);
            if (error <= 1) fitting++;
            if (i == 0) first = index;
            else if (index > previous) rising++;
            previous = index;
        }
        return new StepFit(loss / starts.Length, fitting, previous - first, rising);
    }

    private static TempoGuess? Read(double tatum)
    {
        TempoGuess? best = null;
        double bestCost = double.PositiveInfinity;
        foreach (var (perBeat, grid, binary) in Readings)
        {
            double bpm = 60 / (perBeat * tatum);
            if (bpm is < 50 or > 200) continue;
            double cost = Math.Abs(Math.Log2(bpm / 115)) + (binary ? 0 : 0.6);
            if (cost < bestCost) (best, bestCost) = (new TempoGuess((int)Math.Round(bpm), grid), cost);
        }
        return best;
    }
}
