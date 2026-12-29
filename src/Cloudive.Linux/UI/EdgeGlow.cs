using System.Drawing;

namespace Cloudive.UI;

/// <summary>
/// A blue glow around the edge of the monitor the agent is using, which slowly breathes. It's four thin strips rather than one
/// window over the whole screen, which would have to be redrawn in full for every frame of the animation.
/// </summary>
internal sealed class EdgeGlow
{
    /// <summary>How much of the glow is left at the end of each breath out.</summary>
    private const double Dimmest = 0.35;
    private const double Breath = 3800;

    private readonly (Layer.Edge Edge, Gtk.Window Window, Gtk.DrawingArea Area)[] _strips;
    private readonly Glide _shown;
    private bool _on;
    private double _light = 1;

    public EdgeGlow()
    {
        _strips = Enum.GetValues<Layer.Edge>().Select(edge =>
        {
            var area = Gtk.DrawingArea.New();
            var window = Layer.NewWindow("glow", over: true, area);
            area.SetDrawFunc((_, on, wide, tall) => Draw(on, edge, wide, tall));
            window.OnMap += (_, _) => Layer.SetClickable(window, null);
            return (edge, window, area);
        }).ToArray();
        _shown = new Glide(_strips[0].Area, 0, _ => Redraw());
    }

    public IEnumerable<Gtk.Window> Windows => _strips.Select(strip => strip.Window);

    private void Redraw()
    {
        foreach (var (_, _, area) in _strips) area.QueueDraw();
    }

    public void Show(string monitor, Rectangle screen)
    {
        var depth = Math.Clamp(Math.Min(screen.Width, screen.Height) / 20, 36, 110);
        foreach (var (edge, window, _) in _strips)
        {
            Layer.SetMonitor(window, monitor);
            // Above and below, they go all the way across, corners included.
            if (edge is Layer.Edge.Top or Layer.Edge.Bottom)
            {
                Layer.Stick(window, (edge, 0), (Layer.Edge.Left, 0), (Layer.Edge.Right, 0));
                window.SetSizeRequest(-1, depth);
            }
            else
            {
                Layer.Stick(window, (edge, 0), (Layer.Edge.Top, depth), (Layer.Edge.Bottom, depth));
                window.SetSizeRequest(depth, -1);
            }
            window.SetVisible(true);
        }
        if (_on) return;
        _on = true;
        _shown.To(1, 450);
        if (!Glide.Enabled) return;
        var last = 0L;
        _strips[0].Area.AddTickCallback((_, clock) =>
        {
            if (!_on) return false;
            var now = clock.GetFrameTime();
            // It's slow enough to look the same at a third of the frame rate, and this can run for minutes.
            if (now - last < 45_000) return true;
            last = now;
            _light = Dimmest + (1 - Dimmest) * (0.5 + 0.5 * Math.Cos(now / 1000.0 / Breath * 2 * Math.PI));
            Redraw();
            return true;
        });
    }

    public void Hide()
    {
        if (!_on) return;
        _on = false;
        _shown.To(0, 300, done: () => { if (!_on) foreach (var window in Windows) window.SetVisible(false); });
    }

    private void Draw(Cairo.Context on, Layer.Edge edge, int wide, int tall)
    {
        var flat = edge is Layer.Edge.Top or Layer.Edge.Bottom;
        var depth = flat ? tall : wide;
        Tone color = 0x38BDF8;
        for (var i = 0; i < depth; i++)
        {
            color.Use(on, Strength(i / (double)depth) * _light * _shown.Value);
            var at = edge is Layer.Edge.Top or Layer.Edge.Left ? i : depth - 1 - i;
            if (flat)
            {
                // The corners also get the light from the side, so each line stops where that is brighter.
                on.Rectangle(i, at, wide - 2 * i, 1);
                on.Fill();
                on.Rectangle(i, edge == Layer.Edge.Top ? i + 1 : 0, 1, depth - i - 1);
                on.Rectangle(wide - 1 - i, edge == Layer.Edge.Top ? i + 1 : 0, 1, depth - i - 1);
            }
            else on.Rectangle(at, 0, 1, tall);
            on.Fill();
        }
    }

    /// <summary>How bright it is, from 0 at the edge of the screen to 1 where it ends.</summary>
    private static double Strength(double at)
    {
        ReadOnlySpan<(double At, double Alpha)> stops = [(0, 0.92), (0.07, 0.59), (0.24, 0.33), (0.55, 0.12), (1, 0)];
        for (var i = 1; i < stops.Length; i++)
            if (at <= stops[i].At) return stops[i - 1].Alpha + (stops[i].Alpha - stops[i - 1].Alpha) * (at - stops[i - 1].At) / (stops[i].At - stops[i - 1].At);
        return 0;
    }
}
