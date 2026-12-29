using System.Text.RegularExpressions;
using Cloudive.Native;
using GException = GLib.GException;
using Variant = GLib.Variant;

namespace Cloudive.Agent;

/// <summary>Asks apps, the way a screen reader does, what is under the mouse or has the keyboard. Not all of them say.</summary>
internal sealed partial class TargetProbe(Hyprland hyprland)
{
    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(600);
    private const string Accessible = "org.a11y.atspi.Accessible", Component = "org.a11y.atspi.Component", Registry = "org.a11y.atspi.Registry", Root = "/org/a11y/atspi/accessible/root";
    /// <summary>Menu items of three kinds, buttons of three kinds, and links, by the numbers they go by there.</summary>
    private static readonly HashSet<uint> Pressed = [8, 35, 45, 43, 62, 129, 88];

    private Gio.DBusConnection? _bus;
    private (string Who, string Path)? _focused;

    /// <summary>Lets apps know that somebody wants to hear about their buttons. Those that were already open may not listen. Has to be called on the main thread.</summary>
    public void Start()
    {
        try
        {
            var session = Bus.Session;
            session.Set("org.a11y.Bus", "/org/a11y/bus", "org.a11y.Status", "IsEnabled", Variant.NewBoolean(true));
            if (session.Call("org.a11y.Bus", "/org/a11y/bus", "org.a11y.Bus", "GetAddress")?.At(0).Text() is not { Length: > 0 } address) return;
            _bus = Gio.DBusConnection.NewForAddressSync(address, Gio.DBusConnectionFlags.AuthenticationClient | Gio.DBusConnectionFlags.MessageBusConnection, null, null);
            _bus.SetExitOnClose(false);
            _bus.Call(Registry, "/org/a11y/atspi/registry", Registry, "RegisterEvent", Variant.NewString("object:state-changed:focused"));
            _bus.Listen(null, "org.a11y.atspi.Event.Object", "StateChanged", null, "focused", (who, path, about) => { if (about.At(1).GetInt32() == 1) _focused = (who, path); });
        }
        // Without it, the AI is still told to ask by itself.
        catch (GException) { }
    }

    public async Task<ActionTarget> InspectAsync(Px? click)
    {
        Client? window, over;
        try { (window, over) = click is { } at ? (hyprland.At(at) ?? hyprland.Active(), hyprland.Over(at)) : (hyprland.Active(), null); }
        catch (InvalidOperationException) { (window, over) = (null, null); }
        // Unresponsive apps can hang these calls. A slow answer counts as no answer.
        async Task<string> NameAsync(Client? of)
        {
            if (of is null) return "";
            var lookup = Task.Run(() => ControlName(of, click));
            return await Task.WhenAny(lookup, Task.Delay(Limit)) == lookup ? await lookup : "";
        }
        var name = await NameAsync(over);
        // Some power menus don't say what their buttons are called, but nothing in one is harmless.
        if (name.Length == 0 && over is not null && PowerMenu().IsMatch(over.Class)) name = "Log out or power off";
        // What's on top may let clicks through, and then it's about the window.
        if (name.Length == 0) name = await NameAsync(window);
        return new ActionTarget(window is null ? "" : Program(window), name);
    }

    [GeneratedRegex("logout|power|session|shutdown", RegexOptions.IgnoreCase)] private static partial Regex PowerMenu();

    /// <summary>
    /// What a window's program is called. People give terminals another class to have Hyprland treat them differently, so if any
    /// of the names there are is one that <see cref="RiskGuard"/> has to know about, it's that one.
    /// </summary>
    private static string Program(Client window)
    {
        var names = new[] { window.Class, window.FirstClass, ProgramOf(window.Process) }.Select(DesktopApps.PlainName).ToList();
        return names.Find(RiskGuard.Knows) ?? names[0];
    }

    private static string ProgramOf(int process)
    {
        try { return Path.GetFileName(File.ResolveLinkTarget($"/proc/{process}/exe", returnFinalTarget: false)?.FullName ?? ""); }
        // It has ended, or it's somebody else's.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    private string ControlName(Client window, Px? click)
    {
        if (_bus is not { } bus) return "";
        try
        {
            var found = click is { } at ? Under(bus, window, at) : _focused is { } focused && ProcessOf(bus, focused.Who) == window.Process ? focused : null;
            // The hit is often the text or icon inside a button, so look a little way up for the button itself.
            for (var depth = 0; found is { } one && depth < 4; depth++)
            {
                if (bus.Call(one.Who, one.Path, Accessible, "GetRole")?.At(0).GetUint32() is { } role && Pressed.Contains(role)) return bus.Get(one.Who, one.Path, Accessible, "Name")?.Text() ?? "";
                found = Read(bus.Get(one.Who, one.Path, Accessible, "Parent"));
            }
        }
        catch (GException) { }
        return "";
    }

    private static int ProcessOf(Gio.DBusConnection bus, string who) =>
        (int)(bus.Call("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "GetConnectionUnixProcessID", Variant.NewString(who))?.At(0).GetUint32() ?? 0);

    private static (string Who, string Path)? Read(Variant? reference) =>
        reference is not null && reference.GetTypeString() == "(so)" && reference.At(1).Text() is var path && !path.EndsWith("/null", StringComparison.Ordinal) ? (reference.At(0).Text(), path) : null;

    private static IEnumerable<(string Who, string Path)> Children(Gio.DBusConnection bus, (string Who, string Path) of) =>
        bus.Call(of.Who, of.Path, Accessible, "GetChildren")?.At(0).All().Select(Read).Where(child => child is not null).Select(child => child!.Value) ?? [];

    private static (string Who, string Path)? Under(Gio.DBusConnection bus, Client window, Px at)
    {
        var app = Children(bus, (Registry, Root)).Where(one => ProcessOf(bus, one.Who) == window.Process).Select(one => ((string, string)?)one).FirstOrDefault();
        if (app is not { } owner) return null;
        var frames = Children(bus, owner).ToList();
        if (frames.Count == 0) return null;
        var frame = frames.FirstOrDefault(one => bus.Get(one.Who, one.Path, Accessible, "Name")?.Text() == window.Title, frames[0]);
        // No app knows where its window is on the screen here, so this counts from the window's own corner.
        var (x, y) = (Variant.NewInt32(at.X - window.Bounds.X), Variant.NewInt32(at.Y - window.Bounds.Y));
        var found = frame;
        // Some answer with what's right inside, and have to be asked again about that.
        for (var depth = 0; depth < 12; depth++)
        {
            if (Read(bus.Call(found.Who, found.Path, Component, "GetAccessibleAtPoint", x, y, Variant.NewUint32(1))?.At(0)) is not { } inside || inside == found) break;
            found = inside;
        }
        return found;
    }
}
