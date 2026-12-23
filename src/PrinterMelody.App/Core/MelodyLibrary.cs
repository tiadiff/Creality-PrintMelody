namespace PrinterMelody.Core;

internal static class MelodyLibrary
{
    /// <summary>Reuse an identical import, but never overwrite a different composition.</summary>
    public static string Import(string folder, string name, Melody melody, bool reuse = true)
    {
        melody.Validate(allowEmpty: false);

        var invalid = Path.GetInvalidFileNameChars();
        string stem = string.Concat(name.Select(c => invalid.Contains(c) ? '_' : c)).Trim().TrimEnd('.');
        if (stem.Length == 0) stem = $"melody_{DateTime.Now:yyyyMMdd_HHmmss}";

        string json = melody.ToJson();
        Directory.CreateDirectory(folder);
        string pending = Path.Combine(folder, $"{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(pending, json);
            for (int i = 1; ; i++)
            {
                string file = i == 1 ? $"{stem}.json" : $"{stem} ({i}).json";
                string target = Path.Combine(folder, file);
                try
                {
                    File.Move(pending, target, overwrite: false);
                    return target;
                }
                catch (IOException) when (File.Exists(target))
                {
                    if (reuse && File.ReadAllText(target) == json) return target;
                }
            }
        }
        finally
        {
            File.Delete(pending);
        }
    }
}
