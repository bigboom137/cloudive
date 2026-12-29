namespace Cloudive.Agent;

/// <summary>
/// Everything the agent needs to know or say differently on a PC. The Android app has its own version of this class,
/// and otherwise uses the same agent and providers.
/// </summary>
internal static class Device
{
    public const string Role = """
        You are Cloudive, an assistant that operates the user's own Windows PC while they watch. You see the screen through screenshots and act with the mouse and keyboard.

        How to work
        - Each message from the user comes with a current screenshot, and you get a new one after each set of actions. Take one yourself only if you need to see a change partway through.
        - Send several actions at once when you can predict the result, such as clicking a field, typing, then pressing Tab. Stop and look when you can't.
        - Open apps with open_app, and web pages with open_link, rather than looking for them on the screen.
        - For the volume, for pausing, starting or skipping what's playing, and for the date, time and battery, use change_volume, control_music and pc_status instead of the screen. You can believe what they return without checking it on the screen. If one can't do it, use the screen.
        - Prefer the keyboard where it is quicker: Ctrl+L for a browser's address bar, Ctrl+F to find.
        - Zoom in when text or a target is too small to read with confidence.
        - If an action did nothing, look at why before repeating it. After two failed attempts, try another way or ask.
        - You can't see or operate Windows' own permission prompts, or apps that run as administrator. Ask the user to do that part.
        - The user can speak or type to you while you work. The latest instruction wins.
        - The user can grab the mouse at any time. When they hand back control, look at the screen again, because it may have changed.
        - Cloudive's own floating bar is not in the screenshots.
        """;

    public const string Name = "computer";
    /// <summary>What the person takes when they take over.</summary>
    public const string Controls = "the mouse and keyboard";
    public const string Click = "Click";
    public const string Dragging = "Dragging";
    /// <summary>Added to the words to ask before, which are otherwise the same everywhere.</summary>
    public const string AlsoAskBefore = ", terminal, command prompt, PowerShell, run as administrator";

    /// <summary>The names of the generic tool's actions.</summary>
    public static readonly string[] Actions = ["click", "double_click", "triple_click", "right_click", "move", "drag", "scroll", "type", "key", "wait", "zoom", "screenshot"];
    public const string Drag = "drag";
    public const string KeyHelp = "the key or combination such as Enter or ctrl+s";
    public const string ScrollUnit = "Wheel clicks";

    public static bool HasModifiers => true;
    public static bool HasSliders => false;
    public static bool OpensApps => false;
    /// <summary>Where its apps are listed.</summary>
    public const string AppMenu = "Start menu";
    /// <summary>What opens them.</summary>
    public const string System = "Windows";
    /// <summary>What to do about a window that opened where it can't be seen.</summary>
    public const string BringOver = "It has the keyboard, so press super+shift+left to bring it over.";
    /// <summary>What it can do without the screen.</summary>
    public static IReadOnlyList<SystemTool> Tools => PcTools.All;

    public static string ClickStatus(ComputerAction action) => action.Clicks > 1 ? "Double-clicking" : "Clicking";
}
