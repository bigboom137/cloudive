using System.Runtime.CompilerServices;

namespace Cloudive.Tests;

/// <summary>A test that needs something only Linux has. Elsewhere it's skipped.</summary>
internal sealed class LinuxFactAttribute : FactAttribute
{
    public LinuxFactAttribute()
    {
        if (!OperatingSystem.IsLinux()) Skip = "Needs Linux.";
    }
}

/// <summary>
/// Keeps the tests away from the folder that keys to saved secrets are kept in, which isn't the one for settings. Linux lets a
/// program choose another one. Windows doesn't, so there the tests' own key is taken away again.
/// </summary>
internal static class OwnKey
{
    /// <summary>The key of the copy of Cloudive that keeps its settings where the tests do now.</summary>
    public static string File
    {
        get
        {
            Assert.NotEqual("Cloudive", AppSettings.InstanceName);
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "Cloudive", $"key-{AppSettings.InstanceName}");
        }
    }

    // Before any test, however it's run.
#pragma warning disable CA2255
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Use()
    {
        OwnData.Set(OwnData.Folder);
        if (OperatingSystem.IsLinux()) Environment.SetEnvironmentVariable("XDG_DATA_HOME", Path.Combine(OwnData.Folder, "share"));
        var key = File;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { System.IO.File.Delete(key); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        };
    }
}
