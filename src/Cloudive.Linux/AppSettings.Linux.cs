using System.Security.Cryptography;
using System.Text;

namespace Cloudive;

public sealed partial class AppSettings
{
    private const int NonceSize = 12, TagSize = 16;
    private const UnixFileMode OnlyMe = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>Makes sure that only the person themselves can read what's kept here.</summary>
    internal static void ProtectFolder()
    {
        if (OperatingSystem.IsWindows()) return;
        try
        {
            Directory.CreateDirectory(Folder, OnlyMe | UnixFileMode.UserExecute);
            // It may have been there already.
            File.SetUnixFileMode(Folder, OnlyMe | UnixFileMode.UserExecute);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// A key in a file of its own that only this user can read. Not every Hyprland desktop has a keyring to put it in. It keeps
    /// a copy of the settings, such as in a backup or a screenshot, from giving anything away. It can't keep out other programs
    /// that this user runs.
    /// </summary>
    private static byte[] Secret()
    {
        lock (OneAtATime) return FindSecret();
    }

    private static readonly object OneAtATime = new();

    private static byte[] FindSecret()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "Cloudive");
        var path = Path.Combine(folder, OwnFolder is null ? "key" : $"key-{InstanceName}");
        if (Read(path) is { } saved) return saved;
        Directory.CreateDirectory(folder);
        var temporary = $"{path}.{Guid.NewGuid():N}";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = OnlyMe;
        using (var file = new FileStream(temporary, options)) file.Write(RandomNumberGenerator.GetBytes(32));
        // Somebody else may have made one in the meantime, and then that's the one to use. One that's damaged is of no use to anybody.
        try { File.Move(temporary, path, overwrite: File.Exists(path) && Read(path) is null); }
        catch (IOException) when (File.Exists(path)) { File.Delete(temporary); }
        return Read(path) ?? throw new IOException("The key that protects your secrets can't be read.");

        static byte[]? Read(string path)
        {
            try { return File.ReadAllBytes(path) is { Length: 32 } key ? key : null; }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
        }
    }

    /// <summary>Encrypts something so that only this user on this PC can read it.</summary>
    internal static string Protect(string secret)
    {
        var (nonce, text, tag) = (RandomNumberGenerator.GetBytes(NonceSize), Encoding.UTF8.GetBytes(secret), new byte[TagSize]);
        using var cipher = new AesGcm(Secret(), TagSize);
        cipher.Encrypt(nonce, text, text, tag);
        return Convert.ToBase64String([.. nonce, .. tag, .. text]);
    }

    /// <summary>Empty if there's nothing to read, or if it was encrypted on another PC or by another user.</summary>
    internal static string Unprotect(string? secret)
    {
        if (string.IsNullOrEmpty(secret)) return "";
        try
        {
            var all = Convert.FromBase64String(secret);
            if (all.Length < NonceSize + TagSize) return "";
            var text = new byte[all.Length - NonceSize - TagSize];
            using var cipher = new AesGcm(Secret(), TagSize);
            cipher.Decrypt(all.AsSpan(0, NonceSize), all.AsSpan(NonceSize + TagSize), all.AsSpan(NonceSize, TagSize), text);
            return Encoding.UTF8.GetString(text);
        }
        catch (Exception e) when (e is CryptographicException or FormatException or IOException or UnauthorizedAccessException) { return ""; }
    }
}
