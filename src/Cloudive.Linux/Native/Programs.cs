using System.ComponentModel;
using System.Diagnostics;

namespace Cloudive.Native;

/// <summary>Runs the small programs every Ubuntu desktop comes with.</summary>
internal static class Programs
{
    /// <summary>Whether it can be run.</summary>
    public static bool Has(string program) => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Append("/usr/bin").Any(folder => File.Exists(Path.Combine(folder, program)));

    public static ProcessStartInfo Prepare(string program, params string[] arguments)
    {
        var info = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        // So that what it says can be read, whatever language the person uses.
        info.Environment["LC_ALL"] = "C.UTF-8";
        return info;
    }

    /// <returns>What it said, or null if it isn't there, failed or took too long.</returns>
    public static Task<string?> AskAsync(string program, params string[] arguments) => AskAsync(TimeSpan.FromSeconds(5), program, arguments);

    public static async Task<string?> AskAsync(TimeSpan patience, string program, params string[] arguments)
    {
        try
        {
            using var process = Process.Start(Prepare(program, arguments))!;
            process.StandardInput.Close();
            process.BeginErrorReadLine();
            using var limit = new CancellationTokenSource(patience);
            try
            {
                var said = await process.StandardOutput.ReadToEndAsync(limit.Token);
                await process.WaitForExitAsync(limit.Token);
                return process.ExitCode == 0 ? said.Trim() : null;
            }
            catch (OperationCanceledException)
            {
                process.Kill();
                return null;
            }
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { return null; }
    }

    /// <summary>The same for the main thread, which can't wait for long.</summary>
    public static string? Ask(string program, params string[] arguments) => Task.Run(() => AskAsync(TimeSpan.FromSeconds(1), program, arguments)).GetAwaiter().GetResult();

    /// <summary>Starts something that goes on after Cloudive has closed. Returns whether it started.</summary>
    public static async Task<bool> LaunchAsync(string program, params string[] arguments)
    {
        var info = new ProcessStartInfo("setsid") { UseShellExecute = false, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
        foreach (var argument in new[] { "--fork", "--wait", program }.Concat(arguments)) info.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(info)!;
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            try { await process.WaitForExitAsync(limit.Token); }
            // It's the app itself, and it's running.
            catch (OperationCanceledException) { return true; }
            return process.ExitCode == 0;
        }
        catch (Win32Exception) { return false; }
    }
}
