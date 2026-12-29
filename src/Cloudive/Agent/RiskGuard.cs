using System.Text.RegularExpressions;
using Cloudive.Native;

namespace Cloudive.Agent;

/// <summary>What an action is about to touch, as the system reports it rather than as the model describes it.</summary>
public sealed record ActionTarget(string Process, string ControlName);

/// <param name="Control">The button or key that triggers the step, matched against what the person already approved.</param>
/// <param name="Question">What to ask the person.</param>
public sealed record Risk(string Control, string Question)
{
    /// <summary>What an earlier question has to have said for its answer to cover this too, when the control alone doesn't tell what will happen.</summary>
    public string? MustSay { get; init; }
}

/// <summary>
/// A second check on top of the model asking for confirmation itself: clicks on buttons such as "Send" or
/// "Delete", and keys that send, destroy or run a command, stop for approval even if the model forgot to ask.
/// </summary>
public sealed partial class RiskGuard(IEnumerable<string> askBefore)
{
    /// <summary>The list before 0.2.2, which is what settings saved until then had to start from.</summary>
    internal const string FirstAskBefore =
        "send, reply all, delete, remove, erase, discard, empty recycle bin, format, uninstall, reset, " +
        "buy, pay, purchase, place order, check out, checkout, subscribe, transfer, donate, book, " +
        "post, publish, submit, share, invite, tweet, sign, accept, agree, authorize, sign out, shut down, restart";

    public const string DefaultAskBefore = FirstAskBefore + Device.AlsoAskBefore;

    private static readonly HashSet<string> Messengers = new(StringComparer.OrdinalIgnoreCase)
    {
        "slack", "discord", "teams", "ms-teams", "teams-for-linux", "whatsapp", "whatsapp.root", "telegram", "signal", "messenger", "zoom",
        // What these are called on a phone, where the app's name is all there is to go by.
        "messages", "whatsapp business", "instagram", "snapchat", "line", "viber", "wechat",
    };

    private static readonly HashSet<string> Terminals = new(StringComparer.OrdinalIgnoreCase)
    {
        "WindowsTerminal", "cmd", "powershell", "pwsh", "powershell_ise", "conhost", "OpenConsole", "wsl", "ubuntu", "debian", "bash", "mintty", "alacritty", "wezterm-gui", "putty", "termux",
        "wt", "git-bash", "git-cmd", "ConEmu", "ConEmu64", "ConEmuC", "ConEmuC64", "Hyper", "Tabby", "Warp", "kitty", "MobaXterm", "nu", "ssh",
        // On Linux.
        "terminal", "foot", "footclient", "gnome-terminal", "gnome-terminal-server", "ptyxis", "console", "kgx", "konsole", "xterm", "uxterm", "urxvt", "st", "tilix", "terminator", "xfce4-terminal", "ghostty", "wezterm", "rio", "blackbox", "cool-retro-term",
        "lxterminal", "qterminal", "mate-terminal", "terminology", "cosmicterm", "cosmic-term", "contour", "guake", "yakuake", "st-256color",
    };

    /// <summary>These wait for commands of their own kind when they're opened.</summary>
    private static readonly HashSet<string> Interpreters = new(StringComparer.OrdinalIgnoreCase) { "python", "py", "node", "irb", "lua" };

    private static readonly HashSet<string> Mail = new(StringComparer.OrdinalIgnoreCase) { "outlook", "olk", "thunderbird" };

    /// <summary>Whether a program is one of those that need watching. Where a window can go by several names, this tells which one counts.</summary>
    internal static bool Knows(string program) => Terminals.Contains(program) || Messengers.Contains(program) || Mail.Contains(program);

    private readonly Regex? _words = Build(askBefore, @"\b({0})\b"), _whole = Build(askBefore, "^({0})$");
    /// <summary>What the agent has typed on the terminal's current line, or null once that can't be told.</summary>
    private string? _line = "";

    /// <summary>Whether to ask before each command, which goes with having any kind of terminal on the list.</summary>
    private bool GuardsTerminals => _words?.IsMatch("terminal, command prompt, PowerShell") == true;

    /// <summary>Has to be called when the person says no, because what was typed is then still there, and when something was done without checking it.</summary>
    public void LostTrack() => _line = null;

    public Risk? Check(ComputerAction action, ActionTarget target)
    {
        if (GuardsTerminals && Terminals.Contains(target.Process) && Command(action) is { } command) return command;

        switch (action.Kind)
        {
            case ActionKind.Click when action.Button == MouseButton.Left:
            case ActionKind.MouseDown:
                return Named(target.ControlName);

            // Phones have controls that are slid to pay, answer or switch off.
            case ActionKind.Drag when Device.HasSliders:
                return Named(target.ControlName);

            case ActionKind.Key or ActionKind.HoldKey:
                var keys = Keys(action.Text);
                if (keys.Contains((ushort)0x10) && keys.Contains((ushort)0x2E)) return new Risk(action.Text, "Permanently delete the selected items?");
                // Outlook and others send with Alt+S.
                if (Mail.Contains(target.Process) && keys.Contains((ushort)0x12) && keys.Contains((ushort)0x53)) return new Risk(action.Text, "Send this email?");
                if (!keys.Contains((ushort)0x0D)) return keys is [0x20] ? Named(target.ControlName) : null;
                if (Messengers.Contains(target.Process)) return new Risk(action.Text, $"Send this message in {target.Process}?");
                if (keys.Contains((ushort)0x11)) return new Risk(action.Text, "Press Ctrl+Enter? In many apps this sends or submits.");
                return Named(target.ControlName);

            case ActionKind.Type:
                var text = Lines(action.Text);
                if (text.Contains('\n') && Messengers.Contains(target.Process)) return new Risk("Enter", $"Send this message in {target.Process}?");
                if (DestructiveCommand().IsMatch(action.Text)) return new Risk(action.Text, $"Type this command?\n{Shorten(action.Text, 200)}");
                // Such as in the Run box or the Start menu, which run commands without a terminal in front.
                if (GuardsTerminals && !Terminals.Contains(target.Process) && ShellWithCommand().IsMatch(action.Text)) return new Risk(action.Text, $"Type this command?\n{Shorten(action.Text, 200)}");
                // These press a button that has the keyboard, rather than typing anything.
                return text.IndexOfAny(['\n', ' ']) >= 0 ? Named(target.ControlName) : null;

            case ActionKind.System when action.Tool is { Opens: true }:
                return Opening(target);

            case ActionKind.OpenApp:
                return Opening(new ActionTarget("", action.Text));

            default:
                return null;
        }
    }

    /// <summary>Keeps track of what's being typed in a terminal, so that the question can say what is about to run.</summary>
    private Risk? Command(ComputerAction action)
    {
        switch (action.Kind)
        {
            case ActionKind.Type when Lines(action.Text) is var text && text.Contains('\n'):
                // Tab completes, so what it comes to can't be told.
                var typed = _line is null || text.Contains('\t') ? null : _line + text;
                _line = text[(text.LastIndexOf('\n') + 1)..];
                return Run(typed?.Trim());

            case ActionKind.Type:
                if (action.Text.Contains('\t')) _line = null;
                else if (_line is not null) _line += action.Text;
                return null;

            case ActionKind.Key or ActionKind.HoldKey when Keys(action.Text) is var keys && IsEnter(keys):
                // Together with another key, such as Up, it may not be this line that runs.
                var line = keys.Length == 1 ? _line?.Trim() : null;
                _line = "";
                return Run(line);

            // What's pasted runs right away if it has more than one line.
            case ActionKind.Key or ActionKind.HoldKey when Keys(action.Text) is var keys && (keys.Contains((ushort)0x11) && keys.Contains((ushort)0x56) || keys.Contains((ushort)0x10) && keys.Contains((ushort)0x2D)):
            case ActionKind.Click when action.Button != MouseButton.Left:
                _line = null;
                return new Risk("paste", "Paste into the terminal? If what was copied has more than one line, it runs right away.");

            case ActionKind.Click or ActionKind.MouseDown or ActionKind.Drag when _line is { Length: > 0 }:
                // It may have gone to another tab, with something else on its line.
                _line = null;
                return null;

            // This leaves an empty line, unless something was selected to copy. Then what's there was already in doubt.
            case ActionKind.Key when Keys(action.Text) is [0x11, 0x43]:
                if (_line is not null) _line = "";
                return null;

            case ActionKind.Key or ActionKind.HoldKey:
                // Arrows bring back old commands, Tab completes, Ctrl+V pastes and so on.
                _line = null;
                return null;

            default:
                return null;
        }
    }

    private static Risk Run(string? command)
    {
        var question = string.IsNullOrEmpty(command)
            ? "Press Enter in the terminal? This runs whatever is typed there."
            : $"Run this in the terminal?\n{Shorten(command, 300)}";
        // Having said yes to Enter for one command isn't a yes to another. If it can't be told what will run, this has to be asked.
        return new Risk("Enter", question) { MustSay = string.IsNullOrEmpty(command) ? question : command };
    }

    /// <summary>In a terminal, Ctrl+M and Ctrl+J are Enter too.</summary>
    private static bool IsEnter(ushort[] keys) => keys.Contains((ushort)0x0D) || keys.Contains((ushort)0x11) && (keys.Contains((ushort)0x4D) || keys.Contains((ushort)0x4A));

    /// <summary>With every kind of line break, all of which get typed as Enter, turned into the usual one.</summary>
    private static string Lines(string text) => text.ReplaceLineEndings("\n");

    /// <summary>An app or a web page that's opened directly, rather than by a click that would have been checked.</summary>
    private Risk? Opening(ActionTarget target)
    {
        var name = target.ControlName;
        if (Uri.TryCreate(name, UriKind.Absolute, out var link) && link.Scheme is "http" or "https")
            return _words is not null && Parts(link).Any(LinkThatActs().IsMatch) ? new Risk(name, $"Open this page? Going to it may already do something.\n{Shorten(name, 300)}") : null;
        if (GuardsTerminals && (Terminals.Contains(target.Process) || Interpreters.Contains(target.Process.TrimEnd('.', '0', '1', '2', '3', '4', '5', '6', '7', '8', '9')) || Shell().IsMatch(name))) return new Risk(name, $"Open {name}? It can run commands.");
        // Only if it's on the list by its own name, or does something by being opened. A game with "call" in it doesn't call
        // anyone, and what's inside gets checked by itself.
        return _whole?.IsMatch(name) == true || _words is not null && AppThatActs().IsMatch(name) ? new Risk(name, $"Open {name}?") : null;
    }

    /// <summary>The parts of an address that can say what a page does, such as /delete and ?action=unsubscribe. The rest is what it's about.</summary>
    private static IEnumerable<string> Parts(Uri link) => link.AbsolutePath.Split('/')
        .Concat(link.Query.TrimStart('?').Split('&').Select(pair => pair.Split('=', 2)).Where(pair => pair.Length == 1 || Doing().IsMatch(pair[0])).Select(pair => pair[^1]))
        .Select(part => Separators().Replace(Uri.UnescapeDataString(part), " ").Trim()).Where(part => part.Length > 0);

    private Risk? Named(string control)
    {
        // Long names are documents and list items that happen to contain a word like "send", not buttons.
        if (_words is null || control.Length is 0 or > 60 || !_words.IsMatch(control)) return null;
        return new Risk(control, $"{Device.Click} \"{control}\"?");
    }

    /// <summary>Whether an approval the person gave for one control covers this one.</summary>
    public static bool Covers(string approved, string control)
    {
        string a = Normalize(approved), b = Normalize(control);
        return a.Length > 0 && b.Length > 0 && (a == b || Regex.IsMatch(b, $@"\b{Regex.Escape(a)}\b") || Regex.IsMatch(a, $@"\b{Regex.Escape(b)}\b"));
    }

    /// <summary>
    /// Whether a question has these words in it, however they're spaced, and not as the start of something longer: a yes to
    /// "npm run deploy:staging" or "npm run deploy --dry-run" isn't one to "npm run deploy".
    /// </summary>
    public static bool Mentions(string question, string words)
    {
        static string Plain(string s) => Regex.Replace(s, @"\s+", " ").Trim().ToLowerInvariant();
        return Regex.IsMatch(Plain(question), $@"(?<![\w-]){Regex.Escape(Plain(words))}(?=[""'`”’)\],.;!?]*(\s(?![-&|<>])|$))");
    }

    private static string Normalize(string s) => s.Trim().Trim('"').ToLowerInvariant().Replace("return", "enter");

    private static Regex? Build(IEnumerable<string> words, string around)
    {
        var parts = words.Select(w => w.Trim()).Where(w => w.Length > 0).Select(Regex.Escape).ToArray();
        return parts.Length == 0 ? null : new Regex(string.Format(around, string.Join('|', parts)), RegexOptions.IgnoreCase);
    }

    private static ushort[] Keys(string text)
    {
        try { return KeyNames.ParseChord(text); }
        catch (ArgumentException) { return []; }
    }

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    [GeneratedRegex(@"\b(rm\s+-\w*[rf]|rmdir\s+/s|rd\s+/s|del\s+/|Remove-Item|Format-Volume|format\s+[a-z]:|diskpart|reg\s+delete|git\s+push\s+.*(-f\b|--force)|git\s+reset\s+--hard|shutdown\s+(/|-|now\b)|mkfs|dd\s+.*\bof=)", RegexOptions.IgnoreCase)]
    private static partial Regex DestructiveCommand();

    // Also with a folder in front, in quotes, or with its option stuck to it, as in cmd/c.
    [GeneratedRegex(@"^\s*""?(?![a-z][a-z0-9+.-]*://)([^""\s]*[\\/])?((powershell|pwsh|cmd|wsl|bash|wt|mshta|wscript|cscript|rundll32|regsvr32|%comspec%)(\.exe)?""?\s+\S|(cmd(\.exe)?|%comspec%)""?/[a-z]|((z|fi|da)?sh\s+-c|sudo|pkexec|doas)\s+\S)", RegexOptions.IgnoreCase)]
    private static partial Regex ShellWithCommand();

    [GeneratedRegex(@"\b(terminal|command prompt|powershell|pwsh|bash|shell|console|wsl|ubuntu|debian|kali|cygwin|msys2?|anaconda prompt|miniforge prompt|git cmd|putty)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Shell();

    // At the start of a few words. In a longer part it's more likely the title of an article.
    [GeneratedRegex(@"^(delete|remove|unsubscribe|deactivate|confirm|authorize|log ?out|sign ?out)( [^ ]+){0,2}$", RegexOptions.IgnoreCase)]
    private static partial Regex LinkThatActs();

    [GeneratedRegex(@"\b(uninstall|uninstaller|reset|shut ?down|restart|log ?off|sign ?out)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AppThatActs();

    [GeneratedRegex("^(do|op|cmd|act|action|command|operation|method)$", RegexOptions.IgnoreCase)]
    private static partial Regex Doing();

    [GeneratedRegex(@"[\s+_-]+")]
    private static partial Regex Separators();
}
