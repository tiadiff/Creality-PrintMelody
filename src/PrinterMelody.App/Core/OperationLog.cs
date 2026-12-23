using System.Globalization;
using System.Text;

namespace PrinterMelody.Core;

/// <summary>
/// Plain-text record of what was done to the printer, for support and troubleshooting: one tab-separated
/// line per operation or connection change, one file per day, rotated by size and kept for two weeks.
/// It never contains a password or key, and writing to it never throws.
/// </summary>
internal sealed class OperationLog
{
    public const long DefaultMaxBytes = 1024 * 1024;
    public const int DefaultKeepDays = 14;
    internal const string Header = "# time\toperation\ttarget\toutcome\tseconds\tdetail";
    private const int MaxField = 600;
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _clock;
    private readonly long _maxBytes;
    private readonly int _keepDays;
    private DateOnly _prunedOn;

    public OperationLog(string folder, Func<DateTimeOffset>? clock = null, long maxBytes = DefaultMaxBytes, int keepDays = DefaultKeepDays)
    {
        Folder = folder;
        _clock = clock ?? (() => DateTimeOffset.Now);
        _maxBytes = Math.Max(4096, maxBytes);
        _keepDays = Math.Max(1, keepDays);
    }

    /// <summary>Writes nothing: used by the offline view and by tests.</summary>
    public static OperationLog None { get; } = new("");

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SparkXMelodyStudio", "logs");

    public string Folder { get; }

    /// <summary>Why the last entry could not be written, or null after a successful write.</summary>
    public string? LastError { get; private set; }

    public string PathFor(DateTimeOffset time) => Path.Combine(Folder, $"printer-{time:yyyyMMdd}.log");

    public void Write(string operation, string target, string outcome, TimeSpan? duration = null,
        string? detail = null, IEnumerable<string?>? secrets = null)
    {
        if (Folder.Length == 0) return;
        try
        {
            var now = _clock();
            string line = string.Join('\t',
                now.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture),
                Clean(operation), Clean(target), Clean(outcome),
                duration is { } d ? d.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture) : "",
                Clean(Redact(detail ?? "", secrets)));
            lock (_gate)
            {
                Directory.CreateDirectory(Folder);
                string path = PathFor(now);
                RotateIfFull(path);
                string prefix = File.Exists(path) ? "" : Header + "\n";
                File.AppendAllText(path, prefix + line + "\n", Utf8);
                Prune(now);
            }
            LastError = null;
        }
        catch (Exception ex)
        {
            // A full disk or a locked file must never break a printer operation.
            LastError = ex.Message;
        }
    }

    /// <summary>Removes every secret of three or more characters, and anything that looks like key material.</summary>
    internal static string Redact(string text, IEnumerable<string?>? secrets)
    {
        if (text.Contains("PRIVATE KEY", StringComparison.OrdinalIgnoreCase)) return "[key material removed]";
        foreach (string? secret in secrets ?? [])
        {
            if (!string.IsNullOrEmpty(secret) && secret.Length >= 3)
                text = text.Replace(secret, "***", StringComparison.Ordinal);
        }
        return text;
    }

    internal static string Clean(string value)
    {
        var builder = new StringBuilder(Math.Min(value.Length, MaxField));
        foreach (char c in value)
        {
            if (builder.Length >= MaxField)
            {
                builder.Append('…');
                break;
            }
            builder.Append(char.IsControl(c) ? ' ' : c);
        }
        return builder.ToString().Trim();
    }

    private void RotateIfFull(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length < _maxBytes) return;
        string stem = Path.Combine(Folder, Path.GetFileNameWithoutExtension(path));
        for (int part = 1; part < 1000; part++)
        {
            string next = $"{stem}.{part}.log";
            if (File.Exists(next)) continue;
            File.Move(path, next);
            return;
        }
        File.Delete(path);
    }

    private void Prune(DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        if (_prunedOn == today) return;
        _prunedOn = today;
        var limit = now.UtcDateTime - TimeSpan.FromDays(_keepDays);
        foreach (string file in Directory.EnumerateFiles(Folder, "printer-*.log"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) < limit) File.Delete(file);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
