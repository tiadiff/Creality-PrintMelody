using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace PrinterMelody.Core;

/// <summary>A published release that is newer than the running version.</summary>
internal sealed record ReleaseInfo(Version Version, string Tag, string Name, string Url, DateTimeOffset? Published);

/// <summary>
/// Asks GitHub for the latest published release. Sends only a standard request with the app's
/// name and version; nothing is downloaded or installed automatically.
/// </summary>
internal sealed class UpdateChecker
{
    public const string Repository = "tiadiff/Creality-PrintMelody";
    public const string LatestReleaseApi = "https://api.github.com/repos/" + Repository + "/releases/latest";
    public const string ReleasesPage = "https://github.com/" + Repository + "/releases";
    private readonly HttpClient _http;

    public UpdateChecker(HttpMessageHandler? handler = null)
    {
        _http = new HttpClient(handler ?? new HttpClientHandler { UseCookies = false }, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(10),
        };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SparkXMelodyStudio", Format(CurrentVersion)));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        _http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
    }

    public static Version CurrentVersion => Normalize(typeof(UpdateChecker).Assembly.GetName().Version ?? new Version(0, 0, 0));

    public static string Format(Version version) => $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";

    /// <summary>Once a day; a clock that moved backwards also counts as due.</summary>
    public static bool IsDue(DateTimeOffset? lastCheck, DateTimeOffset now) =>
        lastCheck is not { } last || now - last >= TimeSpan.FromDays(1) || last > now + TimeSpan.FromMinutes(5);

    /// <summary>The newest release when it is newer than <paramref name="current"/>; otherwise null.</summary>
    public async Task<ReleaseInfo?> FindUpdateAsync(Version current, CancellationToken ct)
    {
        using var response = await _http.GetAsync(LatestReleaseApi, ct).ConfigureAwait(false);
        // 404: the repository has no published release yet.
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        string json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var latest = Parse(json);
        return latest != null && latest.Version > Normalize(current) ? latest : null;
    }

    internal static ReleaseInfo? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (Flag(root, "draft") || Flag(root, "prerelease")) return null;
            string? tag = Text(root, "tag_name");
            if (tag == null || !TryParseTag(tag, out var version)) return null;
            string url = Text(root, "html_url") is { } page && IsReleasePage(page) ? page : ReleasesPage;
            DateTimeOffset? published = DateTimeOffset.TryParse(Text(root, "published_at"), out var date) ? date : null;
            string name = Text(root, "name") is { Length: > 0 } title ? title : tag;
            return new ReleaseInfo(version, tag, name, url, published);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Accepts v1.7.0, 1.7.0 and 1.7; rejects pre-release tags such as v1.8.0-beta.</summary>
    internal static bool TryParseTag(string tag, out Version version)
    {
        version = new Version(0, 0, 0);
        string text = tag.Trim();
        if (text.StartsWith('v') || text.StartsWith('V')) text = text[1..];
        if (text.Contains('-') || text.Contains('+')) return false;
        if (!Version.TryParse(text, out var parsed) || parsed.Major < 0) return false;
        version = Normalize(parsed);
        return true;
    }

    /// <summary>Only ever open a page of this project's releases, whatever the reply contains.</summary>
    internal static bool IsReleasePage(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
        uri.AbsolutePath.StartsWith("/" + Repository + "/releases", StringComparison.OrdinalIgnoreCase);

    private static Version Normalize(Version version) =>
        new(version.Major, Math.Max(0, version.Minor), Math.Max(0, version.Build));

    private static bool Flag(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
