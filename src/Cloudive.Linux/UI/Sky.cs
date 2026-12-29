namespace Cloudive.UI;

public enum Weather { Calm, Windy, Racing, Sunny }

/// <summary>Draws the clouds that Cloudive is made of. The shapes are the same as in the Windows app.</summary>
internal static class Sky
{
    // The same cloud as in assets/icon.svg.
    private const string Outline = "M19.3 48A10.5 10.5 0 0 1 18.1 27.1A14.5 14.5 0 0 1 45.9 26.2A11 11 0 0 1 45.3 48Z";

    public static void Trace(Cairo.Context on, string path) => Gsk.Path.Parse(path)!.ToCairo(on);

    public static void Cloud(Cairo.Context on, double x, double y, double scaleX, double scaleY, Action paint)
    {
        on.Save();
        on.Translate(x, y);
        on.Scale(scaleX, scaleY);
        Trace(on, Outline);
        on.Restore();
        paint();
        on.Fill();
    }

    /// <summary>Fills in with colors that go over into each other from top to bottom, in thin bands.</summary>
    public static void Blend(Cairo.Context on, double top, double bottom, double left, double wide, IReadOnlyList<uint> colors, double middle = 0.5)
    {
        // Whatever was traced before is what gets filled.
        on.Save();
        on.Clip();
        const int Bands = 48;
        for (var i = 0; i < Bands; i++)
        {
            var t = (i + 0.5) / Bands;
            var (from, to, part) = colors.Count == 2 ? (colors[0], colors[1], t) : t < middle ? (colors[0], colors[1], t / middle) : (colors[1], colors[2], (t - middle) / (1 - middle));
            Tone a = from, b = to;
            new Tone(a.R + (b.R - a.R) * part, a.G + (b.G - a.G) * part, a.B + (b.B - a.B) * part).Use(on);
            var tall = (bottom - top) / Bands;
            on.Rectangle(left, top + i * tall, wide, tall + 0.6);
            on.Fill();
        }
        on.Restore();
    }

    /// <summary>The strip of sky at the top of Cloudive's windows, by which they can also be moved.</summary>
    public static Gtk.Widget Header(string title, int tall, Action close)
    {
        var picture = Gtk.DrawingArea.New();
        picture.SetContentHeight(tall);
        picture.SetDrawFunc((_, on, wide, high) =>
        {
            var colors = Skin.Now;
            on.Rectangle(0, 0, wide, high);
            Blend(on, 0, high, 0, wide, colors.SkyBand, 0.6);
            if (colors.Night)
            {
                ((Tone)0xFFF3CF).Use(on);
                foreach (var (x, y) in new[] { (440, 24), (400, 58), (330, 14), (300, 50), (262, 22), (214, 12), (180, 34), (70, 18), (24, 40) })
                {
                    on.Arc(wide - x, y * high / 64.0, 1.2, 0, Math.PI * 2);
                    on.Fill();
                }
            }
            var size = high / 64.0;
            Cloud(on, wide - 290 * size, -6 * size, 1.6 * size, 1.3 * size, () => ((Tone)colors.FarCloud).Use(on, 0.4));
            Cloud(on, wide - 200 * size, 4 * size, 2.6 * size, 1.9 * size, () => ((Tone)colors.Haze).Use(on));
        });
        Action redraw = picture.QueueDraw;
        Skin.Changed += redraw;
        picture.OnUnrealize += (_, _) => Skin.Changed -= redraw;

        var over = Gtk.Overlay.New();
        over.SetChild(picture);
        over.AddOverlay(Gtk.Label.New(title).Class("title").Place(Gtk.Align.Start, Gtk.Align.Center, start: 26, bottom: 4));
        over.AddOverlay(Ui.Button(Icon.Close, 14, "Close", close, "close").Place(Gtk.Align.End, Gtk.Align.Start, top: 8, end: 8));
        var handle = Gtk.WindowHandle.New();
        handle.SetChild(over);
        return handle;
    }

    /// <summary>What there is to see where there's nothing yet.</summary>
    public static Gtk.DrawingArea Clouds()
    {
        var picture = Gtk.DrawingArea.New();
        picture.SetContentWidth(150);
        picture.SetContentHeight(96);
        picture.SetDrawFunc((_, on, _, _) =>
        {
            Cloud(on, 70, -14, 1.25, 1.25, () => ((Tone)Skin.Now.CloudIcon[1]).Use(on, 0.35));
            Cloud(on, -14, -4, 2, 2, () => ((Tone)Skin.Now.CloudIcon[0]).Use(on));
        });
        return picture;
    }
}

/// <summary>The bar's icon: a calm cloud, wind while the AI thinks, a racing cloud while it acts, and sun when it's the person's turn.</summary>
internal sealed class SkyIcon
{
    // How long each line is that wind runs along.
    private const double Top = 68, Middle = 83, Bottom = 40, Streak = 31;
    private const string TopLine = "M6,25 L34,25 A8.5,8.5 0 1 0 25.5,16.5", MiddleLine = "M6,36 L47,36 A9,9 0 1 1 38,45", BottomLine = "M12,47 L24,47 A6,6 0 1 1 18,53";
    private const double Round = 1250;

    private readonly Glide _wind, _cloud, _across, _down, _size, _trail, _sun;
    private Weather _weather = Weather.Calm;
    private bool _moving;
    private double _time;

    public Gtk.DrawingArea Widget { get; } = Gtk.DrawingArea.New();

    public SkyIcon()
    {
        Glide New(double value) => new(Widget, value, _ => Widget.QueueDraw());
        (_wind, _cloud, _across, _down, _size, _trail, _sun) = (New(0), New(1), New(0), New(0), New(1), New(0), New(0));
        Widget.SetCanTarget(false);
        Widget.SetDrawFunc((_, on, wide, tall) => Draw(on, wide, tall));
        Skin.Changed += Widget.QueueDraw;
    }

    public void Show(Weather weather)
    {
        if (_weather == weather) return;
        _weather = weather;
        var (windy, racing, sunny) = (weather == Weather.Windy, weather == Weather.Racing, weather == Weather.Sunny);
        _wind.To(windy ? 1 : 0, windy ? 320 : 180);
        // The wind carries the cloud off, and it drifts back in once the wind drops.
        _cloud.To(windy ? 0 : 1, windy ? 200 : 300);
        _across.To(windy ? 26 : racing ? 5 : sunny ? -3 : 0, 380);
        _down.To(racing ? -5.5 : sunny ? 5 : 0, 300);
        _size.To(windy ? 0.7 : racing || sunny ? 0.88 : 1, 380);
        _trail.To(racing ? 1 : 0, 220);
        _sun.To(sunny ? 1 : 0, 520, Glide.Settle);
        if ((windy || racing) && !_moving && Glide.Enabled) Move();
    }

    /// <summary>Keeps the wind blowing for as long as there is any.</summary>
    private void Move()
    {
        _moving = true;
        var last = 0L;
        Widget.AddTickCallback((_, clock) =>
        {
            if (_weather is not (Weather.Windy or Weather.Racing) || !Widget.GetMapped()) return _moving = false;
            var now = clock.GetFrameTime();
            // Slow movement looks the same at half the frame rate, and this can run for minutes.
            if (now - last < 30_000) return true;
            last = now;
            _time = now / 1000.0;
            Widget.QueueDraw();
            return true;
        });
    }

    /// <summary>Swells the cloud while somebody is talking to it.</summary>
    public void Swell(bool on)
    {
        if (_weather == Weather.Calm && _size.Goal != (on ? 1.16 : 1)) _size.To(on ? 1.16 : 1, 180);
    }

    private void Draw(Cairo.Context on, int wide, int tall)
    {
        var colors = Skin.Now;
        var scale = Math.Min(wide, tall) / 64.0;
        on.Scale(scale, scale);
        (on.LineCap, on.LineJoin) = (Cairo.LineCap.Round, Cairo.LineJoin.Round);

        // The sun, or at night the moon, comes out when it's the person's turn.
        if (_sun.Value > 0.01)
        {
            on.Save();
            on.Translate(-8 * (1 - _sun.Value), 16 * (1 - _sun.Value));
            ((Tone)colors.Sun).Use(on, Math.Clamp(_sun.Value, 0, 1));
            on.LineWidth = 3.6;
            Sky.Trace(on, colors.Night ? "M58,5 L58,9 M56,7 L60,7 M61.5,18 L61.5,18.1 M31,7 L31,7.1" : "M44,3 L44,6 M57.4,8.6 L55.3,10.7 M63,22 L60,22 M57.4,35.4 L55.3,33.3 M30.6,8.6 L32.7,10.7");
            on.Stroke();
            Sky.Trace(on, colors.Night ? "M46,9.5 A12,12 0 1 0 56,27 A10.5,10.5 0 0 1 46,9.5 Z" : "M33,22 A11,11 0 1 1 55,22 A11,11 0 1 1 33,22 Z");
            on.Fill();
            on.Restore();
        }

        // Streaks left behind when the cloud is racing along.
        foreach (var (line, delay) in new[] { ("M5,49 L36,49", 0.0), ("M17,57 L48,57", 0.3) })
            if (_trail.Value > 0.01) Gust(on, line, Streak, delay, 0.35 * _trail.Value, _trail.Value, colors.SkyBright);

        if (_cloud.Value > 0.01)
        {
            var bob = _weather == Weather.Racing && Glide.Enabled ? 1.5 * Math.Sin(_time / 520 * Math.PI) : 0;
            on.PushGroup();
            on.Translate(_across.Value, _down.Value + bob);
            on.Translate(32, 32);
            on.Scale(_size.Value, _size.Value);
            on.Translate(-32, -32);
            Sky.Trace(on, "M19.3 48A10.5 10.5 0 0 1 18.1 27.1A14.5 14.5 0 0 1 45.9 26.2A11 11 0 0 1 45.3 48Z");
            Sky.Blend(on, 12, 48, 0, 64, colors.CloudIcon);
            on.PopGroupToSource();
            on.PaintWithAlpha(_cloud.Value);
        }

        // Blowing wind while the AI thinks: a faint shape that gusts run along.
        if (_wind.Value <= 0.01) return;
        on.Translate(-14 * (1 - _wind.Value), 0);
        // As wide as the cloud, and with its middle in the same place, so that the icon doesn't jump.
        on.Translate(5.1, 2.6);
        on.Scale(0.88, 0.88);
        // Without animation there are no gusts to see, so the shape itself has to be bold enough.
        var faint = (Glide.Enabled ? 0.4 : 1) * _wind.Value;
        Gust(on, TopLine, Top, 0, faint, _wind.Value, colors.Sky);
        Gust(on, MiddleLine, Middle, 0.15, faint, _wind.Value, colors.Sky);
        Gust(on, BottomLine, Bottom, 0.3, faint, _wind.Value, colors.Sky);
    }

    /// <summary>A line, and a bright piece that runs along it.</summary>
    /// <param name="delay">How far into each round to start, so that several don't move as one.</param>
    private void Gust(Cairo.Context on, string line, double length, double delay, double faint, double strong, Tone color)
    {
        on.LineWidth = 5;
        ((Tone)Skin.Now.SkyBright).Use(on, faint);
        Sky.Trace(on, line);
        on.Stroke();
        if (!Glide.Enabled) return;
        var t = Math.Clamp((_time % Round / Round - delay) / 0.7, 0, 1);
        if (t is 0 or 1) return;
        var dash = length * 0.55;
        var at = -dash + (length + dash) * (0.5 - 0.5 * Math.Cos(t * Math.PI));
        color.Use(on, strong);
        Sky.Trace(on, line);
        on.SetDash([dash, length * 3], -at);
        on.Stroke();
        on.SetDash([], 0);
    }
}
