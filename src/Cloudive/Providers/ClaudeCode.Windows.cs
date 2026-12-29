using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Cloudive.Native;

namespace Cloudive.Providers;

internal static partial class ClaudeCode
{
    /// <summary>Where it can be in a folder that programs are looked for in.</summary>
    private static string[] Places(string folder) => [Path.Combine(folder, "claude.exe"), Path.Combine(folder, "node_modules", "@anthropic-ai", "claude-code", "bin", "claude.exe")];

    private static Process? StartWithUs(ProcessStartInfo info)
    {
        var process = Process.Start(info);
        if (process is not null) EndWithUs.Add(process);
        return process;
    }

    /// <summary>
    /// Has Windows end Claude Code when Cloudive ends, even if that's from Task Manager. Otherwise it would go on for a while
    /// by itself, using up the plan on finding out that its tools are gone.
    /// </summary>
    private static class EndWithUs
    {
        // Never closed, because closing it is what ends them.
        private static readonly nint Job = Create();

        private static nint Create()
        {
            var job = Win32.CreateJobObjectW(0, null);
            var limits = new Win32.JOBOBJECT_EXTENDED_LIMIT_INFORMATION { LimitFlags = Win32.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE };
            Win32.SetInformationJobObject(job, 9 /* JobObjectExtendedLimitInformation */, ref limits, Marshal.SizeOf(limits));
            return job;
        }

        public static void Add(Process process)
        {
            // It may have ended already.
            try { Win32.AssignProcessToJobObject(Job, process.Handle); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    }
}
