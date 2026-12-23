namespace PrinterMelody.Core;

/// <summary>
/// How loud the printer's buzzer is at each frequency, in dB relative to its loudest point. Used to colour
/// the Buzzer preview: every harmonic of the square wave is scaled by the gain at its own frequency.
/// </summary>
internal sealed record BuzzerProfile(double[] Hz, double[] Db, bool Measured = false, DateTimeOffset? MeasuredAt = null)
{
    /// <summary>
    /// Estimate used until a microphone calibration exists: a broad resonance centred between C5 and C6
    /// (523–1047 Hz), the range the editor already marks as the buzzer's loudest. Not a measurement.
    /// </summary>
    public static BuzzerProfile Estimated { get; } = Resonance(740, 1.1);

    public static BuzzerProfile Resonance(double centreHz, double q)
    {
        var hz = new List<double>();
        for (double f = 100; f <= 16000; f *= Math.Pow(2, 1 / 6.0)) hz.Add(Math.Round(f, 2));
        var db = hz.Select(f =>
        {
            double detune = f / centreHz - centreHz / f;
            return -10 * Math.Log10(1 + q * q * detune * detune);
        }).ToArray();
        return new BuzzerProfile(hz.ToArray(), db);
    }

    /// <summary>The frequency the buzzer plays loudest at.</summary>
    public double LoudestHz => Hz[Array.IndexOf(Db, Db.Max())];

    /// <summary>
    /// The octave of the editor's range (thirteen semitones between C4 and C7) where the buzzer is loudest on
    /// average: C5–C6 for the estimate, which is centred on F#5; the nearest to it when two are equally loud.
    /// </summary>
    public (int Low, int High) LoudestOctave()
    {
        int bestLow = MelodyCheck.SweetLow;
        double best = double.NegativeInfinity;
        for (int low = PitchRange.Lowest; low <= PitchRange.Highest - 12; low++)
        {
            double mean = Enumerable.Range(low, 13).Average(midi => GainDb(CalibrationPlan.Frequency(midi)));
            bool nearer = Math.Abs(low - MelodyCheck.SweetLow) < Math.Abs(bestLow - MelodyCheck.SweetLow);
            if (mean > best + 1e-9 || (Math.Abs(mean - best) <= 1e-9 && nearer))
            {
                best = mean;
                bestLow = low;
            }
        }
        return (bestLow, bestLow + 12);
    }

    /// <summary>
    /// Interpolated over log-frequency. Beyond the measured range the level falls by 6 dB per octave,
    /// a conservative guess for frequencies a calibration cannot reach.
    /// </summary>
    public double GainDb(double hz)
    {
        if (hz <= 0 || !double.IsFinite(hz)) return -120;
        if (hz <= Hz[0]) return Db[0] - 6 * Math.Log2(Hz[0] / hz);
        if (hz >= Hz[^1]) return Db[^1] - 6 * Math.Log2(hz / Hz[^1]);
        int upper = 1;
        while (Hz[upper] < hz) upper++;
        double t = Math.Log2(hz / Hz[upper - 1]) / Math.Log2(Hz[upper] / Hz[upper - 1]);
        return Db[upper - 1] + t * (Db[upper] - Db[upper - 1]);
    }

    public double Gain(double hz) => Math.Pow(10, GainDb(hz) / 20);

    public void Validate()
    {
        if (Hz is not { Length: >= 2 } || Db is null || Db.Length != Hz.Length)
            throw new InvalidDataException(Localizer.T("A buzzer profile needs at least two points."));
        for (int i = 0; i < Hz.Length; i++)
        {
            if (!double.IsFinite(Hz[i]) || Hz[i] < 20 || Hz[i] > 24000 || (i > 0 && Hz[i] <= Hz[i - 1]))
                throw new InvalidDataException(Localizer.T("Buzzer profile frequencies must rise from 20 Hz to 24 kHz."));
            if (!double.IsFinite(Db[i]) || Db[i] is < -90 or > 30)
                throw new InvalidDataException(Localizer.T("Buzzer profile levels must be between -90 and +30 dB."));
        }
    }
}

/// <summary>The test sweep the printer plays for a calibration: 13 tones from C4 to C7, three semitones apart.</summary>
internal sealed record CalibrationPlan(int[] Midi, double LeadSeconds, double ToneSeconds, double RestSeconds)
{
    public const int Bpm = 120;

    public static CalibrationPlan Default { get; } = new(Enumerable.Range(0, 13).Select(i => 60 + 3 * i).ToArray(), 0.5, 0.4, 0.3);

    public double Spacing => ToneSeconds + RestSeconds;

    /// <summary>How long each tone actually sounds: the script ends every note with a short silence.</summary>
    public double SoundingSeconds => ToneSeconds - ScriptGenerator.GapFor(ToneSeconds);

    public double TotalSeconds => LeadSeconds + Midi.Length * Spacing;

    public double Onset(int index) => LeadSeconds + index * Spacing;

    public static double Frequency(int midi) => 440 * Math.Pow(2, (midi - 69) / 12.0);

    public Melody ToMelody()
    {
        double beat = 60.0 / Bpm;
        var melody = new Melody { Bpm = Bpm };
        melody.Notes.Add(new Note("R", 0, LeadSeconds / beat));
        foreach (int midi in Midi)
        {
            melody.Notes.Add(new Note(Melody.NoteNames[midi % 12], midi / 12 - 1, ToneSeconds / beat));
            melody.Notes.Add(new Note("R", 0, RestSeconds / beat));
        }
        melody.Validate(allowEmpty: false);
        return melody;
    }
}

internal sealed record CalibrationPoint(double Hz, double LevelDb, double NoiseDb, double OnsetSeconds)
{
    public double SignalToNoise => LevelDb - NoiseDb;
}

/// <summary>Profile when the recording is usable; otherwise <see cref="Problem"/> says what to change.</summary>
internal sealed record CalibrationResult(BuzzerProfile? Profile, IReadOnlyList<CalibrationPoint> Points, string? Problem);

/// <summary>
/// Finds each test tone in a microphone recording of the sweep and measures its level with a Goertzel
/// filter at the tone's own frequency. Tolerates an unknown start delay and timing drift on the printer.
/// </summary>
internal static class BuzzerCalibration
{
    public const double MinimumSignalToNoise = 10;
    private const double HopSeconds = 0.01;

    public static CalibrationResult Analyze(ReadOnlySpan<float> samples, int rate, CalibrationPlan plan, DateTimeOffset? now = null)
    {
        int frameLength = (int)Math.Round(0.046 * rate);
        int hop = (int)Math.Round(HopSeconds * rate);
        int frames = (samples.Length - frameLength) / hop + 1;
        int sweepFrames = (int)Math.Ceiling(plan.TotalSeconds / HopSeconds);
        if (frames < sweepFrames)
            return new(null, [], Localizer.T("The recording is shorter than the test sweep. Try again."));

        int clipped = 0;
        foreach (float sample in samples)
            if (Math.Abs(sample) >= 0.995f) clipped++;
        if (clipped > samples.Length / 200)
            return new(null, [], Localizer.T("The microphone was overloaded. Move it a little further from the printer."));

        var window = new double[frameLength];
        for (int i = 0; i < frameLength; i++) window[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (frameLength - 1));

        int tones = plan.Midi.Length;
        var tracks = new double[tones][];
        var floors = new double[tones];
        for (int k = 0; k < tones; k++)
        {
            tracks[k] = Track(samples, rate, CalibrationPlan.Frequency(plan.Midi[k]), window, hop, frames);
            floors[k] = Math.Max(Median(tracks[k]), 1e-20);
        }

        // 1. Global start: the offset where every tone's own frequency is strongest at its expected time.
        int Centre(int k) => (int)Math.Round((plan.Onset(k) + plan.SoundingSeconds / 2) / HopSeconds - frameLength / 2.0 / hop);
        int latest = frames - sweepFrames;
        int start = 0;
        double best = double.NegativeInfinity;
        for (int offset = 0; offset <= latest; offset++)
        {
            double score = 0;
            for (int k = 0; k < tones; k++)
            {
                int at = Math.Clamp(offset + Centre(k), 0, frames - 1);
                score += Math.Log10(tracks[k][at] / floors[k] + 1e-9);
            }
            if (score > best)
            {
                best = score;
                start = offset;
            }
        }

        // 2. Each tone in turn, allowing the printer's timing to drift a little from note to note. The
        //    level is flat while the tone sounds, so its centre is the middle of the frames above halfway (in dB)
        //    between the tone and the room: the Hann frame blurs both edges equally.
        int span = Math.Max(1, (int)Math.Round(plan.SoundingSeconds * 0.6 / HopSeconds) - frameLength / hop);
        int search = (int)Math.Round(0.15 / HopSeconds);
        // A dry tone stays above the threshold for at most its length plus one frame. Anything longer is the
        // room's reverberation trailing behind it: then the rising edge, which the room cannot move, decides.
        int widest = (int)Math.Ceiling((plan.SoundingSeconds * rate + frameLength) / hop);
        int drift = 0;
        var centres = new double[tones];
        for (int k = 0; k < tones; k++)
        {
            int expected = start + Centre(k) + drift;
            int found = expected;
            double strongest = double.NegativeInfinity;
            for (int c = expected - search; c <= expected + search; c++)
            {
                double level = Mean(tracks[k], c - span / 2, span);
                if (level > strongest)
                {
                    strongest = level;
                    found = c;
                }
            }
            found = Math.Clamp(found, 0, frames - 1);
            double threshold = Math.Sqrt(Math.Max(strongest, 1e-20) * floors[k]);
            int lowest = Math.Max(0, expected - search - span), highest = Math.Min(frames - 1, expected + search + span);
            int first = found, last = found;
            while (first > lowest && tracks[k][first - 1] >= threshold) first--;
            while (last < highest && tracks[k][last + 1] >= threshold) last++;
            last = Math.Min(last, first + widest);
            centres[k] = strongest > floors[k] * 10 && tracks[k][found] >= threshold ? (first + last) / 2.0 : found;
            drift = (int)Math.Round(centres[k]) - (start + Centre(k));
        }

        // 3. Level inside each tone, noise from the frames that belong to no tone.
        int guard = (int)Math.Round(plan.SoundingSeconds / 2 / HopSeconds) + frameLength / hop + 4;
        var quiet = new bool[frames];
        for (int t = 0; t < frames; t++)
            quiet[t] = centres.All(c => Math.Abs(t - c) > guard);
        var points = new List<CalibrationPoint>();
        for (int k = 0; k < tones; k++)
        {
            double level = Mean(tracks[k], (int)Math.Round(centres[k] - span / 2.0), span);
            var silence = tracks[k].Where((_, t) => quiet[t]).ToArray();
            double noise = silence.Length > 4 ? Median(silence) : floors[k];
            double onset = (centres[k] + frameLength / 2.0 / hop) * HopSeconds - plan.SoundingSeconds / 2;
            points.Add(new CalibrationPoint(CalibrationPlan.Frequency(plan.Midi[k]), Decibels(level), Decibels(noise), onset));
        }

        var usable = points.Where(p => p.SignalToNoise >= MinimumSignalToNoise).ToArray();
        if (usable.Length < Math.Max(5, tones - 3))
            return new(null, points, Localizer.T("The test tones were too quiet for the microphone. Move it closer to the printer, keep the room quiet, and check that Windows lets desktop apps use the microphone."));
        double loudest = usable.Max(p => p.LevelDb);
        var profile = new BuzzerProfile(usable.Select(p => p.Hz).ToArray(),
            usable.Select(p => Math.Round(Math.Max(-60, p.LevelDb - loudest), 2)).ToArray(), Measured: true, MeasuredAt: now ?? DateTimeOffset.Now);
        profile.Validate();
        return new(profile, points, null);
    }

    private static double[] Track(ReadOnlySpan<float> samples, int rate, double hz, double[] window, int hop, int frames)
    {
        var track = new double[frames];
        double coefficient = 2 * Math.Cos(2 * Math.PI * hz / rate);
        for (int t = 0; t < frames; t++)
        {
            var frame = samples.Slice(t * hop, window.Length);
            double s1 = 0, s2 = 0;
            for (int i = 0; i < frame.Length; i++)
            {
                double s0 = frame[i] * window[i] + coefficient * s1 - s2;
                s2 = s1;
                s1 = s0;
            }
            track[t] = Math.Max(s1 * s1 + s2 * s2 - coefficient * s1 * s2, 0);
        }
        return track;
    }

    private static double Mean(double[] values, int first, int count)
    {
        double sum = 0;
        int used = 0;
        for (int i = Math.Max(0, first); i < Math.Min(values.Length, first + count); i++)
        {
            sum += values[i];
            used++;
        }
        return used == 0 ? 0 : sum / used;
    }

    private static double Median(double[] values)
    {
        if (values.Length == 0) return 0;
        var sorted = values.ToArray();
        Array.Sort(sorted);
        return sorted[sorted.Length / 2];
    }

    private static double Decibels(double power) => 10 * Math.Log10(Math.Max(power, 1e-20));
}
