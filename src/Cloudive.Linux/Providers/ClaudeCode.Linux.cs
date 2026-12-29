using System.Collections.Concurrent;
using System.Diagnostics;

namespace Cloudive.Providers;

internal static partial class ClaudeCode
{
    /// <summary>Where it can be in a folder that programs are looked for in.</summary>
    private static string[] Places(string folder) =>
    [
        Path.Combine(folder, "claude"),
        // The installers' own folders, which a desktop started without a login shell doesn't know about. Folder is ~/.local/bin then.
        Path.Combine(folder, "..", "..", ".claude", "local", "claude"),
        Path.Combine(folder, "..", "..", ".npm-global", "bin", "claude"),
        Path.Combine(folder, "..", "..", ".bun", "bin", "claude"),
    ];

    private static readonly BlockingCollection<(ProcessStartInfo Info, TaskCompletionSource<Process?> Started)> Waiting = [];

    static ClaudeCode() => new Thread(() =>
    {
        foreach (var (info, started) in Waiting.GetConsumingEnumerable())
            try { started.SetResult(Process.Start(info)); }
            catch (Exception e) { started.SetException(e); }
    }) { IsBackground = true, Name = "Claude Code" }.Start();

    /// <summary>
    /// Has Linux end Claude Code when Cloudive ends, even if that's by force. Otherwise it would go on for a while by itself, using up
    /// the plan on finding out that its tools are gone. It goes by the thread that started it, so that has to be one that stays.
    /// </summary>
    private static Process? StartWithUs(ProcessStartInfo info)
    {
        if (File.Exists("/usr/bin/setpriv"))
        {
            info.ArgumentList.Insert(0, info.FileName);
            info.ArgumentList.Insert(0, "--");
            info.ArgumentList.Insert(0, "--pdeathsig=KILL");
            info.FileName = "/usr/bin/setpriv";
        }
        var started = new TaskCompletionSource<Process?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Waiting.Add((info, started));
        return started.Task.GetAwaiter().GetResult();
    }
}
