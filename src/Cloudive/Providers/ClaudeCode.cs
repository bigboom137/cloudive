using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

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
/// Claude Code itself, and usage counts against whatever plan they signed in with.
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

    /// <summary>Checks that Claude Code is installed and signed in with a plan, and says which one.</summary>
    /// <exception cref="ProviderException">It isn't.</exception>
    public static async Task<string> CheckAsync(CancellationToken ct)
    {
        using var process = Process.Start(StartInfo(["auth", "status"])) ?? throw new ProviderException("Couldn't start Claude Code.");
        process.StandardInput.Close();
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
        if (status["authMethod"]?.ToString() != "claude.ai") throw new ProviderException("Claude Code is signed in with an API key, not a plan. Run claude auth login in a terminal to use your plan.");
        var plan = status["subscriptionType"]?.ToString() ?? "";
        return plan.Length == 0 ? "Claude" : $"Claude {char.ToUpperInvariant(plan[0])}{plan[1..]}";
    }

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

        // An API key in the environment would be charged instead of the plan, and leftovers from a Claude Code
        // session that Cloudive was started from would confuse the new one.
        foreach (var name in info.Environment.Keys.ToList())
        {
            if (name.StartsWith("ANTHROPIC_", StringComparison.OrdinalIgnoreCase) ||
                (name.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase) && !name.Equals("CLAUDE_CONFIG_DIR", StringComparison.OrdinalIgnoreCase)))
                info.Environment.Remove(name);
        }
        foreach (var (name, value) in environment ?? new Dictionary<string, string>()) info.Environment[name] = value;
        return info;
    }

    private sealed class Running : ILineProcess
    {
        private readonly Process _process;
        public string LastError { get; private set; } = "";

        public Running(Process process)
        {
            _process = process;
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
