using System.Runtime.InteropServices;

namespace Cloudive.UI;

/// <summary>Runs things on the thread that everything on the screen belongs to.</summary>
internal static class Ui
{
    private const int Soon = 0;

    public static void Post(Action action) => GLib.Functions.IdleAdd(Soon, () => { action(); return false; });

    public static Task<T> AskAsync<T>(Func<T> ask)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try { done.SetResult(ask()); }
            catch (Exception e) { done.SetException(e); }
        });
        return done.Task;
    }

    /// <summary>Has a screen reader say something that shows up by itself.</summary>
    public static void Tell(this Gtk.Widget widget, string text)
    {
        if (text.Length > 0) widget.Announce(text, Gtk.AccessibleAnnouncementPriority.Medium);
    }

    /// <summary>Gives something that has no words on it a name for screen readers, and a tooltip for everybody else.</summary>
    public static T Named<T>(this T widget, string name, string? tooltip = null) where T : Gtk.Widget
    {
        var value = new GObject.Value(name);
        gtk_accessible_update_property_value(widget.Handle.DangerousGetHandle(), 1, [(int)Gtk.AccessibleProperty.Label], value.Handle.DangerousGetHandle());
        GC.KeepAlive(value);
        if (tooltip is not null) widget.SetTooltipText(tooltip);
        return widget;
    }

    public static T Class<T>(this T widget, params string[] names) where T : Gtk.Widget
    {
        foreach (var name in names) widget.AddCssClass(name);
        return widget;
    }

    public static T Place<T>(this T widget, Gtk.Align? across = null, Gtk.Align? down = null, int start = 0, int top = 0, int end = 0, int bottom = 0, bool wide = false, bool tall = false) where T : Gtk.Widget
    {
        if (across is { } h) widget.SetHalign(h);
        if (down is { } v) widget.SetValign(v);
        widget.SetMarginStart(start);
        widget.SetMarginEnd(end);
        widget.SetMarginTop(top);
        widget.SetMarginBottom(bottom);
        if (wide) widget.SetHexpand(true);
        if (tall) widget.SetVexpand(true);
        return widget;
    }

    public static Gtk.Box Row(int gap, params Gtk.Widget[] children) => Fill(Gtk.Box.New(Gtk.Orientation.Horizontal, gap), children);
    public static Gtk.Box Column(int gap, params Gtk.Widget[] children) => Fill(Gtk.Box.New(Gtk.Orientation.Vertical, gap), children);

    private static Gtk.Box Fill(Gtk.Box box, Gtk.Widget[] children)
    {
        foreach (var child in children) box.Append(child);
        return box;
    }

    public static void Clear(this Gtk.Box box)
    {
        while (box.GetFirstChild() is { } child) box.Remove(child);
    }

    /// <summary>Words that go on over as many lines as they need.</summary>
    public static Gtk.Label Words(string text, params string[] classes)
    {
        var label = Gtk.Label.New(text);
        label.SetWrap(true);
        label.SetWrapMode(Pango.WrapMode.WordChar);
        label.SetNaturalWrapMode(Gtk.NaturalWrapMode.None);
        label.SetXalign(0);
        return label.Class(classes);
    }

    public static Gtk.Button Button(string words, Action click, params string[] classes)
    {
        var button = Gtk.Button.NewWithLabel(words);
        button.OnClicked += (_, _) => click();
        return button.Class(classes);
    }

    public static Gtk.Button Button(Icon icon, double size, string name, Action click, params string[] classes)
    {
        var button = Gtk.Button.New();
        button.SetChild(Icons.New(icon, size));
        button.OnClicked += (_, _) => click();
        return button.Named(name, name).Class([.. classes, "icon"]);
    }

    public static string Text(this Gtk.TextView view)
    {
        var buffer = view.GetBuffer();
        buffer.GetBounds(out var start, out var end);
        return buffer.GetText(start, end, false);
    }

    /// <summary>How high a line of words is, and how far down it the middle of its letters is, going by capital and small ones alike.</summary>
    /// <param name="size">How large the words are, in pixels.</param>
    public static (int Line, double Middle) Letters(Gtk.Widget widget, double size)
    {
        const double Unit = 1024;
        (double Line, double Middle) Measure(string letter)
        {
            var layout = widget.CreatePangoLayout(letter);
            var font = layout.GetContext().GetFontDescription()!.Copy()!;
            font.SetAbsoluteSize(size * Unit);
            layout.SetFontDescription(font);
            layout.GetExtents(out var ink, out var line);
            return (line.Height / Unit, (ink.Y - line.Y + ink.Height / 2.0) / Unit);
        }
        var (capital, small) = (Measure("H"), Measure("x"));
        return ((int)Math.Ceiling(capital.Line), (capital.Middle + small.Middle) / 2);
    }

    public static void Write(this Gtk.TextView view, string text) => view.GetBuffer().SetText(text, -1);

    public static void Copy(Gtk.Widget from, string text) => from.GetClipboard().SetText(text);

    [DllImport("libgtk-4.so.1")] private static extern void gtk_accessible_update_property_value(nint widget, int count, int[] properties, nint values);
}

/// <summary>Does something after a while, unless it's started again or stopped before that.</summary>
internal sealed class Timer(Action done)
{
    private int _round;

    public bool Running { get; private set; }

    public void Start(TimeSpan after)
    {
        var mine = ++_round;
        Running = true;
        GLib.Functions.TimeoutAdd(0, (uint)after.TotalMilliseconds, () =>
        {
            if (mine != _round) return false;
            Running = false;
            done();
            return false;
        });
    }

    public void Start(int milliseconds) => Start(TimeSpan.FromMilliseconds(milliseconds));

    public void Stop()
    {
        _round++;
        Running = false;
    }
}

/// <summary>
/// Puts windows over everything else and at an exact spot, which ordinary windows can't ask for here. Hyprland and most others
/// like it can do this. GNOME can't.
/// </summary>
internal static class Layer
{
    public enum Edge { Left, Right, Top, Bottom }
    /// <summary>Whether a window gets the keyboard: never, always while it's there, or when it's clicked.</summary>
    public enum Keys { Never, Always, WhenClicked }

    private const string Library = "libgtk4-layer-shell.so.0";
    private const int Overlay = 3;

    /// <summary>Has to come before anything else that has to do with GTK. This library changes how others talk to the compositor, and can only do that if it's there first.</summary>
    /// <returns>Whether it's installed.</returns>
    public static bool Load()
    {
        const int Now = 2, Global = 0x100;
        return dlopen(Library, Now | Global) != 0;
    }

    public static bool Supported => gtk_layer_is_supported();

    private static nint Of(Gtk.Window window) => window.Handle.DangerousGetHandle();

    /// <param name="over">Whether it may cover panels and the like, instead of keeping out of their way.</param>
    /// <param name="content">What's in it. It goes in a box of its own, which can be hidden without getting in the way of how the rest is animated.</param>
    public static Gtk.Window NewWindow(string name, bool over, Gtk.Widget content)
    {
        var window = Gtk.Window.New();
        window.SetChild(Ui.Column(0, content.Place(content.GetHalign(), content.GetValign(), wide: true, tall: true)));
        // It has to have some size until the compositor has given it one.
        window.SetDefaultSize(1, 1);
        window.SetTitle($"Cloudive {name}");
        window.SetDecorated(false);
        gtk_layer_init_for_window(Of(window));
        gtk_layer_set_namespace(Of(window), $"cloudive-{name}");
        gtk_layer_set_layer(Of(window), Overlay);
        gtk_layer_set_exclusive_zone(Of(window), over ? -1 : 0);
        gtk_layer_set_keyboard_mode(Of(window), (int)Keys.Never);
        return window.Class("clear");
    }

    public static void SetOver(Gtk.Window window, bool over) => gtk_layer_set_exclusive_zone(Of(window), over ? -1 : 0);
    public static void SetKeys(Gtk.Window window, Keys keys) => gtk_layer_set_keyboard_mode(Of(window), (int)keys);

    /// <summary>Holds a window to some edges of the screen. Between two that aren't given, it's in the middle.</summary>
    public static void Stick(Gtk.Window window, params (Edge Edge, int Gap)[] to)
    {
        foreach (var edge in Enum.GetValues<Edge>())
        {
            var gap = to.Where(t => t.Edge == edge).Select(t => (int?)t.Gap).FirstOrDefault();
            gtk_layer_set_anchor(Of(window), (int)edge, gap is not null);
            gtk_layer_set_margin(Of(window), (int)edge, gap ?? 0);
        }
    }

    public static void SetMonitor(Gtk.Window window, string name)
    {
        var monitors = Gdk.Display.GetDefault()!.GetMonitors();
        for (uint i = 0; i < monitors.GetNItems(); i++)
        {
            if (monitors.GetObject(i) is not Gdk.Monitor monitor || monitor.GetConnector() != name) continue;
            if (gtk_layer_get_monitor(Of(window)) != monitor.Handle.DangerousGetHandle()) gtk_layer_set_monitor(Of(window), monitor.Handle.DangerousGetHandle());
            return;
        }
    }

    /// <summary>Which part of a window takes clicks. The rest lets them through.</summary>
    /// <param name="part">Null for none of it.</param>
    public static void SetClickable(Gtk.Window window, System.Drawing.Rectangle? part)
    {
        if (window.GetSurface() is not { } surface) return;
        var area = part is { } p ? new Area { X = p.X, Y = p.Y, Width = p.Width, Height = p.Height } : default;
        var region = cairo_region_create_rectangle(ref area);
        gdk_surface_set_input_region(surface.Handle.DangerousGetHandle(), region);
        cairo_region_destroy(region);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Area { public int X, Y, Width, Height; }

    [DllImport("libc")] private static extern nint dlopen(string path, int mode);
    [DllImport("libcairo.so.2")] private static extern nint cairo_region_create_rectangle(ref Area area);
    [DllImport("libcairo.so.2")] private static extern void cairo_region_destroy(nint region);
    [DllImport("libgtk-4.so.1")] private static extern void gdk_surface_set_input_region(nint surface, nint region);
    [DllImport(Library)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool gtk_layer_is_supported();
    [DllImport(Library)] private static extern void gtk_layer_init_for_window(nint window);
    [DllImport(Library)] private static extern void gtk_layer_set_namespace(nint window, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(Library)] private static extern void gtk_layer_set_layer(nint window, int layer);
    [DllImport(Library)] private static extern void gtk_layer_set_monitor(nint window, nint monitor);
    [DllImport(Library)] private static extern nint gtk_layer_get_monitor(nint window);
    [DllImport(Library)] private static extern void gtk_layer_set_anchor(nint window, int edge, [MarshalAs(UnmanagedType.Bool)] bool on);
    [DllImport(Library)] private static extern void gtk_layer_set_margin(nint window, int edge, int gap);
    [DllImport(Library)] private static extern void gtk_layer_set_exclusive_zone(nint window, int zone);
    [DllImport(Library)] private static extern void gtk_layer_set_keyboard_mode(nint window, int mode);
}
