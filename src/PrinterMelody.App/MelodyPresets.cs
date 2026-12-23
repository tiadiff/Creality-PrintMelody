using PrinterMelody.Core;

namespace PrinterMelody.App;

/// <summary>
/// Curated starter and iconic melodies cross-checked against online sheet-music / Arduino references.
/// Prefix "✓" = verified note-for-note against published reference.
/// Suffix "(ATT)" = contains uncertain/conflicting notes, rhythms, or polyphonic-to-mono adaptation.
/// </summary>
internal static class MelodyPresets
{
    /// <summary>An eighth-note triplet: three in one beat.</summary>
    private const double Triplet = 1.0 / 3;

    public sealed record Preset(string Name, int Bpm, Note[] Notes, bool IsUser = false, string? FilePath = null)
    {
        public string Key => FilePath == null ? "built-in:" + Name : Path.GetFullPath(FilePath).ToUpperInvariant();
        public double Duration => Notes.Sum(n => n.Beats) * 60 / Bpm;

        /// <summary>The name as people read it: without the ✓ of a verified preset or the (ATT) of an adapted one.</summary>
        public string Title => Name.Replace("✓ ", "").Replace(" (ATT)", "");

        /// <summary>The time signature as a melody file writes it: null for 4/4.</summary>
        public string? Meter { get; init; }

        /// <summary>Beats before the first full bar, for a tune that starts on an upbeat.</summary>
        public double Pickup { get; init; }

        public TimeSignature TimeSignature => TimeSignature.TryParse(Meter, out var signature) ? signature : TimeSignature.Common;
    }

    public static readonly Preset[] All =
    {
        // --- Core Printer Chimes ---
        new("✓ Startup Chime", 150, new[]
        {
            new Note("C", 5, 0.5),
            new Note("E", 5, 0.5),
            new Note("G", 5, 0.5),
            new Note("B", 5, 0.5),
            new Note("C", 6, 1.5),
        }),
        new("✓ Print Complete", 148, new[]
        {
            new Note("C", 5, 0.5),
            new Note("E", 5, 0.5),
            new Note("G", 5, 0.5),
            new Note("C", 6, 1.0),
            new Note("G", 5, 0.5),
            new Note("C", 6, 2.0),
        }),
        new("✓ Alert Double", 160, new[]
        {
            new Note("A", 5, 0.5),
            new Note("E", 5, 0.5),
            new Note("R", 0, 0.5),
            new Note("A", 5, 0.5),
            new Note("E", 5, 0.5),
        }),
        new("✓ Scale Test (C5-C6)", 140, new[]
        {
            new Note("C", 5, 0.5),
            new Note("D", 5, 0.5),
            new Note("E", 5, 0.5),
            new Note("F", 5, 0.5),
            new Note("G", 5, 0.5),
            new Note("A", 5, 0.5),
            new Note("B", 5, 0.5),
            new Note("C", 6, 1.0),
        }),

        // --- Verified Classic Presets (matched to published Arduino / Robson Couto refs) ---
        // Koji Kondo; Robson Couto's arduino-songs (MuseScore 2145), bars 1-3. His first two bars are an eighth short;
        // the fourth E and the low G are quarters as his own reprise of the motif (bars 17-18) writes them, and the
        // closing E is the quarter before bar 4's eighth rest, so the intro is three whole 4/4 bars.
        new("✓ Super Mario Intro", 200, new[]
        {
            new Note("E", 5, 0.5),
            new Note("E", 5, 0.5),
            new Note("R", 0, 0.5),
            new Note("E", 5, 0.5),
            new Note("R", 0, 0.5),
            new Note("C", 5, 0.5),
            new Note("E", 5, 1.0),
            new Note("G", 5, 1.0),
            new Note("R", 0, 1.0),
            new Note("G", 4, 1.0),
            new Note("R", 0, 1.0),
            new Note("C", 5, 1.5),
            new Note("G", 4, 0.5),
            new Note("R", 0, 1.0),
            new Note("E", 4, 1.0),
        }),
        new("✓ Nokia Classic", 180, new[]
        {
            // One octave above the reference, so most notes sit in the buzzer's loudest octave C5-C6.
            new Note("E", 6, 0.5),
            new Note("D", 6, 0.5),
            new Note("F#", 5, 1.0),
            new Note("G#", 5, 1.0),
            new Note("C#", 6, 0.5),
            new Note("B", 5, 0.5),
            new Note("D", 5, 1.0),
            new Note("E", 5, 1.0),
            new Note("B", 5, 0.5),
            new Note("A", 5, 0.5),
            new Note("C#", 5, 1.0),
            new Note("E", 5, 1.0),
            new Note("A", 5, 2.0),
        }) { Meter = "3/4" }, // Tárrega's Gran Vals, a waltz.
        new("✓ Ode to Joy", 128, new[]
        {
            new Note("E", 5, 1.0),
            new Note("E", 5, 1.0),
            new Note("F", 5, 1.0),
            new Note("G", 5, 1.0),
            new Note("G", 5, 1.0),
            new Note("F", 5, 1.0),
            new Note("E", 5, 1.0),
            new Note("D", 5, 1.0),
            new Note("C", 5, 1.0),
            new Note("C", 5, 1.0),
            new Note("D", 5, 1.0),
            new Note("E", 5, 1.0),
            new Note("E", 5, 1.5),
            new Note("D", 5, 0.5),
            new Note("D", 5, 2.0),
        }),
        new("✓ Imperial March (Star Wars)", 104, new[]
        {
            // One octave above the reference, so most notes sit in the buzzer's loudest octave C5-C6.
            new Note("G", 5, 1.0),
            new Note("G", 5, 1.0),
            new Note("G", 5, 1.0),
            new Note("D#", 5, 0.75),
            new Note("A#", 5, 0.25),
            new Note("G", 5, 1.0),
            new Note("D#", 5, 0.75),
            new Note("A#", 5, 0.25),
            new Note("G", 5, 2.0),
            new Note("D", 6, 1.0),
            new Note("D", 6, 1.0),
            new Note("D", 6, 1.0),
            new Note("D#", 6, 0.75),
            new Note("A#", 5, 0.25),
            new Note("F#", 5, 1.0),
            new Note("D#", 5, 0.75),
            new Note("A#", 5, 0.25),
            new Note("G", 5, 2.0),
        }),
        new("✓ Tetris (Korobeiniki)", 144, new[]
        {
            new Note("E", 5, 1.0),
            new Note("B", 4, 0.5),
            new Note("C", 5, 0.5),
            new Note("D", 5, 1.0),
            new Note("C", 5, 0.5),
            new Note("B", 4, 0.5),
            new Note("A", 4, 1.0),
            new Note("A", 4, 0.5),
            new Note("C", 5, 0.5),
            new Note("E", 5, 1.0),
            new Note("D", 5, 0.5),
            new Note("C", 5, 0.5),
            new Note("B", 4, 1.5),
            new Note("C", 5, 0.5),
            new Note("D", 5, 1.0),
            new Note("E", 5, 1.0),
            new Note("C", 5, 1.0),
            new Note("A", 4, 1.0),
            new Note("A", 4, 1.0),
            new Note("R", 0, 1.0),
        }),
        new("✓ Pac-Man Start", 155, new[]
        {
            new Note("B", 4, 0.5),
            new Note("B", 5, 0.5),
            new Note("F#", 5, 0.5),
            new Note("D#", 5, 0.5),
            new Note("B", 5, 0.25),
            new Note("F#", 5, 0.75),
            new Note("D#", 5, 1.0),
            new Note("C", 5, 0.5),
            new Note("C", 6, 0.5),
            new Note("G", 5, 0.5),
            new Note("E", 5, 0.5),
            new Note("C", 6, 0.25),
            new Note("G", 5, 0.75),
            new Note("E", 5, 1.0),
            new Note("B", 4, 0.5),
            new Note("B", 5, 0.5),
            new Note("F#", 5, 0.5),
            new Note("D#", 5, 0.5),
            new Note("B", 5, 0.25),
            new Note("F#", 5, 0.75),
            new Note("D#", 5, 1.0),
            new Note("D#", 5, 0.25),
            new Note("E", 5, 0.25),
            new Note("F", 5, 0.5),
            new Note("F", 5, 0.25),
            new Note("F#", 5, 0.25),
            new Note("G", 5, 0.5),
            new Note("G", 5, 0.25),
            new Note("G#", 5, 0.25),
            new Note("A", 5, 0.5),
            new Note("B", 5, 1.0),
        }),
        new("✓ Zelda Secret Chime", 132, new[]
        {
            new Note("G", 5, 0.25),
            new Note("F#", 5, 0.25),
            new Note("D#", 5, 0.25),
            new Note("A", 4, 0.25),
            new Note("G#", 4, 0.25),
            new Note("E", 5, 0.25),
            new Note("G#", 5, 0.25),
            new Note("C", 6, 1.25),
        }),
        new("✓ Happy Birthday", 126, new[]
        {
            // In F major, five semitones above the reference's C major, so every note sits in the buzzer's loudest
            // octave C5-C6.
            new Note("C", 5, 0.75),
            new Note("C", 5, 0.25),
            new Note("D", 5, 1.0),
            new Note("C", 5, 1.0),
            new Note("F", 5, 1.0),
            new Note("E", 5, 2.0),
            new Note("C", 5, 0.75),
            new Note("C", 5, 0.25),
            new Note("D", 5, 1.0),
            new Note("C", 5, 1.0),
            new Note("G", 5, 1.0),
            new Note("F", 5, 2.0),
            new Note("C", 5, 0.75),
            new Note("C", 5, 0.25),
            new Note("C", 6, 1.0),
            new Note("A", 5, 1.0),
            new Note("F", 5, 1.0),
            new Note("E", 5, 1.0),
            new Note("D", 5, 1.0), // Held by a fermata when sung; a quarter keeps the bars in 3/4.
            new Note("A#", 5, 0.75),
            new Note("A#", 5, 0.25),
            new Note("A", 5, 1.0),
            new Note("F", 5, 1.0),
            new Note("G", 5, 1.0),
            new Note("F", 5, 2.0),
        }) { Meter = "3/4", Pickup = 1 },
        new("✓ Jingle Bells", 142, new[]
        {
            new Note("E", 5, 0.5),
            new Note("E", 5, 0.5),
            new Note("E", 5, 1.0),
            new Note("E", 5, 0.5),
            new Note("E", 5, 0.5),
            new Note("E", 5, 1.0),
            new Note("E", 5, 0.5),
            new Note("G", 5, 0.5),
            new Note("C", 5, 0.75),
            new Note("D", 5, 0.25),
            new Note("E", 5, 2.0),
            new Note("F", 5, 0.5),
            new Note("F", 5, 0.5),
            new Note("F", 5, 0.75),
            new Note("F", 5, 0.25),
            new Note("F", 5, 0.5),
            new Note("E", 5, 0.5),
            new Note("E", 5, 0.5),
            new Note("E", 5, 0.25),
            new Note("E", 5, 0.25),
            new Note("E", 5, 0.5),
            new Note("D", 5, 0.5),
            new Note("D", 5, 0.5),
            new Note("E", 5, 0.5),
            new Note("D", 5, 1.0),
            new Note("G", 5, 1.0),
        }),
        // Public domain carol; matched to the ABC of the Milwaukee Irish Fest School of Music, one octave up.
        new("✓ We Wish You a Merry Christmas", 168, new[]
        {
            new Note("D", 5, 1.0),
            new Note("G", 5, 1.0),
            new Note("G", 5, 0.5),
            new Note("A", 5, 0.5),
            new Note("G", 5, 0.5),
            new Note("F#", 5, 0.5),
            new Note("E", 5, 1.0),
            new Note("E", 5, 1.0),
            new Note("E", 5, 1.0),
            new Note("A", 5, 1.0),
            new Note("A", 5, 0.5),
            new Note("B", 5, 0.5),
            new Note("A", 5, 0.5),
            new Note("G", 5, 0.5),
            new Note("F#", 5, 1.0),
            new Note("D", 5, 1.0),
            new Note("D", 5, 1.0),
            new Note("B", 5, 1.0),
            new Note("B", 5, 0.5),
            new Note("C", 6, 0.5),
            new Note("B", 5, 0.5),
            new Note("A", 5, 0.5),
            new Note("G", 5, 1.0),
            new Note("E", 5, 1.0),
            new Note("D", 5, 0.5),
            new Note("D", 5, 0.5),
            new Note("E", 5, 1.0),
            new Note("A", 5, 1.0),
            new Note("F#", 5, 1.0),
            new Note("G", 5, 2.0),
        }) { Meter = "3/4", Pickup = 1 },
        // Gruber, 1818; matched to the Open Hymnal ABC ('Lutheran Worship'), first four bars, one octave up.
        new("✓ Silent Night", 84, new[]
        {
            new Note("F", 5, 0.75),
            new Note("G", 5, 0.25),
            new Note("F", 5, 0.5),
            new Note("D", 5, 1.5),
            new Note("F", 5, 0.75),
            new Note("G", 5, 0.25),
            new Note("F", 5, 0.5),
            new Note("D", 5, 1.5),
            new Note("C", 6, 1.0),
            new Note("C", 6, 0.5),
            new Note("A", 5, 1.5),
            new Note("A#", 5, 1.0),
            new Note("A#", 5, 0.5),
            new Note("F", 5, 1.5),
        }) { Meter = "6/8" },
        // Petzold, BWV Anh. 114; matched to Robson Couto's arduino-songs (MuseScore 1456391): bars 9-16, the opening
        // phrase with its closing cadence, one octave up.
        new("✓ Minuet in G", 140, new[]
        {
            new Note("D", 6, 1.0), new Note("G", 5, 0.5), new Note("A", 5, 0.5), new Note("B", 5, 0.5), new Note("C", 6, 0.5),
            new Note("D", 6, 1.0), new Note("G", 5, 1.0), new Note("G", 5, 1.0),
            new Note("E", 6, 1.0), new Note("C", 6, 0.5), new Note("D", 6, 0.5), new Note("E", 6, 0.5), new Note("F#", 6, 0.5),
            new Note("G", 6, 1.0), new Note("G", 5, 1.0), new Note("G", 5, 1.0),
            new Note("C", 6, 1.0), new Note("D", 6, 0.5), new Note("C", 6, 0.5), new Note("B", 5, 0.5), new Note("A", 5, 0.5),
            new Note("B", 5, 1.0), new Note("C", 6, 0.5), new Note("B", 5, 0.5), new Note("A", 5, 0.5), new Note("G", 5, 0.5),
            new Note("A", 5, 1.0), new Note("B", 5, 0.5), new Note("A", 5, 0.5), new Note("G", 5, 0.5), new Note("F#", 5, 0.5),
            new Note("G", 5, 3.0),
        }) { Meter = "3/4" },
        // English traditional; matched to Robson Couto's arduino-songs (MuseScore 1396946): the eight-bar first phrase
        // in 6/8 after its eighth-note upbeat, one octave up.
        new("✓ Greensleeves", 100, new[]
        {
            new Note("G", 5, 0.5),
            new Note("A#", 5, 1.0), new Note("C", 6, 0.5), new Note("D", 6, 0.75), new Note("D#", 6, 0.25), new Note("D", 6, 0.5),
            new Note("C", 6, 1.0), new Note("A", 5, 0.5), new Note("F", 5, 0.75), new Note("G", 5, 0.25), new Note("A", 5, 0.5),
            new Note("A#", 5, 1.0), new Note("G", 5, 0.5), new Note("G", 5, 0.75), new Note("F#", 5, 0.25), new Note("G", 5, 0.5),
            new Note("A", 5, 1.0), new Note("F#", 5, 0.5), new Note("D", 5, 1.0), new Note("G", 5, 0.5),
            new Note("A#", 5, 1.0), new Note("C", 6, 0.5), new Note("D", 6, 0.75), new Note("D#", 6, 0.25), new Note("D", 6, 0.5),
            new Note("C", 6, 1.0), new Note("A", 5, 0.5), new Note("F", 5, 0.75), new Note("G", 5, 0.25), new Note("A", 5, 0.5),
            new Note("A#", 5, 0.75), new Note("A", 5, 0.25), new Note("G", 5, 0.5), new Note("F#", 5, 0.75), new Note("E", 5, 0.25), new Note("F#", 5, 0.5),
            new Note("G", 5, 3.0),
        }) { Meter = "6/8", Pickup = 0.5 },
        // Brahms, Wiegenlied op. 49 no. 4; matched to the flutetunes.com score and MIDI that Robson Couto's
        // arduino-songs cites (he writes the upbeat as two quarters, the score as two eighths): the first phrase in
        // 3/4, one octave up, at 104 BPM instead of 76 so it stays under 15 s, and the closing E-flat held a whole bar.
        new("✓ Brahms' Lullaby", 104, new[]
        {
            new Note("G", 5, 0.5), new Note("G", 5, 0.5),
            new Note("A#", 5, 1.5), new Note("G", 5, 0.5), new Note("G", 5, 1.0),
            new Note("A#", 5, 1.0), new Note("R", 0, 1.0), new Note("G", 5, 0.5), new Note("A#", 5, 0.5),
            new Note("D#", 6, 1.0), new Note("D", 6, 1.5), new Note("C", 6, 0.5),
            new Note("C", 6, 1.0), new Note("A#", 5, 1.0), new Note("F", 5, 0.5), new Note("G", 5, 0.5),
            new Note("G#", 5, 1.0), new Note("F", 5, 1.0), new Note("F", 5, 0.5), new Note("G", 5, 0.5),
            new Note("G#", 5, 1.0), new Note("R", 0, 1.0), new Note("F", 5, 0.5), new Note("G#", 5, 0.5),
            new Note("D", 6, 0.5), new Note("C", 6, 0.5), new Note("A#", 5, 1.0), new Note("D", 6, 1.0),
            new Note("D#", 6, 3.0),
        }) { Meter = "3/4", Pickup = 1 },
        // Traditional Scottish, words by Burns (1788); matched note for note to the melody track of the flutetunes.com
        // score and MIDI: the first verse in 4/4 after its one-beat upbeat, one octave up, at 132 BPM instead of 96 so
        // it stays under 15 s.
        new("✓ Auld Lang Syne", 132, new[]
        {
            new Note("D", 5, 1.0),
            new Note("G", 5, 1.5), new Note("G", 5, 0.5), new Note("G", 5, 1.0), new Note("B", 5, 1.0),
            new Note("A", 5, 1.5), new Note("G", 5, 0.5), new Note("A", 5, 1.0), new Note("B", 5, 1.0),
            new Note("G", 5, 1.5), new Note("G", 5, 0.5), new Note("B", 5, 1.0), new Note("D", 6, 1.0),
            new Note("E", 6, 3.0), new Note("E", 6, 1.0),
            new Note("D", 6, 1.5), new Note("B", 5, 0.5), new Note("B", 5, 1.0), new Note("G", 5, 1.0),
            new Note("A", 5, 1.5), new Note("G", 5, 0.5), new Note("A", 5, 1.0), new Note("B", 5, 1.0),
            new Note("G", 5, 1.5), new Note("E", 5, 0.5), new Note("E", 5, 1.0), new Note("D", 5, 1.0),
            new Note("G", 5, 3.0),
        }) { Pickup = 1 },
        // Di Capua, 1898; matched note for note to the flutetunes.com score and MIDI: the refrain ('O sole mio, sta
        // 'nfronte a te), bars 34-41 in 2/4 after its eighth-note upbeat, tied over the bar lines as written, one
        // octave up at the score's 72 BPM, without the two grace notes before the last A, ending on the G of bar 41.
        new("✓ O Sole Mio", 72, new[]
        {
            new Note("D", 6, 0.5),
            new Note("D#", 6, 2.5),
            new Note("C", 6, 0.5), new Note("G", 6, 0.5), new Note("D#", 6, 0.5),
            new Note("D", 6, 1.0), new Note("D", 6, 1.5),
            new Note("B", 5, 0.5), new Note("A", 5, 0.5), new Note("G", 5, 0.5),
            new Note("D", 6, 2.5),
            new Note("B", 5, 0.5), new Note("A", 5, 0.75), new Note("F#", 5, 0.25),
            new Note("G", 5, 2.0),
        }) { Meter = "2/4", Pickup = 0.5 },
        // Denza, 1880; matched note for note to the flutetunes.com score and MIDI: the refrain (Jammo, jammo, 'ncoppa
        // jammo ja ... funiculi, funicula!), bars 36-51 in 6/8 at the score's 128 dotted quarters a minute and at its
        // pitch in E-flat major, which already sits around the buzzer's loudest octave.
        new("✓ Funiculi Funicula", 192, new[]
        {
            new Note("D", 6, 1.5), new Note("C", 6, 0.5), new Note("R", 0, 1.0),
            new Note("D", 6, 1.5), new Note("C", 6, 0.5), new Note("R", 0, 1.0),
            new Note("D#", 6, 1.0), new Note("D", 6, 0.5), new Note("C", 6, 1.0), new Note("D#", 6, 0.5),
            new Note("D", 6, 2.0), new Note("R", 0, 1.0),
            new Note("D", 6, 1.5), new Note("C", 6, 0.5), new Note("R", 0, 1.0),
            new Note("D", 6, 1.5), new Note("C", 6, 0.5), new Note("R", 0, 1.0),
            new Note("D#", 6, 1.0), new Note("D", 6, 0.5), new Note("C", 6, 1.0), new Note("D#", 6, 0.5),
            new Note("A#", 5, 0.5), new Note("R", 0, 0.5), new Note("G", 5, 0.5), new Note("G", 5, 1.0), new Note("G", 5, 0.5),
            new Note("G", 5, 1.0), new Note("G", 5, 0.5), new Note("G", 5, 1.0), new Note("G", 5, 0.5),
            new Note("G", 5, 1.0), new Note("G", 5, 0.5), new Note("G", 5, 1.0), new Note("G", 5, 0.5),
            new Note("G", 5, 1.0), new Note("G", 5, 0.5), new Note("G", 5, 1.0), new Note("G", 5, 0.5),
            new Note("D#", 6, 3.0),
            new Note("F", 6, 1.0), new Note("D#", 6, 0.5), new Note("C", 6, 1.0), new Note("D#", 6, 0.5),
            new Note("A#", 5, 0.5), new Note("R", 0, 0.5), new Note("G", 5, 0.5), new Note("G", 5, 1.0), new Note("G#", 5, 0.5),
            new Note("A#", 5, 1.0), new Note("G#", 5, 0.5), new Note("G", 5, 1.0), new Note("F", 5, 0.5),
            new Note("D#", 5, 1.0),
        }) { Meter = "6/8" },
        // Verdi, Rigoletto (1851); matched note for note to the flutetunes.com score and MIDI: the opening phrase (La
        // donna e mobile ... e di pensiero) as bars 19-26 repeat it without grace notes, in 3/8 at the score's eighth =
        // 138, moved from B major up to F major so every note sits in the buzzer's loudest octave. It ends, as the phrase
        // does, on its half cadence.
        new("✓ La Donna e Mobile (Rigoletto)", 69, new[]
        {
            new Note("A", 5, 0.5), new Note("A", 5, 0.5), new Note("A", 5, 0.5),
            new Note("C", 6, 0.375), new Note("A#", 5, 0.125), new Note("G", 5, 1.0),
            new Note("G", 5, 0.5), new Note("G", 5, 0.5), new Note("G", 5, 0.5),
            new Note("A#", 5, 0.375), new Note("A", 5, 0.125), new Note("F", 5, 1.0),
            new Note("A", 5, 0.5), new Note("G", 5, 0.5), new Note("F", 5, 0.5),
            new Note("F", 5, 0.375), new Note("E", 5, 0.125), new Note("E", 5, 1.0),
            new Note("G", 5, 0.5), new Note("F", 5, 0.5), new Note("D", 5, 0.5),
            new Note("D", 5, 0.375), new Note("C", 5, 0.125), new Note("C", 5, 1.0),
        }) { Meter = "3/8" },
        // Verdi, La traviata (1853); matched note for note to the flutetunes.com score and MIDI: the first phrase of the
        // Brindisi (Libiamo, libiamo ne' lieti calici ... che la bellezza infiora), bars 23-32 in 3/8 after its eighth-note
        // upbeat, tied over the bar lines as written and without its grace notes, at the MIDI file's 103 quarters a minute
        // (a dotted quarter of 69), moved from B-flat major up to F major into the buzzer's loudest octave.
        new("✓ Libiamo (La Traviata)", 103, new[]
        {
            new Note("C", 5, 0.5),
            new Note("A", 5, 2.0),
            new Note("C", 5, 0.5), new Note("A", 5, 0.5),
            new Note("A", 5, 0.5), new Note("C", 5, 0.5), new Note("A", 5, 0.5),
            new Note("A", 5, 0.5), new Note("G#", 5, 0.5), new Note("A", 5, 0.5),
            new Note("C", 6, 2.0),
            new Note("A#", 5, 0.5), new Note("A", 5, 0.5),
            new Note("G", 5, 0.5), new Note("G", 5, 0.25), new Note("F#", 5, 0.25), new Note("G", 5, 0.25), new Note("A", 5, 0.25),
            new Note("G", 5, 0.5), new Note("G", 5, 0.25), new Note("F#", 5, 0.25), new Note("G", 5, 0.25), new Note("A", 5, 0.25),
            new Note("G", 5, 1.0), new Note("F", 5, 0.5),
        }) { Meter = "3/8", Pickup = 0.5 },
        new("✓ Mario 1-Up", 195, new[]
        {
            new Note("E", 5, 0.5),
            new Note("G", 5, 0.5),
            new Note("E", 6, 0.5),
            new Note("C", 6, 0.5),
            new Note("D", 6, 0.5),
            new Note("G", 6, 1.0),
        }),
        new("✓ Hedwig's Theme", 144, new[]
        {
            // Exact Robson Couto arduino-songs (G minor); one octave above the reference, so most notes sit in the
            // buzzer's loudest octave C5-C6.
            new Note("D", 5, 1.0),
            new Note("G", 5, 1.5),
            new Note("A#", 5, 0.5),
            new Note("A", 5, 1.0),
            new Note("G", 5, 2.0),
            new Note("D", 6, 1.0),
            new Note("C", 6, 3.0),
            new Note("A", 5, 3.0),
            new Note("G", 5, 1.5),
            new Note("A#", 5, 0.5),
            new Note("A", 5, 1.0),
            new Note("F", 5, 2.0),
            new Note("G#", 5, 1.0),
            new Note("D", 5, 3.0),
        }) { Meter = "3/4", Pickup = 1 },
        new("✓ Pink Panther", 120, new[]
        {
            // Exact Robson Couto arduino-songs; one octave above the reference, so most notes sit in the buzzer's
            // loudest octave C5-C6.
            new Note("D#", 5, 0.5),
            new Note("E", 5, 1.5),
            new Note("R", 0, 0.5),
            new Note("F#", 5, 0.5),
            new Note("G", 5, 1.5),
            new Note("R", 0, 0.5),
            new Note("D#", 5, 0.5),
            new Note("E", 5, 0.75),
            new Note("F#", 5, 0.5),
            new Note("G", 5, 0.75),
            new Note("C", 6, 0.5),
            new Note("B", 5, 0.75),
            new Note("E", 5, 0.5),
            new Note("G", 5, 0.75),
            new Note("B", 5, 0.5),
            new Note("A#", 5, 2.0),
            new Note("A", 5, 0.25),
            new Note("G", 5, 0.25),
            new Note("E", 5, 0.25),
            new Note("D", 5, 0.25),
            new Note("E", 5, 2.0),
        }),
        new("✓ Fur Elise", 65, new[]
        {
            // Exact Robson Couto arduino-songs, in Beethoven's 3/8: sixteenths after a two-sixteenth upbeat.
            new Note("E", 5, 0.25), new Note("D#", 5, 0.25),
            new Note("E", 5, 0.25), new Note("D#", 5, 0.25), new Note("E", 5, 0.25), new Note("B", 4, 0.25), new Note("D", 5, 0.25), new Note("C", 5, 0.25),
            new Note("A", 4, 0.75), new Note("C", 4, 0.25), new Note("E", 4, 0.25), new Note("A", 4, 0.25),
            new Note("B", 4, 0.75), new Note("E", 4, 0.25), new Note("G#", 4, 0.25), new Note("B", 4, 0.25),
            new Note("C", 5, 0.5), new Note("R", 0, 0.25), new Note("E", 4, 0.25), new Note("E", 5, 0.25), new Note("D#", 5, 0.25),
            new Note("E", 5, 0.25), new Note("D#", 5, 0.25), new Note("E", 5, 0.25), new Note("B", 4, 0.25), new Note("D", 5, 0.25), new Note("C", 5, 0.25),
            new Note("A", 4, 0.75),
        }) { Meter = "3/8", Pickup = 0.5 },

        // --- Verified Classic & New Iconic Presets ---
        new("✓ Take On Me (a-ha)", 168, new[]
        {
            // Verified A-major / F#m synth riff (F#5, D5, B4, E5, G#5, A5, B5)
            new Note("F#", 5, 0.5),
            new Note("F#", 5, 0.5),
            new Note("D", 5, 0.5),
            new Note("B", 4, 0.5),
            new Note("R", 0, 0.5),
            new Note("B", 4, 0.5),
            new Note("R", 0, 0.5),
            new Note("E", 5, 0.5),
            new Note("R", 0, 0.5),
            new Note("E", 5, 0.5),
            new Note("R", 0, 0.5),
            new Note("E", 5, 0.5),
            new Note("G#", 5, 0.5),
            new Note("G#", 5, 0.5),
            new Note("A", 5, 0.5),
            new Note("B", 5, 0.5),
            new Note("A", 5, 0.5),
            new Note("A", 5, 0.5),
            new Note("A", 5, 0.5),
            new Note("E", 5, 0.5),
            new Note("R", 0, 0.5),
            new Note("D", 5, 0.5),
            new Note("R", 0, 0.5),
            new Note("F#", 5, 0.5),
            new Note("R", 0, 0.5),
            new Note("F#", 5, 0.5),
            new Note("R", 0, 0.5),
            new Note("F#", 5, 0.5),
            new Note("E", 5, 0.5),
            new Note("E", 5, 0.5),
            new Note("F#", 5, 0.5),
            new Note("E", 5, 0.5),
        }),
        new("✓ Megalovania", 120, new[]
        {
            // Verified Undertale D-C-B-Bb riff, raised +1 octave so all 4 phrases fit C4-C7 cleanly
            new Note("D", 5, 0.25), new Note("D", 5, 0.25), new Note("D", 6, 0.5),
            new Note("A", 5, 0.5),  new Note("R", 0, 0.25), new Note("G#", 5, 0.5),
            new Note("G", 5, 0.5),  new Note("F", 5, 0.5),  new Note("D", 5, 0.25), new Note("F", 5, 0.25), new Note("G", 5, 0.25),

            new Note("C", 5, 0.25), new Note("C", 5, 0.25), new Note("D", 6, 0.5),
            new Note("A", 5, 0.5),  new Note("R", 0, 0.25), new Note("G#", 5, 0.5),
            new Note("G", 5, 0.5),  new Note("F", 5, 0.5),  new Note("D", 5, 0.25), new Note("F", 5, 0.25), new Note("G", 5, 0.25),

            new Note("B", 4, 0.25), new Note("B", 4, 0.25), new Note("D", 6, 0.5),
            new Note("A", 5, 0.5),  new Note("R", 0, 0.25), new Note("G#", 5, 0.5),
            new Note("G", 5, 0.5),  new Note("F", 5, 0.5),  new Note("D", 5, 0.25), new Note("F", 5, 0.25), new Note("G", 5, 0.25),

            new Note("A#", 4, 0.25), new Note("A#", 4, 0.25), new Note("D", 6, 0.5),
            new Note("A", 5, 0.5),   new Note("R", 0, 0.25),  new Note("G#", 5, 0.5),
            new Note("G", 5, 0.5),   new Note("F", 5, 0.5),   new Note("D", 5, 0.25), new Note("F", 5, 0.25), new Note("G", 5, 0.25),
        }),
        new("✓ Game of Thrones", 85, new[]
        {
            // Robson Couto arduino-songs (MuseScore 2156716) in 6/8: bars 1, 3 and 5-7, the last D held one bar; one
            // octave above the reference, so most notes sit in the buzzer's loudest octave C5-C6.
            new Note("G", 5, 0.5), new Note("C", 5, 0.5), new Note("D#", 5, 0.25), new Note("F", 5, 0.25),
            new Note("G", 5, 0.5), new Note("C", 5, 0.5), new Note("D#", 5, 0.25), new Note("F", 5, 0.25),
            new Note("G", 5, 0.5), new Note("C", 5, 0.5), new Note("E", 5, 0.25),  new Note("F", 5, 0.25),
            new Note("G", 5, 0.5), new Note("C", 5, 0.5), new Note("E", 5, 0.25),  new Note("F", 5, 0.25),
            new Note("G", 5, 1.5), new Note("C", 5, 1.5),
            new Note("D#", 5, 0.25), new Note("F", 5, 0.25), new Note("G", 5, 1.0), new Note("C", 5, 1.0), new Note("D#", 5, 0.25), new Note("F", 5, 0.25),
            new Note("D", 5, 3.0),
        }) { Meter = "6/8" },
        new("✓ Pirates of the Caribbean", 190, new[]
        {
            // One octave above the reference, so most notes sit in the buzzer's loudest octave C5-C6.
            new Note("E", 5, 0.5), new Note("G", 5, 0.5), new Note("A", 5, 1.0), new Note("A", 5, 0.5), new Note("R", 0, 0.5),
            new Note("A", 5, 0.5), new Note("B", 5, 0.5), new Note("C", 6, 1.0), new Note("C", 6, 0.5), new Note("R", 0, 0.5),
            new Note("C", 6, 0.5), new Note("D", 6, 0.5), new Note("B", 5, 1.0), new Note("B", 5, 0.5), new Note("R", 0, 0.5),
            new Note("A", 5, 0.5), new Note("G", 5, 0.5), new Note("A", 5, 1.0), new Note("R", 0, 1.0),
            new Note("E", 5, 0.5), new Note("G", 5, 0.5), new Note("A", 5, 1.0), new Note("A", 5, 0.5), new Note("R", 0, 0.5),
            new Note("A", 5, 0.5), new Note("C", 6, 0.5), new Note("D", 6, 1.0), new Note("D", 6, 0.5), new Note("R", 0, 0.5),
            new Note("D", 6, 0.5), new Note("E", 6, 0.5), new Note("F", 6, 1.0), new Note("F", 6, 0.5), new Note("R", 0, 0.5),
            new Note("E", 6, 0.5), new Note("D", 6, 0.5), new Note("E", 6, 0.5), new Note("A", 5, 1.0),
        }) { Meter = "6/8", Pickup = 1 },
        new("✓ Star Wars Main Theme", 108, new[]
        {
            // Robson Couto's arduino-songs notes. John Williams writes the three-note figures as eighth-note triplets,
            // which Robson's bar numbers imply (his eighths would make 4.5-beat bars): a one-beat upbeat, then 4/4.
            new Note("A#", 4, Triplet), new Note("A#", 4, Triplet), new Note("A#", 4, Triplet),
            new Note("F", 5, 2.0),  new Note("C", 6, 2.0),
            new Note("A#", 5, Triplet), new Note("A", 5, Triplet),  new Note("G", 5, Triplet),
            new Note("F", 6, 2.0),  new Note("C", 6, 1.0),
            new Note("A#", 5, Triplet), new Note("A", 5, Triplet),  new Note("G", 5, Triplet),
            new Note("F", 6, 2.0),  new Note("C", 6, 1.0),
            new Note("A#", 5, Triplet), new Note("A", 5, Triplet),  new Note("A#", 5, Triplet),
            new Note("G", 5, 2.0),
        }) { Pickup = 1 },
        new("✓ Zelda Main Theme", 92, new[]
        {
            // Exact Robson Couto arduino-songs; one octave above the reference, so most notes sit in the buzzer's
            // loudest octave C5-C6.
            new Note("A#", 5, 3.0), new Note("F", 5, 0.5),  new Note("F", 5, 0.5),  new Note("A#", 5, 0.5),
            new Note("G#", 5, 0.25), new Note("F#", 5, 0.25), new Note("G#", 5, 3.0),
            new Note("A#", 5, 3.0), new Note("F#", 5, 0.5), new Note("F#", 5, 0.5), new Note("A#", 5, 0.5),
            new Note("A", 5, 0.25), new Note("G", 5, 0.25), new Note("A", 5, 3.0),
        }),
        new("✓ Cantina Band (Star Wars)", 140, new[]
        {
            // Exact Robson Couto arduino-songs; one octave above the reference, so most notes sit in the buzzer's
            // loudest octave C5-C6.
            new Note("B", 5, 1.5), new Note("E", 6, 1.5), new Note("B", 5, 1.5), new Note("E", 6, 1.5),
            new Note("B", 5, 0.5), new Note("E", 6, 1.5), new Note("B", 5, 0.5), new Note("R", 0, 0.5),
            new Note("A#", 5, 0.5), new Note("B", 5, 0.5),
            new Note("B", 5, 0.5), new Note("A#", 5, 0.5), new Note("B", 5, 0.5), new Note("A", 5, 0.5),
            new Note("R", 0, 0.5), new Note("G#", 5, 0.5), new Note("A", 5, 0.5), new Note("G", 5, 0.5),
            new Note("G", 5, 1.0), new Note("E", 5, 3.0),
        }),
        new("✓ Mii Channel Theme", 114, new[]
        {
            // Exact Robson Couto arduino-songs; one octave above the reference, so most notes sit in the buzzer's
            // loudest octave C5-C6.
            new Note("F#", 5, 0.5), new Note("R", 0, 0.5), new Note("A", 5, 0.5), new Note("C#", 6, 0.5),
            new Note("R", 0, 0.5),  new Note("A", 5, 0.5), new Note("R", 0, 0.5), new Note("F#", 5, 0.5),
            new Note("D", 5, 0.5),  new Note("D", 5, 0.5), new Note("D", 5, 0.5), new Note("R", 0, 0.5),
            new Note("R", 0, 1.0),  new Note("R", 0, 0.5), new Note("C#", 5, 0.5),
            new Note("D", 5, 0.5),  new Note("F#", 5, 0.5), new Note("A", 5, 0.5), new Note("C#", 6, 0.5),
            new Note("R", 0, 0.5),  new Note("A", 5, 0.5), new Note("R", 0, 0.5),
            new Note("F", 5, 0.5),  new Note("E", 6, 1.5), new Note("D#", 6, 0.5), new Note("D", 6, 1.0),
        }),
        new("✓ Never Gonna Give You Up", 114, new[]
        {
            // The opening of the first verse ("We're no strangers to love"): the rest and the seven notes after it
            // match Robson Couto's arduino-songs (MuseScore, arranged by Chlorondria).
            new Note("R", 0, 1.0), new Note("B", 4, 0.5), new Note("C#", 5, 0.5), new Note("D", 5, 0.5),
            new Note("D", 5, 0.5), new Note("E", 5, 0.5), new Note("C#", 5, 0.75), new Note("B", 4, 0.25),
            new Note("A", 4, 1.0), new Note("A", 4, 0.5), new Note("R", 0, 0.5), new Note("A", 4, 0.5),
            new Note("B", 4, 0.5), new Note("C#", 5, 0.5), new Note("D", 5, 0.5), new Note("B", 4, 1.0),
            new Note("A", 4, 0.5), new Note("R", 0, 0.5), new Note("B", 4, 0.5), new Note("C#", 5, 0.5),
            new Note("D", 5, 0.5), new Note("B", 4, 0.5), new Note("E", 5, 1.0), new Note("D", 5, 2.0),
        }),
        new("✓ Doom E1M1", 220, new[]
        {
            // Exact Robson Couto arduino-songs opening riff (+3 octaves, into the buzzer's loudest range C5-C6)
            new Note("E", 5, 0.5), new Note("E", 5, 0.5), new Note("E", 6, 0.5), new Note("E", 5, 0.5),
            new Note("E", 5, 0.5), new Note("D", 6, 0.5), new Note("E", 5, 0.5), new Note("E", 5, 0.5),
            new Note("C", 6, 0.5), new Note("E", 5, 0.5), new Note("E", 5, 0.5), new Note("A#", 5, 2.0),
            new Note("E", 5, 0.5), new Note("E", 5, 0.5), new Note("E", 6, 0.5), new Note("E", 5, 0.5),
            new Note("E", 5, 0.5), new Note("D", 6, 0.5), new Note("E", 5, 0.5), new Note("E", 5, 0.5),
            new Note("C", 6, 0.5), new Note("E", 5, 0.5), new Note("E", 5, 0.5), new Note("A#", 5, 0.5),
            new Note("E", 5, 0.5), new Note("E", 5, 0.5), new Note("B", 5, 0.5), new Note("C", 6, 0.5),
        }),
        new("✓ The Simpsons", 160, new[]
        {
            // Verified RTTTL reference: d=4,o=5,b=160:c.6,e6,f#6,8a6,g.6,e6,c6,8a,8f#,8f#,8f#,2g
            new Note("C", 6, 1.5), new Note("E", 6, 1.0), new Note("F#", 6, 1.0), new Note("A", 6, 0.5),
            new Note("G", 6, 1.5), new Note("E", 6, 1.0), new Note("C", 6, 1.0), new Note("A", 5, 0.5),
            new Note("F#", 5, 0.5), new Note("F#", 5, 0.5), new Note("F#", 5, 0.5), new Note("G", 5, 2.0),
        }),
        new("✓ Green Hill Zone (Sonic)", 140, new[]
        {
            // Exact Robson Couto arduino-songs opening
            new Note("F#", 5, 0.5), new Note("E", 5, 1.0), new Note("D", 5, 0.5), new Note("A", 5, 1.5),
            new Note("E", 5, 1.0),  new Note("D", 5, 0.5), new Note("C", 5, 0.5),
            new Note("B", 4, 1.5),  new Note("C", 5, 0.5), new Note("D", 5, 1.0), new Note("E", 5, 1.0),
            new Note("C", 5, 1.0),  new Note("A", 4, 1.0), new Note("A", 4, 0.5), new Note("A", 4, 1.0),
            new Note("B", 4, 0.5),  new Note("C", 5, 0.5), new Note("D", 5, 1.5), new Note("F", 5, 0.5),
            new Note("A", 5, 1.0),  new Note("G", 5, 0.5), new Note("F", 5, 0.5),
        }),

        // --- Adapted / Conflicting Online Refs (marked "(ATT)") ---
        new("Windows XP Startup (ATT)", 120, new[]
        {
            // Polyphonic orchestral chime simplified to Eb-major single voice
            new Note("D#", 5, 0.75),
            new Note("A#", 4, 0.5),
            new Note("C", 5, 0.5),
            new Note("D#", 5, 1.0),
            new Note("A#", 4, 0.5),
            new Note("G", 4, 1.5),
        }),
        new("Mario Flagpole Clear (ATT)", 190, new[]
        {
            // First 16 notes exact; final cadence adapted for monophonic buzzer
            new Note("G", 4, 0.5),
            new Note("C", 5, 0.5),
            new Note("E", 5, 0.5),
            new Note("G", 5, 0.5),
            new Note("C", 6, 0.5),
            new Note("E", 6, 0.5),
            new Note("G", 6, 1.0),
            new Note("E", 6, 1.0),
            new Note("G#", 4, 0.5),
            new Note("C", 5, 0.5),
            new Note("D#", 5, 0.5),
            new Note("G#", 5, 0.5),
            new Note("C", 6, 0.5),
            new Note("D#", 6, 0.5),
            new Note("G#", 6, 1.0),
            new Note("D#", 6, 1.0),
            new Note("A#", 4, 0.5),
            new Note("D", 5, 0.5),
            new Note("F", 5, 0.5),
            new Note("A#", 5, 0.5),
            new Note("D", 6, 0.5),
            new Note("F", 6, 0.5),
            new Note("A#", 6, 0.75),
            new Note("A#", 6, 0.5),
            new Note("A#", 6, 0.5),
            new Note("C", 7, 2.0),
        }),
        // (Take On Me and Megalovania verified and promoted above)
        new("Mission Impossible (ATT)", 172, new[]
        {
            // 5/4 ostinato rest spacing varies across published tabs
            new Note("G", 4, 1.0),
            new Note("R", 0, 0.5),
            new Note("G", 4, 1.0),
            new Note("R", 0, 0.5),
            new Note("A#", 4, 0.75),
            new Note("R", 0, 0.25),
            new Note("C", 5, 0.75),
            new Note("R", 0, 0.25),
            new Note("G", 4, 1.0),
            new Note("R", 0, 0.5),
            new Note("G", 4, 1.0),
            new Note("R", 0, 0.5),
            new Note("F", 4, 0.75),
            new Note("R", 0, 0.25),
            new Note("F#", 4, 0.75),
            new Note("R", 0, 0.25),
            new Note("A#", 5, 0.5),
            new Note("G", 5, 0.5),
            new Note("D", 5, 3.0),
            new Note("R", 0, 1.0),
            new Note("A#", 5, 0.5),
            new Note("G", 5, 0.5),
            new Note("C#", 5, 3.0),
            new Note("R", 0, 1.0),
            new Note("A#", 5, 0.5),
            new Note("G", 5, 0.5),
            new Note("C", 5, 2.5),
            new Note("R", 0, 0.5),
            new Note("A#", 4, 0.5),
            new Note("C", 5, 0.5),
        }) { Meter = "5/4" },
    };

    public static Melody ToMelody(Preset preset) => new()
    {
        Bpm = preset.Bpm,
        Meter = preset.Meter,
        Pickup = preset.Pickup,
        Notes = preset.Notes.ToList(),
    };
}
