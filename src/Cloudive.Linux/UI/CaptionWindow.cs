using System.Drawing;
using Cloudive.Agent;
using Cloudive.Native;

namespace Cloudive.UI;

/// <summary>
/// What the AI says, across the bottom of the screen like subtitles. Clicks go straight through it. Anything long is
/// shown a piece at a time, each for as long as it takes to read.
/// </summary>
public partial class CaptionWindow
{
    // At the usual size.
    private const int Widest = 760, FromBottom = 40;

    private enum Tone { Said, Heard, Wrong }

    private readonly AppSettings _settings;
    private readonly Hyprland _hyprland;
    private readonly Func<Rectangle> _avoid;
    private readonly Gtk.Window _window;
    private readonly Gtk.Label _words = Ui.Words("", "caption");
    private readonly Glide _shown;
    private readonly Timer _next;
    private List<string> _pages = [];
    private int _page;
    private bool _on, _held;

    /// <param name="avoid">What part of the desktop the bar covers.</param>
    internal CaptionWindow(AppSettings settings, Hyprland hyprland, Func<Rectangle> avoid)
    {
        (_settings, _hyprland, _avoid) = (settings, hyprland, avoid);
        _words.SetJustify(Gtk.Justification.Center);
        _words.SetXalign(0.5f);
        _window = Layer.NewWindow("captions", over: false, _words);
        _window.OnMap += (_, _) => Layer.SetClickable(_window, null);
        _shown = new Glide(_words, 0, value => _words.SetOpacity(value));
        _next = new Timer(Advance);
    }

    internal Gtk.Window Window => _window;
    /// <summary>The part of the desktop it covers. Empty when it isn't showing.</summary>
    internal Rectangle Covers { get; private set; }

    /// <summary>Something the AI said.</summary>
    public void Say(string text) => Play(text, Tone.Said);

    /// <summary>What it heard the person say, so they can tell whether it got that right.</summary>
    public void Echo(string text) => Play($"“{text}”", Tone.Heard);

    public void Warn(string text) => Play(text, Tone.Wrong);

    /// <summary>Stays until something else is said or <see cref="Release"/> is called.</summary>
    public void Hold(string text) => Play(text, Tone.Said, hold: true);

    /// <summary>Takes away what was being held, but nothing else.</summary>
    public void Release()
    {
        if (_held) Clear();
    }

    public void Clear()
    {
        _next.Stop();
        (_on, _held) = (false, false);
        _shown.To(0, 220, done: () => { if (_on) return; _window.SetVisible(false); Covers = Rectangle.Empty; });
    }

    private void Play(string text, Tone tone, bool hold = false)
    {
        var pages = Pages(text);
        if (pages.Count == 0) return;
        // Such as a download's percentage, which would otherwise flicker with every step.
        var ticking = hold && _held;
        (_pages, _page, _held) = (pages, 0, hold);
        _words.RemoveCssClass("heard");
        _words.RemoveCssClass("wrong");
        if (tone != Tone.Said) _words.AddCssClass(tone == Tone.Heard ? "heard" : "wrong");
        Turn(jump: ticking);
        // All of it at once, because a screen reader keeps its own pace.
        if (!ticking) _words.Tell(string.Join(" ", pages));
    }

    private void Advance()
    {
        if (++_page < _pages.Count) Turn(jump: false);
        else Clear();
    }

    private void Turn(bool jump)
    {
        var text = _pages[_page];
        _words.SetText(text);
        _words.SetDirection(AnswerText.RightToLeft(text) ? Gtk.TextDirection.Rtl : Gtk.TextDirection.Ltr);
        _next.Stop();
        if (!_held) _next.Start(TimeToRead(text, last: _page == _pages.Count - 1));
        var first = !_on;
        _on = true;
        Place();
        if (jump) return;
        _shown.Set(first ? 0 : 0.35);
        _shown.To(1, 200);
    }

    /// <summary>Moves it out of the bar's way, if it's showing.</summary>
    public void Reposition()
    {
        if (_on) Place();
    }

    /// <summary>Puts it on the monitor the person is using.</summary>
    private void Place()
    {
        try
        {
            var at = _hyprland.Cursor();
            var monitors = _hyprland.Monitors();
            if ((monitors.FirstOrDefault(m => m.Bounds.Contains(at.X, at.Y)) ?? monitors.FirstOrDefault()) is not { } monitor) return;
            var size = _settings.BarSize / 100.0;
            var most = (int)Math.Min(Widest * size, monitor.Bounds.Width * 0.94);
            _words.SetSizeRequest(-1, -1);
            _words.Measure(Gtk.Orientation.Horizontal, -1, out _, out var natural, out _, out _);
            var wide = Math.Min(natural, most);
            _words.SetSizeRequest(wide, -1);
            _words.Measure(Gtk.Orientation.Vertical, wide, out _, out var tall, out _, out _);
            _window.SetDefaultSize(wide, tall);

            var bottom = (int)(FromBottom * size);
            // Above the bar, if that would be in the way.
            var (there, bar) = (new Rectangle(monitor.Bounds.X + (monitor.Bounds.Width - wide) / 2, monitor.Bounds.Bottom - bottom - tall, wide, tall), _avoid());
            if (!bar.IsEmpty && bar.IntersectsWith(there)) bottom = monitor.Bounds.Bottom - bar.Top + 10;
            Covers = there with { Y = monitor.Bounds.Bottom - bottom - tall };
            Layer.SetMonitor(_window, monitor.Name);
            Layer.Stick(_window, (Layer.Edge.Bottom, bottom));
            _window.SetVisible(true);
        }
        catch (InvalidOperationException) { }
    }
}
