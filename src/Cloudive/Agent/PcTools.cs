using System.Text.RegularExpressions;

namespace Cloudive.Agent;

/// <summary>Something in the Start menu, or in what Linux has for one.</summary>
/// <param name="Id">What the system knows it by.</param>
/// <param name="Program">The name of the program it starts, without its folder or ".exe". Empty if Windows doesn't say, as with apps from the Store.</param>
/// <param name="IsApp">Whether it's an app, and not a shortcut to a web page, a document or the like.</param>
internal sealed record PcApp(string Name, string Id, string Program = "", bool IsApp = true);

/// <summary>What the PC can be asked to do without touching its screen, and what the words in such a request mean. <see cref="PcSystem"/> does it.</summary>
internal static partial class PcTools
{
    public static readonly SystemTool App = new("open_app", "Open an installed app by its name, or bring it to the front, wherever the PC is now. Quicker and surer than looking for it.", "Opening {name}", Shows: true, Changes: true,
        new SystemInput("name", $"The app's name, as it appears in the {Device.AppMenu}.")) { Opens = true };

    public static readonly SystemTool Link = new("open_link", "Open a web page in the user's own browser. This only takes them there: to find something out, a web search is better if you have one.", "Opening {address}", Shows: true, Changes: true,
        new SystemInput("address", "The whole address, starting with https:// or http://.")) { Opens = true };

    public static readonly SystemTool Volume = new("change_volume", "Change how loud the PC is, or mute it.", "Changing the volume", Shows: false, Changes: true,
        new SystemInput("level", "0 to 100, a change such as +10 or -10, or mute or unmute."));

    public static readonly SystemTool Music = new("control_music", "Control whatever is playing music, a podcast or a video, or played last.", "Controlling the music", Shows: false, Changes: true,
        new SystemInput("action", "What to do.", Choices: ["play", "pause", "next", "previous"]));

    public static readonly SystemTool Status = new("pc_status", "Get the date and time, battery, volume and what's playing.", "Checking the PC", Shows: false, Changes: false);

    public static readonly IReadOnlyList<SystemTool> All = [App, Link, Volume, Music, Status];

    /// <summary>Reads an address that's fine to hand to the browser. Anything else could start a program or open a file.</summary>
    /// <exception cref="ArgumentException">It isn't one, and why.</exception>
    public static Uri ReadLink(string address)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var link) || link.Scheme is not ("http" or "https") || link.Host.Length == 0)
            throw new ArgumentException($"\"{Shorten(address)}\" isn't a web address. Give the whole of it, starting with https://. Nothing else can be opened this way.");
        // It's how an address is made to look as if it leads somewhere else.
        if (link.UserInfo.Length > 0) throw new ArgumentException("That address has a user name in it. Leave out everything up to the @.");
        return link;
    }

    /// <summary>
    /// Whether a shortcut in the Start menu starts one of the person's Steam games, which are addresses rather than programs. Steam
    /// takes many other addresses, some of which do things, so it has to be exactly this kind.
    /// </summary>
    public static bool IsGame(string target) => Game().IsMatch(target);

    /// <summary>The volume that's asked for, and whether it should be muted.</summary>
    public static (int Percent, bool Muted) ReadVolume(string level, int now, bool muted)
    {
        switch (level.Trim().ToLowerInvariant())
        {
            case "mute" or "off": return (now, true);
            case "unmute" or "on": return (now, false);
        }
        var (percent, change) = Level.Read(level, now);
        // Asking for more, or for a certain loudness, is asking to hear it. Asking for less isn't.
        return (percent, muted && (change ? percent <= now : percent == 0));
    }

    // ----- finding an app

    /// <summary>The app somebody means by a name that may not be quite what the Start menu says.</summary>
    /// <exception cref="ArgumentException">There's no telling, and what comes close.</exception>
    public static PcApp Find(string name, IReadOnlyList<PcApp> all)
    {
        var wanted = Words(name);
        if (wanted.Length == 0) throw new ArgumentException("Give the app's name.");
        var tight = string.Concat(wanted);
        bool IsExact(PcApp app) => string.Concat(Words(app.Name)) == tight;

        if (all.FirstOrDefault(app => app.IsApp && IsExact(app)) is { } exact) return exact;
        if (all.FirstOrDefault(IsExact) is { } other)
            throw new ArgumentException($"\"{other.Name}\" is in the Start menu, but it's a shortcut to something other than an app, which can't be opened this way. Press the Windows key, type its name and press Enter instead.");

        if (LooksLikePath().IsMatch(name)) throw new ArgumentException($"Give just the app's name, as it appears in the {Device.AppMenu}. Files, commands and other addresses can't be opened this way.");

        // Things that come along with an app are only meant when they're named in full.
        var apps = all.Where(app => app.IsApp && !Extras().IsMatch(app.Name) && !app.Program.StartsWith("unins", StringComparison.OrdinalIgnoreCase)).ToList();
        Func<PcApp, bool>[] ways =
        [
            app => app.Program.Equals(tight, StringComparison.OrdinalIgnoreCase),
            app => Words(app.Name) is var words && wanted.All(words.Contains),
            // Such as "vscode".
            app => Words(app.Name) is var words && Enumerable.Range(1, words.Length).Any(most => string.Concat(words.Take(most).Select(word => word[0]).Concat(words.Skip(most).SelectMany(word => word))) == tight),
            app => Fits(wanted, Words(app.Name)),
            // Such as "Spotify Music" for Spotify.
            app => Words(app.Name) is { Length: > 0 } words && string.Concat(words).Length > 2 && words.All(wanted.Contains),
        ];
        foreach (var way in ways)
        {
            var found = apps.Where(way).DistinctBy(app => app.Name, StringComparer.OrdinalIgnoreCase).ToList();
            if (found.Count == 1) return found[0];
            if (found.Count > 1) throw new ArgumentException($"Several apps are called something like that: {List(found)}. Use the exact name, or ask the user which one they mean.");
        }

        var close = apps.Select(app => (App: app, Off: Words(app.Name).Append(string.Concat(Words(app.Name))).Min(word => Distance(tight, word))))
            .Where(guess => guess.Off <= Math.Max(1, tight.Length / 3)).OrderBy(guess => guess.Off).Select(guess => guess.App).DistinctBy(app => app.Name).ToList();
        throw new ArgumentException($"There's no app called \"{Shorten(name)}\" on this PC. " + (close.Count > 0
            ? $"The closest are: {List(close)}. If it's one of those, use its exact name."
            : "Try another name for it, or ask the user."));
    }

    private static string List(IReadOnlyList<PcApp> apps) => string.Join(", ", apps.Take(8).Select(app => app.Name)) + (apps.Count > 8 ? $" and {apps.Count - 8} more" : "");

    /// <summary>Whether the words are the beginnings of some of the name's, or their initials, in the same order: "vs code" for Visual Studio Code.</summary>
    private static bool Fits(ReadOnlySpan<string> wanted, ReadOnlySpan<string> name)
    {
        if (wanted.Length == 0) return true;
        for (var at = 0; at < name.Length; at++)
        {
            var word = wanted[0];
            if (word.Length > 2 && name[at].StartsWith(word, StringComparison.Ordinal) && Fits(wanted[1..], name[(at + 1)..])) return true;
            if (word == name[at] && Fits(wanted[1..], name[(at + 1)..])) return true;
            if (word.Length < 2 || at + word.Length > name.Length) continue;
            var initials = true;
            for (var i = 0; i < word.Length; i++) initials &= name[at + i][0] == word[i];
            if (initials && Fits(wanted[1..], name[(at + word.Length)..])) return true;
        }
        return false;
    }

    private static string[] Words(string name) => Marks().Replace(name.ToLowerInvariant(), " ").Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>How many letters have to be added, taken out or changed to get from one to the other.</summary>
    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var corner = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
                (corner, row[j]) = (row[j], Math.Min(Math.Min(row[j], row[j - 1]) + 1, corner + (a[i - 1] == b[j - 1] ? 0 : 1)));
        }
        return row[^1];
    }

    /// <summary>For what comes from elsewhere, such as the title of a song: on one line, and not too long.</summary>
    public static string Shorten(string text)
    {
        var line = Regex.Replace(text, @"\s+", " ").Trim();
        return line.Length <= 100 ? line : line[..100] + "…";
    }

    [GeneratedRegex(@"\b(uninstall|uninstaller|documentation|manuals?|release notes|website|read ?me|help)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Extras();

    [GeneratedRegex(@"\\|^\s*[a-z][a-z0-9+.-]*:\S|\s/\w\b", RegexOptions.IgnoreCase)]
    private static partial Regex LooksLikePath();

    [GeneratedRegex(@"^steam://rungameid/[0-9]{1,20}\z")]
    private static partial Regex Game();

    // Everything but letters and digits, and + and # because of names such as Notepad++.
    [GeneratedRegex(@"[^\p{L}\p{M}\p{N}+#]+")]
    private static partial Regex Marks();
}
