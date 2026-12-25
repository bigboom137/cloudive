using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cloudive.Native;

namespace Cloudive.Providers;

/// <summary>A program Cloudive talks to one line at a time. Tests swap in a fake.</summary>
internal interface ILineProcess : IDisposable
{
    Task WriteLineAsync(string line);
    /// <summary>The next line of output, or null once the program has ended.</summary>
    Task<string?> ReadLineAsync();
    /// <summary>What the program last wrote about a problem.</summary>
    string LastError { get; }
}

/// <summary>
/// Finds and runs the person's own copy of Claude Code. Cloudive never sees their login: signing in happens in
/// Claude Code itself, and any way of signing in that Claude Code supports works here.
/// </summary>
internal static class ClaudeCode
{
    public static readonly string[] Models = ["sonnet", "opus", "haiku", "fable"];

    public static string? Find()
    {
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"));
        foreach (var folder in folders)
        {
            string[] places = [Path.Combine(folder, "claude.exe"), Path.Combine(folder, "node_modules", "@anthropic-ai", "claude-code", "bin", "claude.exe")];
            if (places.FirstOrDefault(File.Exists) is { } found) return found;
        }
        return null;
    }

    // Left behind when Cloudive is itself started from a Claude Code session, and confusing to a new one. Anything
    // that affects signing in is deliberately not here, because that is between the person and Claude Code.
    private static readonly string[] SessionVariables =
    [
        "CLAUDECODE", "CLAUDE_PID", "CLAUDE_AGENT_SDK_VERSION", "CLAUDE_CODE_ENTRYPOINT", "CLAUDE_CODE_CHILD_SESSION", "CLAUDE_CODE_SESSION_ID",
        "CLAUDE_CODE_SESSION_ATTENDED", "CLAUDE_CODE_TASK_LIST_ID", "CLAUDE_CODE_MESSAGING_SOCKET", "CLAUDE_CODE_MESSAGING_TOKEN", "CLAUDE_CODE_ENABLE_CFC",
    ];

    /// <summary>Checks that Claude Code is installed and signed in, and says how, since that decides who pays for usage.</summary>
    /// <exception cref="ProviderException">It isn't.</exception>
    public static async Task<string> CheckAsync(CancellationToken ct)
    {
        using var process = Process.Start(StartInfo(["auth", "status"])) ?? throw new ProviderException("Couldn't start Claude Code.");
        process.StandardInput.Close();
        // Nobody reads this, but it would wait for somebody to once it has a lot to say.
        process.BeginErrorReadLine();
        string output;
        try
        {
            output = await process.StandardOutput.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        JsonNode? status;
        try { status = JsonNode.Parse(output); }
        catch (JsonException) { throw new ProviderException("Claude Code didn't say whether you're signed in. Update it and try again."); }
        if ((bool?)status?["loggedIn"] != true) throw new ProviderException("Claude Code isn't signed in. Open a terminal, run claude, and sign in there.");
        return Describe(status["authMethod"]?.ToString(), status["subscriptionType"]?.ToString());
    }

    internal static string Describe(string? method, string? plan) => method switch
    {
        "claude.ai" or "oauth_token" => plan is { Length: > 0 }
            ? $"Signed in on your Claude {char.ToUpperInvariant(plan[0])}{plan[1..]} plan. Usage counts toward its limits."
            : "Signed in with your Claude account. Usage counts toward your plan's limits.",
        "api_key" or "api_key_helper" => "Signed in with an API key. Usage is billed to that key.",
        "third_party" => "Signed in through a cloud provider. Usage is billed by that provider.",
        _ => "Signed in.",
    };

    public static ILineProcess Start(IEnumerable<string> arguments, IReadOnlyDictionary<string, string> environment) =>
        new Running(Process.Start(StartInfo(arguments, environment)) ?? throw new ProviderException("Couldn't start Claude Code."));

    private static ProcessStartInfo StartInfo(IEnumerable<string> arguments, IReadOnlyDictionary<string, string>? environment = null)
    {
        // An empty folder, so it has no project files or instructions to pick up.
        var folder = Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cloudive", "workspace"));
        var info = new ProcessStartInfo(Find() ?? throw new ProviderException("Claude Code isn't installed. Get it from claude.com/claude-code, then sign in."))
        {
            WorkingDirectory = folder.FullName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);

        foreach (var name in SessionVariables) info.Environment.Remove(name);
        foreach (var (name, value) in environment ?? new Dictionary<string, string>()) info.Environment[name] = value;
        return info;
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

    private sealed class Running : ILineProcess
    {
        private readonly Process _process;
        public string LastError { get; private set; } = "";

        public Running(Process process)
        {
            _process = process;
            EndWithUs.Add(process);
            process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) LastError = e.Data.Trim(); };
            process.BeginErrorReadLine();
        }

        public async Task WriteLineAsync(string line)
        {
            await _process.StandardInput.WriteAsync(line + "\n");
            await _process.StandardInput.FlushAsync();
        }

        public Task<string?> ReadLineAsync() => _process.StandardOutput.ReadLineAsync();

        public void Dispose()
        {
            try { _process.Kill(entireProcessTree: true); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            _process.Dispose();
        }
    }
}
