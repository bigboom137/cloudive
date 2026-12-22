using System.Text.RegularExpressions;
using System.Windows.Automation;
using Cloudive.Native;

namespace Cloudive.Agent;

/// <summary>What an action is about to touch, as Windows reports it rather than as the model describes it.</summary>
public sealed record ActionTarget(string Process, string ControlName);

/// <param name="Control">The button or key that triggers the step, matched against what the person already approved.</param>
/// <param name="Question">What to ask the person.</param>
public sealed record Risk(string Control, string Question);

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

    public const string DefaultAskBefore = FirstAskBefore + ", terminal, command prompt, PowerShell, run as administrator";

    private static readonly HashSet<string> Messengers = new(StringComparer.OrdinalIgnoreCase)
    {
        "slack", "discord", "teams", "ms-teams", "whatsapp", "whatsapp.root", "telegram", "signal", "messenger", "zoom",
    };

    private static readonly HashSet<string> Terminals = new(StringComparer.OrdinalIgnoreCase)
    {
        "WindowsTerminal", "cmd", "powershell", "pwsh", "powershell_ise", "conhost", "OpenConsole", "wsl", "ubuntu", "debian", "bash", "mintty", "alacritty", "wezterm-gui", "putty",
    };

    private readonly Regex? _words = Build(askBefore);
    /// <summary>What the agent has typed on the terminal's current line, or null once that can't be told.</summary>
    private string? _line = "";

    /// <summary>Whether to ask before each command, which goes with having any kind of terminal on the list.</summary>
    private bool GuardsTerminals => _words?.IsMatch("terminal, command prompt, PowerShell") == true;

    /// <summary>Has to be called when the person says no, because what was typed is then still there.</summary>
    public void Declined() => _line = null;

    public Risk? Check(ComputerAction action, ActionTarget target)
    {
        if (GuardsTerminals && Terminals.Contains(target.Process) && Command(action) is { } command) return command;

        switch (action.Kind)
        {
            case ActionKind.Click when action.Button == MouseButton.Left:
            case ActionKind.MouseDown:
                return Named(target.ControlName);

            case ActionKind.Key or ActionKind.HoldKey:
                var keys = Keys(action.Text);
                if (keys.Contains((ushort)0x10) && keys.Contains((ushort)0x2E)) return new Risk(action.Text, "Permanently delete the selected items?");
                if (!keys.Contains((ushort)0x0D)) return keys is [0x20] ? Named(target.ControlName) : null;
                if (Messengers.Contains(target.Process)) return new Risk(action.Text, $"Send this message in {target.Process}?");
                if (keys.Contains((ushort)0x11)) return new Risk(action.Text, "Press Ctrl+Enter? In many apps this sends or submits.");
                return Named(target.ControlName);

            case ActionKind.Type:
                if (action.Text.Contains('\n') && Messengers.Contains(target.Process)) return new Risk("Enter", $"Send this message in {target.Process}?");
                if (DestructiveCommand().IsMatch(action.Text)) return new Risk(action.Text, $"Type this command?\n{Shorten(action.Text, 200)}");
                // Such as in the Run box or the Start menu, which run commands without a terminal in front.
                if (GuardsTerminals && ShellWithCommand().IsMatch(action.Text)) return new Risk(action.Text, $"Type this command?\n{Shorten(action.Text, 200)}");
                return null;

            default:
                return null;
        }
    }

    /// <summary>Keeps track of what's being typed in a terminal, so that the question can say what is about to run.</summary>
    private Risk? Command(ComputerAction action)
    {
        switch (action.Kind)
        {
            case ActionKind.Type when action.Text.IndexOfAny(['\n', '\r']) >= 0:
                var typed = _line + action.Text;
                _line = action.Text[(action.Text.LastIndexOfAny(['\n', '\r']) + 1)..];
                return Run(typed.Trim());

            case ActionKind.Type:
                if (_line is not null) _line += action.Text;
                return null;

            case ActionKind.Key or ActionKind.HoldKey when Keys(action.Text).Contains((ushort)0x0D):
                var line = _line?.Trim();
                _line = "";
                return Run(line);

            case ActionKind.Key or ActionKind.HoldKey:
                // Arrows bring back old commands, Tab completes, Ctrl+V pastes and so on.
                _line = null;
                return null;

            default:
                return null;
        }
    }

    private static Risk Run(string? command) => new("Enter", string.IsNullOrEmpty(command)
        ? "Press Enter in the terminal? This runs whatever is typed there."
        : $"Run this in the terminal?\n{Shorten(command, 300)}");

    private Risk? Named(string control)
    {
        // Long names are documents and list items that happen to contain a word like "send", not buttons.
        if (_words is null || control.Length is 0 or > 60 || !_words.IsMatch(control)) return null;
        return new Risk(control, $"Click \"{control}\"?");
    }

    /// <summary>Whether an approval the person gave for one control covers this one.</summary>
    public static bool Covers(string approved, string control)
    {
        string a = Normalize(approved), b = Normalize(control);
        return a.Length > 0 && b.Length > 0 && (a == b || Regex.IsMatch(b, $@"\b{Regex.Escape(a)}\b") || Regex.IsMatch(a, $@"\b{Regex.Escape(b)}\b"));
    }

    private static string Normalize(string s) => s.Trim().Trim('"').ToLowerInvariant().Replace("return", "enter");

    private static Regex? Build(IEnumerable<string> words)
    {
        var parts = words.Select(w => w.Trim()).Where(w => w.Length > 0).Select(Regex.Escape).ToArray();
        return parts.Length == 0 ? null : new Regex($@"\b({string.Join('|', parts)})\b", RegexOptions.IgnoreCase);
    }

    private static ushort[] Keys(string text)
    {
        try { return KeyNames.ParseChord(text); }
        catch (ArgumentException) { return []; }
    }

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    [GeneratedRegex(@"\b(rm\s+-\w*[rf]|rmdir\s+/s|rd\s+/s|del\s+/|Remove-Item|Format-Volume|format\s+[a-z]:|diskpart|reg\s+delete|git\s+push\s+.*(-f\b|--force)|git\s+reset\s+--hard|shutdown\s+/)", RegexOptions.IgnoreCase)]
    private static partial Regex DestructiveCommand();

    [GeneratedRegex(@"^\s*(powershell|pwsh|cmd|wsl|bash)(\.exe)?\s+\S", RegexOptions.IgnoreCase)]
    private static partial Regex ShellWithCommand();
}

/// <summary>Asks Windows UI Automation what is under the cursor or has focus.</summary>
internal static class TargetProbe
{
    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(600);

    public static async Task<ActionTarget> InspectAsync(Px? click)
    {
        var process = Win32.ProcessName(Win32.GetForegroundWindow());
        // Unresponsive apps can hang these calls. A slow answer counts as no answer.
        var lookup = Task.Run(() => ControlName(click));
        var name = await Task.WhenAny(lookup, Task.Delay(Limit)) == lookup ? await lookup : "";
        return new ActionTarget(process, name);
    }

    private static string ControlName(Px? click)
    {
        try
        {
            var element = click is { } p ? AutomationElement.FromPoint(new System.Windows.Point(p.X, p.Y)) : AutomationElement.FocusedElement;
            // The hit is often the text or icon inside a button, so look a little way up for the button itself.
            for (var depth = 0; element is not null && depth < 4; depth++)
            {
                var type = element.Current.ControlType;
                if (type == ControlType.Button || type == ControlType.SplitButton || type == ControlType.Hyperlink || type == ControlType.MenuItem)
                    return element.Current.Name ?? "";
                element = TreeWalker.ControlViewWalker.GetParent(element);
            }
        }
        catch (Exception e) when (e is ElementNotAvailableException or System.Runtime.InteropServices.COMException or InvalidOperationException or TimeoutException) { }
        return "";
    }
}
