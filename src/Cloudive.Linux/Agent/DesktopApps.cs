using System.Globalization;
using System.Text;

namespace Cloudive.Agent;

/// <param name="File">The file that describes it, which is also how it's opened.</param>
/// <param name="WindowClass">What its windows are called, if it says so.</param>
internal sealed record DesktopApp(string Id, string File, string Name, string Program, string WindowClass);

/// <summary>Finds what's in the app launcher. Each app is described in a small file of its own.</summary>
internal static class DesktopApps
{
    /// <summary>Where those files are. Under Hyprland, the ones for snaps and Flatpaks aren't always in the list the system gives.</summary>
    public static IReadOnlyList<string> Folders()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        static string Or(string name, string otherwise) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : otherwise;
        return new[] { Or("XDG_DATA_HOME", $"{home}/.local/share") }.Concat(Or("XDG_DATA_DIRS", "/usr/local/share:/usr/share").Split(':', StringSplitOptions.RemoveEmptyEntries))
            .Concat(["/usr/local/share", "/usr/share", "/var/lib/snapd/desktop", "/var/lib/flatpak/exports/share", $"{home}/.local/share/flatpak/exports/share"])
            .Select(folder => $"{folder.TrimEnd('/')}/applications").Distinct().ToList();
    }

    public static List<DesktopApp> Read(IEnumerable<string> folders, string desktop, CultureInfo language)
    {
        var found = new Dictionary<string, DesktopApp?>();
        foreach (var folder in folders.Where(Directory.Exists))
        {
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(folder, "*.desktop", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Order(StringComparer.Ordinal).ToList(); }
            catch (IOException) { continue; }
            foreach (var file in files)
            {
                var id = Path.GetRelativePath(folder, file).Replace('/', '-').Replace('\\', '-');
                // One that comes earlier replaces the ones after it, also if it's only there to hide them.
                if (found.ContainsKey(id)) continue;
                try { found[id] = Read(id, file, File.ReadLines(file), desktop, language); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        return found.Values.OfType<DesktopApp>().OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <returns>Null if it isn't something to show.</returns>
    internal static DesktopApp? Read(string id, string file, IEnumerable<string> lines, string desktop, CultureInfo language)
    {
        var about = new Dictionary<string, string>();
        var inside = false;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            // What comes after are things to do with the app, not the app itself.
            if (line.StartsWith('[')) { if (inside) break; inside = line == "[Desktop Entry]"; }
            else if (inside && line.IndexOf('=') is > 0 and var at) about.TryAdd(line[..at].TrimEnd(), line[(at + 1)..].TrimStart());
        }
        string Get(string key) => about.GetValueOrDefault(key, "");
        bool Lists(string key) => Get(key).Split(';', StringSplitOptions.RemoveEmptyEntries).Any(d => desktop.Split(':').Contains(d, StringComparer.OrdinalIgnoreCase));

        if (Get("Type") != "Application" || Get("NoDisplay") == "true" || Get("Hidden") == "true" || Get("Exec").Length == 0) return null;
        if (about.ContainsKey("OnlyShowIn") && !Lists("OnlyShowIn") || Lists("NotShowIn")) return null;
        var name = new[] { $"Name[{language.Name.Replace('-', '_')}]", $"Name[{language.TwoLetterISOLanguageName}]", "Name" }.Select(Get).FirstOrDefault(n => n.Length > 0) ?? "";
        return name.Length == 0 ? null : new DesktopApp(id, file, name, Program(Get("Exec")), Get("StartupWMClass"));
    }

    /// <summary>The name of the program a command starts, without its folder. Empty if it's a game that Steam starts.</summary>
    internal static string Program(string command)
    {
        var words = Words(command);
        if (words.Exists(word => word.StartsWith("steam://", StringComparison.Ordinal))) return "";
        var at = 0;
        // Such as env NAME=value program.
        while (at < words.Count - 1 && (Path.GetFileName(words[at]) == "env" || at > 0 && (words[at].Contains('=') || words[at].StartsWith('-')))) at++;
        if (at >= words.Count) return "";
        var program = words[at][(words[at].LastIndexOf('/') + 1)..];
        if (program == "flatpak" && words.Skip(at + 1).FirstOrDefault(word => word.Count(c => c == '.') >= 2 && word[0] != '-') is { } app) return PlainName(app);
        return program;
    }

    private static List<string> Words(string command)
    {
        var (words, word, quoted) = (new List<string>(), new StringBuilder(), false);
        for (var i = 0; i < command.Length; i++)
        {
            if (command[i] == '\\' && i + 1 < command.Length) word.Append(command[++i]);
            else if (command[i] == '"') quoted = !quoted;
            else if (command[i] == ' ' && !quoted)
            {
                if (word.Length > 0) words.Add(word.ToString());
                word.Clear();
            }
            else word.Append(command[i]);
        }
        if (word.Length > 0) words.Add(word.ToString());
        return words;
    }

    /// <summary>What's left of a name such as org.telegram.desktop, which is how many windows and Flatpaks are called.</summary>
    internal static string PlainName(string name)
    {
        var parts = name.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3) return name;
        return parts[^1].Equals("desktop", StringComparison.OrdinalIgnoreCase) || parts[^1].Equals("client", StringComparison.OrdinalIgnoreCase) ? parts[^2] : parts[^1];
    }

    /// <summary>Whether a window is one of the app's.</summary>
    public static bool Owns(DesktopApp app, string windowClass)
    {
        if (windowClass.Length == 0) return false;
        var id = app.Id.EndsWith(".desktop", StringComparison.Ordinal) ? app.Id[..^8] : app.Id;
        // A website made into an app is started by the browser, but its windows go by a name of their own.
        var program = app.WindowClass.Length > 0 && !app.WindowClass.Equals(app.Program, StringComparison.OrdinalIgnoreCase) ? "" : app.Program;
        return new[] { app.WindowClass, id, program, PlainName(id) }.Any(name => name.Length > 0 && (name.Equals(windowClass, StringComparison.OrdinalIgnoreCase) || name.Equals(PlainName(windowClass), StringComparison.OrdinalIgnoreCase)));
    }
}
