using System.Globalization;

namespace PrinterMelody.Core;

internal enum NoteNameStyle { Auto, Letters, Solfege }

/// <summary>
/// How the interface names pitches: C D E, or Do Re Mi as Italian musicians read them. Auto follows the
/// interface language. Only what people read changes: files, ringtones, ABC, G-code and the printer's script
/// always use letters.
/// </summary>
internal static class NoteNaming
{
    private static readonly string[] Solfa = ["Do", "Do#", "Re", "Re#", "Mi", "Fa", "Fa#", "Sol", "Sol#", "La", "La#", "Si"];
    private static readonly AsyncLocal<StyleBox?> Scoped = new();
    private static NoteNameStyle _global = NoteNameStyle.Auto;

    // A box, so a choice made inside a test scope changes that scope and nothing outside it.
    private sealed class StyleBox(NoteNameStyle style)
    {
        public NoteNameStyle Style { get; set; } = style;
    }

    public static NoteNameStyle Style => Scoped.Value?.Style ?? _global;

    /// <summary>Do Re Mi now: chosen, or Auto with the Italian interface.</summary>
    public static bool Solfege => Style switch
    {
        NoteNameStyle.Letters => false,
        NoteNameStyle.Solfege => true,
        _ => Localizer.Language == Localizer.Italian,
    };

    /// <summary>Chooses the naming for the whole app, or only for the scope of a test that opened one.</summary>
    public static void Use(NoteNameStyle style)
    {
        if (Scoped.Value is { } box) box.Style = style;
        else _global = style;
    }

    /// <summary>A naming for the current logical flow only, so tests can run side by side.</summary>
    internal static IDisposable Scope(NoteNameStyle style)
    {
        var previous = Scoped.Value;
        Scoped.Value = new StyleBox(style);
        return new Restore(() => Scoped.Value = previous);
    }

    /// <summary>The stored preference: "letters", "solfege", or anything else for Auto.</summary>
    public static NoteNameStyle Parse(string? stored) => stored switch
    {
        "letters" => NoteNameStyle.Letters,
        "solfege" => NoteNameStyle.Solfege,
        _ => NoteNameStyle.Auto,
    };

    public static string? Store(NoteNameStyle style) => style switch
    {
        NoteNameStyle.Letters => "letters",
        NoteNameStyle.Solfege => "solfege",
        _ => null,
    };

    /// <summary>The name of a pitch class (0 = C), without octave.</summary>
    public static string Pitch(int semitone) => (Solfege ? Solfa : Melody.NoteNames)[((semitone % 12) + 12) % 12];

    /// <summary>A pitch class as the sheet music writes it: a flat is the letter above with a b, as Bb or Sib.</summary>
    public static string Written(int semitone, int alter) => alter < 0 ? Pitch(semitone + 1) + "b" : Pitch(semitone);

    /// <summary>A MIDI pitch as people read it: C5 or Do5.</summary>
    public static string Of(int midi) => Pitch(midi % 12) + (midi / 12 - 1).ToString(CultureInfo.InvariantCulture);

    public static string Range(int low, int high) => Of(low) + "–" + Of(high);

    private sealed class Restore(Action undo) : IDisposable
    {
        private Action? _undo = undo;

        public void Dispose()
        {
            _undo?.Invoke();
            _undo = null;
        }
    }
}
