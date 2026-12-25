using System.IO;
using System.Runtime.CompilerServices;

namespace Cloudive.Tests;

/// <summary>
/// Keeps the tests away from the settings and history of whoever runs them. Windows under test save by themselves, and
/// once replaced somebody's real settings that way.
/// </summary>
internal static class OwnData
{
    public static string Folder { get; } = Path.Combine(Path.GetTempPath(), $"cloudive-tests-{Environment.ProcessId}");

    // Before any test, however it's run.
#pragma warning disable CA2255
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Use()
    {
        Directory.CreateDirectory(Folder);
        Set(Folder);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { Directory.Delete(Folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        };
    }

    public static void Set(string folder) => Environment.SetEnvironmentVariable("CLOUDIVE_DATA", folder);
}

/// <summary>For tests that save settings or say where they go, which can't be done by two at once.</summary>
[CollectionDefinition(Name)]
public sealed class SavesSettings
{
    public const string Name = "Saves settings";
}
