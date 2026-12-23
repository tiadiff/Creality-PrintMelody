using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PrinterMelody.Core;

/// <summary>An SSH sign-in key made on this PC. The private half never leaves it.</summary>
internal sealed record SshKeyPair(string PrivatePem, string PublicLine)
{
    public string Fingerprint => SshKeys.Fingerprint(PublicLine);

    // Records print every property by default; never let the private key reach a log or a message.
    public override string ToString() => $"SSH key {Fingerprint}";
}

/// <summary>The sign-in for one SSH session: the password, this PC's key, or both (the key is tried first).</summary>
internal sealed record SshCredentials(string User, string Password, string? PrivateKeyPem = null)
{
    public bool UsesKey => PrivateKeyPem != null;

    public override string ToString() => $"{User} ({(UsesKey ? "key" : "password")})";
}

internal static class SshKeys
{
    public const int Bits = 3072;
    private static readonly Regex SafeLine = new(@"^ssh-rsa [A-Za-z0-9+/]+={0,3} [A-Za-z0-9@._-]{1,64}$", RegexOptions.Compiled);

    public static SshKeyPair Generate(string comment)
    {
        using var rsa = RSA.Create(Bits);
        // PKCS#1 PEM is read by every SSH.NET version; the public line uses the OpenSSH format.
        return new SshKeyPair(rsa.ExportRSAPrivateKeyPem(), PublicLine(rsa.ExportParameters(false), SafeComment(comment)));
    }

    public static string DefaultComment => SafeComment("printmelody@" + Environment.MachineName);

    public static string SafeComment(string text)
    {
        string cleaned = Regex.Replace(text, "[^A-Za-z0-9@._-]", "-");
        return cleaned.Length == 0 ? "printmelody" : cleaned[..Math.Min(cleaned.Length, 64)];
    }

    /// <summary>Only a line of this exact shape is ever placed between single quotes in a shell command.</summary>
    public static bool IsSafePublicLine(string line) => SafeLine.IsMatch(line);

    internal static string PublicLine(RSAParameters key, string comment)
    {
        using var blob = new MemoryStream();
        WriteString(blob, "ssh-rsa"u8);
        WriteMpint(blob, key.Exponent ?? throw new ArgumentException("Missing exponent.", nameof(key)));
        WriteMpint(blob, key.Modulus ?? throw new ArgumentException("Missing modulus.", nameof(key)));
        return $"ssh-rsa {Convert.ToBase64String(blob.ToArray())} {comment}";
    }

    internal static byte[] PublicBlob(string publicLine)
    {
        var parts = publicLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) throw new FormatException("Not an OpenSSH public key line.");
        return Convert.FromBase64String(parts[1]);
    }

    /// <summary>The same SHA256 fingerprint ssh-keygen -l prints.</summary>
    public static string Fingerprint(string publicLine) =>
        "SHA256:" + Convert.ToBase64String(SHA256.HashData(PublicBlob(publicLine))).TrimEnd('=');

    private static void WriteString(Stream stream, ReadOnlySpan<byte> data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        stream.Write(length);
        stream.Write(data);
    }

    private static void WriteMpint(Stream stream, byte[] value)
    {
        int start = 0;
        while (start < value.Length - 1 && value[start] == 0) start++;
        var trimmed = value.AsSpan(start);
        if (trimmed.Length > 0 && (trimmed[0] & 0x80) != 0)
        {
            // A leading zero keeps the number positive, as RFC 4251 requires.
            var padded = new byte[trimmed.Length + 1];
            trimmed.CopyTo(padded.AsSpan(1));
            WriteString(stream, padded);
        }
        else WriteString(stream, trimmed);
    }
}

/// <summary>
/// Keeps this PC's SSH key in the Windows user profile. The private half is encrypted with DPAPI for the
/// current Windows account, so another account or another PC cannot use the file.
/// </summary>
internal sealed class SshKeyStore
{
    private static readonly byte[] Entropy = Encoding.ASCII.GetBytes("SparkXMelodyStudio/ssh-key/1");
    private readonly Func<byte[], byte[]> _protect;
    private readonly Func<byte[], byte[]> _unprotect;

    public SshKeyStore(string folder, Func<byte[], byte[]>? protect = null, Func<byte[], byte[]>? unprotect = null)
    {
        Folder = folder;
        _protect = protect ?? (data => ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser));
        _unprotect = unprotect ?? (data => ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser));
    }

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SparkXMelodyStudio", "ssh");

    public string Folder { get; }
    private string PrivatePath => Path.Combine(Folder, "printer-key.dpapi");
    private string PublicPath => Path.Combine(Folder, "printer-key.pub");

    public bool Exists => File.Exists(PrivatePath) && File.Exists(PublicPath);

    /// <summary>Fingerprint of the stored key without decrypting it; null when there is none.</summary>
    public string? PublicFingerprint()
    {
        if (!Exists) return null;
        string line = File.ReadAllText(PublicPath).Trim();
        return SshKeys.IsSafePublicLine(line) ? SshKeys.Fingerprint(line) : null;
    }

    /// <summary>Null when no key was made yet. Throws <see cref="InvalidDataException"/> for a damaged or foreign file.</summary>
    public SshKeyPair? Load()
    {
        if (!Exists) return null;
        try
        {
            string pem = Encoding.ASCII.GetString(_unprotect(File.ReadAllBytes(PrivatePath)));
            string line = File.ReadAllText(PublicPath).Trim();
            if (!pem.Contains("PRIVATE KEY", StringComparison.Ordinal) || !SshKeys.IsSafePublicLine(line))
                throw new InvalidDataException(Localizer.T("The saved sign-in key is damaged."));
            using var rsa = RSA.Create();
            rsa.ImportFromPem(pem);
            // The public line must belong to this private key.
            if (SshKeys.PublicLine(rsa.ExportParameters(false), line.Split(' ')[2]) != line)
                throw new InvalidDataException(Localizer.T("The saved sign-in key does not match its public part."));
            return new SshKeyPair(pem, line);
        }
        catch (CryptographicException ex)
        {
            throw new InvalidDataException(Localizer.T("The saved sign-in key cannot be opened by this Windows account."), ex);
        }
    }

    public SshKeyPair LoadOrCreate(string comment)
    {
        if (Load() is { } existing) return existing;
        var pair = SshKeys.Generate(comment);
        Save(pair);
        return pair;
    }

    public void Save(SshKeyPair pair)
    {
        if (!SshKeys.IsSafePublicLine(pair.PublicLine)) throw new ArgumentException("Unexpected public key format.", nameof(pair));
        Directory.CreateDirectory(Folder);
        WriteAtomic(PrivatePath, _protect(Encoding.ASCII.GetBytes(pair.PrivatePem)));
        WriteAtomic(PublicPath, Encoding.ASCII.GetBytes(pair.PublicLine + "\n"));
    }

    public void Delete()
    {
        File.Delete(PrivatePath);
        File.Delete(PublicPath);
    }

    private static void WriteAtomic(string path, byte[] data)
    {
        string pending = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(pending, data);
            File.Move(pending, path, overwrite: true);
        }
        finally { File.Delete(pending); }
    }
}
