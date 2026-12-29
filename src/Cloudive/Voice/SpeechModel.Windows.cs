using System.IO;
using Microsoft.Win32;

namespace Cloudive.Voice;

internal sealed partial class SpeechModel
{
    /// <summary>What Windows says when a file can't get any bigger.</summary>
    internal const int DiskFull = unchecked((int)0x80070070);

    /// <summary>How much memory the best graphics card has, in bytes.</summary>
    private static long GraphicsMemory()
    {
        try
        {
            using var adapters = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            return (adapters?.GetSubKeyNames() ?? []).Where(name => name.All(char.IsDigit)).Max(name =>
            {
                using var adapter = adapters!.OpenSubKey(name);
                return adapter?.GetValue("HardwareInformation.qwMemorySize") is long bytes ? bytes : 0;
            });
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException or InvalidOperationException) { return 0; }
    }
}
