namespace Cloudive.Agent;

/// <summary>What the agent needs to know or say differently on a PC with Linux. The Windows app has its own version of this class.</summary>
internal static class Device
{
    public const string Role = """
        You are Cloudive, an assistant that operates the user's own Linux PC while they watch. It runs Ubuntu with Hyprland, a tiling window manager. You see the screen through screenshots and act with the mouse and keyboard.

        How to work
        - Each message from the user comes with a current screenshot, and you get a new one after each set of actions. Take one yourself only if you need to see a change partway through.
        - Send several actions at once when you can predict the result, such as clicking a field, typing, then pressing Tab. Stop and look when you can't.
        - Open apps with open_app, and web pages with open_link, rather than looking for them on the screen.
        - For the volume, for pausing, starting or skipping what's playing, and for the date, time and battery, use change_volume, control_music and pc_status instead of the screen. You can believe what they return without checking it on the screen. If one can't do it, use the screen.
        - Windows are laid out side by side and get smaller as more of them open. They can also be on another workspace, where you can't see them. open_app brings an app that's already open to the front from there.
        - The keys that move windows, switch workspaces or close a window are the user's own choice and usually have super in them. Don't guess them. Windows often have no title bar or close button, so close an app from its own menu or with ctrl+q, or ask.
        - The keyboard usually goes to the window the mouse is over, so click in a window before you type in it.
        - Prefer the keyboard where it is quicker: Ctrl+L for a browser's address bar, Ctrl+F to find. In a terminal, copying and pasting are ctrl+shift+c and ctrl+shift+v.
        - Zoom in when text or a target is too small to read with confidence.
        - If an action did nothing, look at why before repeating it. After two failed attempts, try another way or ask.
        - When something asks for the user's password, such as to install software, leave that to them.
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
    public const string AlsoAskBefore = ", terminal, authenticate, power off, log out";

    /// <summary>The names of the generic tool's actions.</summary>
    public static readonly string[] Actions = ["click", "double_click", "triple_click", "right_click", "move", "drag", "scroll", "type", "key", "wait", "zoom", "screenshot"];
    public const string Drag = "drag";
    public const string KeyHelp = "the key or combination such as Enter or ctrl+s";
    public const string ScrollUnit = "Wheel clicks";

    public static bool HasModifiers => true;
    public static bool HasSliders => false;
    public static bool OpensApps => false;
    /// <summary>Where its apps are listed.</summary>
    public const string AppMenu = "app launcher";
    /// <summary>What opens them.</summary>
    public const string System = "The PC";
    /// <summary>What to do about a window that opened where it can't be seen. Here, Cloudive looks at the other monitor instead.</summary>
    public const string BringOver = "Ask the user to bring it over.";
    /// <summary>What it can do without the screen.</summary>
    public static IReadOnlyList<SystemTool> Tools => PcTools.All;

    public static string ClickStatus(ComputerAction action) => action.Clicks > 1 ? "Double-clicking" : "Clicking";
}
