using System.Text.Json;
using System.Text.Json.Serialization;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.Core;

/// <summary>A single note or rest. Name is "C", "C#", "D", ... "B" or "R" for a rest.</summary>
public sealed record Note(string Name, int Octave, double Beats)
{
    public bool IsRest => string.Equals(Name, "R", StringComparison.OrdinalIgnoreCase);

    public override string ToString() =>
        IsRest ? F("Rest  {0} beat(s)", Beats) : F("{0}{1}  {2} beat(s)", Name, Octave, Beats);
}

public sealed class Melody
{
    public static readonly string[] NoteNames =
        { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };

    public int Bpm { get; set; } = 120;

    /// <summary>The time signature written as "3/4" or "6/8"; left out for 4/4.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Meter { get; set; }

    /// <summary>Beats before the first full bar, for a tune that starts on an upbeat; 0 starts on the first beat.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double Pickup { get; set; }

    public List<Note> Notes { get; set; } = new();

    /// <summary>The time signature: 4/4 unless Meter names another. Setting 4/4 leaves Meter out of the file.</summary>
    [JsonIgnore]
    public TimeSignature TimeSignature
    {
        get => TimeSignature.TryParse(Meter, out var signature) ? signature : TimeSignature.Common;
        set => Meter = value == TimeSignature.Common ? null : value.ToString();
    }

    public double BeatSeconds => 60.0 / Bpm;

    public double TotalSeconds => Notes.Sum(n => n.Beats) * BeatSeconds;

    /// <summary>Frequency in Hz using equal temperament (A4 = 440 Hz).</summary>
    public static double Frequency(string name, int octave)
    {
        int semitone = Array.IndexOf(NoteNames, name.ToUpperInvariant());
        if (semitone < 0) throw new ArgumentException(F("Unknown note '{0}'.", name), nameof(name));
        int midi = 12 * (octave + 1) + semitone;
        return 440.0 * Math.Pow(2.0, (midi - 69) / 12.0);
    }

    public Melody Copy() => new() { Bpm = Bpm, Meter = Meter, Pickup = Pickup, Notes = Notes.ToList() };

    /// <summary>The same tempo, notes and bars: a changed time signature or pickup also needs saving.</summary>
    public bool SameMusic(Melody other) => Bpm == other.Bpm && TimeSignature == other.TimeSignature
        && Math.Abs(Pickup - other.Pickup) < 1e-9 && Notes.SequenceEqual(other.Notes);

    public void Validate(bool allowEmpty = true)
    {
        if (Bpm is < 30 or > 300) throw new InvalidDataException(T("BPM must be between 30 and 300."));
        if (Notes == null || (!allowEmpty && Notes.Count == 0)) throw new InvalidDataException(T("No melody notes found."));
        if (Meter != null && !TimeSignature.TryParse(Meter, out _))
            throw new InvalidDataException(F("Unsupported time signature '{0}'. Write it as 3/4 or 6/8.", Meter));
        if (!double.IsFinite(Pickup) || Pickup < 0 || Pickup >= TimeSignature.BarBeats - 1e-9)
            throw new InvalidDataException(T("The pickup must be shorter than a bar."));
        double length = 0;
        foreach (var note in Notes)
        {
            if (note == null || !double.IsFinite(note.Beats) || note.Beats < 0.0001)
                throw new InvalidDataException(T("Each note or rest must have a positive duration."));
            if (!note.IsRest)
            {
                int pitch = Array.IndexOf(NoteNames, note.Name?.ToUpperInvariant());
                if (pitch < 0 || note.Octave is < 4 or > 7 || (note.Octave == 7 && pitch > 0))
                    throw new InvalidDataException(F("Unsupported note '{0}{1}'. Use C4–C7 or R for a rest.", note.Name, note.Octave));
            }
            length += note.Beats;
            if (length > 16384) throw new InvalidDataException(T("The melody exceeds the 16384-beat editor limit."));
        }
    }

    public string ToJson() =>
        JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });

    public static Melody FromJson(string json)
    {
        var result = JsonSerializer.Deserialize<Melody>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException(T("Not a melody file."));
        result.Validate(allowEmpty: false);
        return result;
    }
}

