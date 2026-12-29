using System.Drawing;
using Cloudive.Native;
using Monitor = Cloudive.Native.Monitor;

namespace Cloudive.UI;

/// <summary>A ring drawn over the screen: a brief flash where the agent clicks, or a lasting highlight with a label.</summary>
internal sealed class PointerWindow
{
    private const int Wide = 640, Tall = 180, Edge = 6, Ring = 26;

    private readonly Hyprland _hyprland;
    private readonly Gtk.Window _window;
    private readonly Gtk.DrawingArea _ring = Gtk.DrawingArea.New();
    private readonly Gtk.Label _label = Ui.Words("", "pointer-label");
    private readonly Timer _hide;
    private readonly Glide _pulse;
    private bool _pinned;

    public PointerWindow(Hyprland hyprland)
    {
        _hyprland = hyprland;
        _hide = new Timer(Clear);
        _pulse = new Glide(_ring, 1, _ => _ring.QueueDraw());
        _ring.SetDrawFunc((_, on, wide, tall) =>
        {
            foreach (var (width, color, strength) in new[] { (8.0, (Tone)0x000000, 0.25), (4.0, (Tone)Skin.Now.Sky, 1.0) })
            {
                on.Arc(wide / 2.0, tall / 2.0, Ring * _pulse.Value, 0, Math.PI * 2);
                on.LineWidth = width;
                color.Use(on, strength);
                on.Stroke();
            }
        });
        _label.SetEllipsize(Pango.EllipsizeMode.End);
        _label.SetLines(2);
        _label.SetMaxWidthChars(36);
        var over = Gtk.Overlay.New();
        over.SetChild(_ring);
        over.AddOverlay(_label);
        _window = Layer.NewWindow("pointer", over: true, over);
        _window.SetSizeRequest(Wide, Tall);
        _window.OnMap += (_, _) => Layer.SetClickable(_window, null);
    }

    public Gtk.Window Window => _window;

    public void Flash(Px at)
    {
        if (_pinned) return;
        MoveTo(at, "");
        _hide.Start(650);
    }

    public void Pin(Px at, string label)
    {
        _hide.Stop();
        _pinned = true;
        MoveTo(at, label);
    }

    public void Clear()
    {
        _hide.Stop();
        _pinned = false;
        _window.SetVisible(false);
    }

    private void MoveTo(Px at, string label)
    {
        Monitor? monitor;
        try { monitor = _hyprland.Monitors().FirstOrDefault(m => m.Bounds.Contains(at.X, at.Y)); }
        catch (InvalidOperationException) { return; }
        if (monitor is null) return;
        var (x, y) = (at.X - monitor.Bounds.X, at.Y - monitor.Bounds.Y);
        _label.SetText(label);
        _label.SetVisible(label.Length > 0);
        // The label goes above the ring when there's no room below it, and to the side it can be read on.
        // Near a side, part of this is off the screen, and all of the label has to be on it.
        var (left, right) = (Math.Max(0, Wide / 2 - x), Math.Max(0, x + Wide / 2 - monitor.Bounds.Width));
        _label.Measure(Gtk.Orientation.Horizontal, -1, out _, out var wide, out _, out _);
        var (pushLeft, pushRight) = (left > (Wide - wide) / 2 - Edge, right > (Wide - wide) / 2 - Edge);
        _label.Place(pushLeft ? Gtk.Align.Start : pushRight ? Gtk.Align.End : Gtk.Align.Center, y + Tall / 2 > monitor.Bounds.Height ? Gtk.Align.Start : Gtk.Align.End, start: pushLeft ? left + Edge : 0, end: pushRight ? right + Edge : 0);
        Layer.SetMonitor(_window, monitor.Name);
        Layer.Stick(_window, (Layer.Edge.Left, x - Wide / 2), (Layer.Edge.Top, y - Tall / 2));
        _window.SetVisible(true);
        _pulse.Set(1.35);
        Pulse(label.Length > 0);
    }

    private void Pulse(bool goesOn) => _pulse.To(_pulse.Goal > 1 ? 0.9 : 1.35, goesOn ? 750 : 300, done: () => { if (goesOn && _pinned && Glide.Enabled && _window.GetMapped()) Pulse(true); });
}
