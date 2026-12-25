using System.IO;
using Microsoft.Win32;

namespace Cloudive;

/// <summary>The person's own part of the registry. Tests swap in a fake.</summary>
internal interface IRegistry
{
    object? Read(string key, string name);
    void Write(string key, string name, string value);
    void Delete(string key, string name);
}

/// <summary>
/// Whether Windows opens Cloudive when the person signs in. The installer can turn this on as well. Earlier ones did
/// so with a shortcut, so that counts too. Uninstalling takes both away.
/// </summary>
/// <param name="program">The copy of Cloudive that's asking.</param>
/// <param name="shortcut">Where earlier installers put their shortcut.</param>
internal sealed class Startup(IRegistry registry, string program, string shortcut)
{
    internal const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "Cloudive";
    /// <summary>Where Windows keeps what was turned off in its own settings or Task Manager.</summary>
    internal const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    public static Startup OfWindows => new(new UserRegistry(), Environment.ProcessPath!,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Cloudive.lnk"));

    private string Command => $"\"{program}\"";

    public bool On =>
        registry.Read(Run, Name) is string command && string.Equals(command.Trim('"'), program, StringComparison.OrdinalIgnoreCase) && Allowed("Run", Name)
        || File.Exists(shortcut) && Allowed("StartupFolder", Path.GetFileName(shortcut));

    // The first byte is odd for what has been turned off.
    private bool Allowed(string kind, string name) => registry.Read(Approved + kind, name) is not byte[] { Length: > 0 } state || state[0] % 2 == 0;

    /// <exception cref="UnauthorizedAccessException">Windows doesn't allow it. An <see cref="IOException"/> or <see cref="System.Security.SecurityException"/> can mean the same.</exception>
    public void Set(bool on)
    {
        if (on)
        {
            registry.Write(Run, Name, Command);
            registry.Delete(Approved + "Run", Name);
        }
        else registry.Delete(Run, Name);
        // With both, it would be opened twice.
        if (File.Exists(shortcut)) File.Delete(shortcut);
    }

    private sealed class UserRegistry : IRegistry
    {
        public object? Read(string key, string name)
        {
            using var opened = Registry.CurrentUser.OpenSubKey(key);
            return opened?.GetValue(name);
        }

        public void Write(string key, string name, string value)
        {
            using var opened = Registry.CurrentUser.CreateSubKey(key);
            opened.SetValue(name, value);
        }

        public void Delete(string key, string name)
        {
            using var opened = Registry.CurrentUser.OpenSubKey(key, writable: true);
            opened?.DeleteValue(name, throwOnMissingValue: false);
        }
    }
}
