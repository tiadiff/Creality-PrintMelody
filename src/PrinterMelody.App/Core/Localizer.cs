using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace PrinterMelody.Core;

/// <summary>
/// gettext-style translations: the English text is the key, so a missing entry simply shows English.
/// Texts with values use composite formats, for example F("Loaded {0}.", name).
/// </summary>
internal static class Localizer
{
    public const string English = "en";
    public const string Italian = "it";
    public static readonly IReadOnlyList<string> Supported = [English, Italian];

    private static readonly ConcurrentDictionary<string, Catalog> Catalogs = new();
    private static readonly AsyncLocal<Catalog?> Scoped = new();
    private static Catalog _global = Catalog.Empty;

    private sealed record Catalog(string Language, IReadOnlyDictionary<string, string> Strings)
    {
        public static readonly Catalog Empty = new(English, new Dictionary<string, string>());
    }

    private static Catalog Current => Scoped.Value ?? _global;

    /// <summary>The language in use: "en" or "it".</summary>
    public static string Language => Current.Language;

    /// <summary>Chooses the language for the whole app: "en", "it", or null to follow Windows.</summary>
    public static void Use(string? preference) => _global = Load(Resolve(preference, CultureInfo.CurrentUICulture));

    public static string Resolve(string? preference, CultureInfo ui) =>
        preference is English or Italian ? preference : ui.TwoLetterISOLanguageName == Italian ? Italian : English;

    /// <summary>A language for the current logical flow only, so tests can run side by side.</summary>
    internal static IDisposable Scope(string language)
    {
        var previous = Scoped.Value;
        Scoped.Value = Load(language);
        return new Restore(() => Scoped.Value = previous);
    }

    public static string T(string english) =>
        Current.Strings.TryGetValue(english, out var translated) ? translated : english;

    public static string F(string englishFormat, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, T(englishFormat), args);

    internal static IReadOnlyDictionary<string, string> Strings(string language) => Load(language).Strings;

    private static Catalog Load(string language) => language == English ? Catalog.Empty : Catalogs.GetOrAdd(language, name =>
    {
        string resource = $"PrinterMelody.Strings.{name}.json";
        using var stream = typeof(Localizer).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidDataException($"Missing translation resource {resource}.");
        var strings = JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
            ?? throw new InvalidDataException($"Empty translation resource {resource}.");
        return new Catalog(name, strings);
    });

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
