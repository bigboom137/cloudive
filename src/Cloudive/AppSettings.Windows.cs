using System.Security.Cryptography;
using System.Text;

namespace Cloudive;

public sealed partial class AppSettings
{
    /// <summary>Encrypts something so that only this Windows account can read it.</summary>
    internal static string Protect(string secret) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), null, DataProtectionScope.CurrentUser));

    /// <summary>Empty if there's nothing to read, or if it was encrypted on another PC or account.</summary>
    internal static string Unprotect(string? secret)
    {
        if (string.IsNullOrEmpty(secret)) return "";
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(secret), null, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is CryptographicException or FormatException) { return ""; }
    }
}
