namespace Cloudive.UI;

/// <summary>What Cloudive's ordinary windows have in common: a strip of sky at the top, and floating rather than being tiled.</summary>
internal static class OwnWindow
{
    /// <summary>How much room there is on the monitor the person is using, if that's known.</summary>
    public static Func<System.Drawing.Size?> Room { get; set; } = () => null;

    public static Gtk.Window New(string title, string heading, int wide, int tall, int header, Gtk.Widget content)
    {
        // On a small screen, or one where everything is enlarged, the buttons at the bottom still have to be in reach.
        if (Room() is { } room) (wide, tall) = (Math.Min(wide, room.Width * 94 / 100), Math.Min(tall, room.Height * 94 / 100));
        var window = Gtk.Window.New();
        window.SetTitle(title);
        window.SetIconName("cloudive");
        window.SetDecorated(false);
        window.Class("sky");
        window.SetOverflow(Gtk.Overflow.Hidden);
        window.SetChild(Ui.Column(0, Sky.Header(heading, header, window.Close), content.Place(wide: true, tall: true)));

        // Hyprland floats a window if it can only have one size when it opens. After that, it can be any.
        window.SetSizeRequest(wide, tall);
        window.SetResizable(false);
        window.OnMap += (_, _) => new Timer(() =>
        {
            window.SetSizeRequest(Math.Min(wide, 380), Math.Min(tall, 240));
            window.SetDefaultSize(wide, tall);
            window.SetResizable(true);
        }).Start(250);

        var keys = Gtk.EventControllerKey.New();
        keys.OnKeyPressed += (_, about) =>
        {
            if (about.Keyval != 0xFF1B) return false;
            window.Close();
            return true;
        };
        window.AddController(keys);
        return window;
    }

    public static Gtk.ScrolledWindow Scroll(Gtk.Widget child)
    {
        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetChild(child);
        return scroll.Place(wide: true, tall: true);
    }

    /// <summary>A field for more than one line.</summary>
    public static (Gtk.Widget Frame, Gtk.TextView Text) Field(string name, int least, int most)
    {
        var text = Gtk.TextView.New();
        text.SetWrapMode(Gtk.WrapMode.WordChar);
        text.SetAcceptsTab(false);
        text.Named(name);
        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetMinContentHeight(least);
        if (most > 0)
        {
            scroll.SetPropagateNaturalHeight(true);
            scroll.SetMaxContentHeight(most);
        }
        scroll.SetChild(text);
        return (scroll.Class("field"), text);
    }
}
