using System.Text.Json;

namespace PrinterMelody.Core;

/// <summary>What the printer held after one successful install.</summary>
/// <param name="Modes">The modes that install wrote; the others kept what they had.</param>
/// <param name="Sounds">Every mode as read back from the script that was published.</param>
internal sealed record InstallRecord(DateTimeOffset When, string Printer, int[] Modes, InstalledSound[] Sounds)
{
    public bool HasMelodies => Sounds.Any(s => s.Melody != null);
}

/// <summary>
/// The last installs on this PC, newest first: one small JSON file each, so a damaged file costs only itself.
/// Writing can fail (full disk, no permission) without touching the printer operation that succeeded.
/// </summary>
internal sealed class InstallHistory(string folder, int keep = InstallHistory.DefaultKeep)
{
    public const int DefaultKeep = 30;

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SparkXMelodyStudio", "history");

    public string Folder { get; } = folder;

    public void Add(InstallRecord record)
    {
        Directory.CreateDirectory(Folder);
        // The time first, so names sort by date; the suffix keeps two installs in the same millisecond apart.
        string name = $"install-{record.When.UtcDateTime:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}"[..40] + ".json";
        string path = Path.Combine(Folder, name);
        string pending = path + ".tmp";
        try
        {
            File.WriteAllText(pending, JsonSerializer.Serialize(record));
            File.Move(pending, path);
        }
        finally
        {
            File.Delete(pending);
        }
        foreach (string old in Files().Skip(Math.Max(1, keep))) File.Delete(old);
    }

    /// <summary>The kept installs, newest first; unreadable or damaged files are left out.</summary>
    public IReadOnlyList<InstallRecord> Load()
    {
        var records = new List<InstallRecord>();
        foreach (string file in Files())
        {
            try
            {
                var record = JsonSerializer.Deserialize<InstallRecord>(File.ReadAllText(file));
                if (record?.Sounds is not { Length: 3 } || record.Modes == null || record.Printer == null) continue;
                foreach (var sound in record.Sounds) sound.Melody?.Validate(allowEmpty: false);
                records.Add(record);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException
                or NotSupportedException or ArgumentException)
            {
            }
        }
        return records;
    }

    private IEnumerable<string> Files() => Directory.Exists(Folder)
        ? Directory.GetFiles(Folder, "install-*.json").OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
        : [];
}
