using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Cloudive.Agent;
using Cloudive.Native;

namespace Cloudive.UI;

/// <summary>
/// What the AI says, across the bottom of the screen like subtitles. Clicks go straight through it. Anything long is
/// shown a piece at a time, each for as long as it takes to read.
/// </summary>
public partial class CaptionWindow : Window
{
    // All of these are at the usual size.
    private const double FullWidth = 860, FullHeight = 220, FromBottom = 40;

    private static readonly Brush Said = Frozen(0xFF, 0xFF, 0xFF), Heard = Frozen(0x9A, 0xD5, 0xFA), Wrong = Frozen(0xFF, 0xA3, 0xAF);

    private readonly AppSettings _settings;
    private readonly Func<Rect> _avoid;
    private readonly DispatcherTimer _next;
    private List<string> _pages = [];
    private int _page;
    private bool _on, _held;

    /// <param name="avoid">What part of the screen the bar covers, in real pixels.</param>
    public CaptionWindow(AppSettings settings, Func<Rect> avoid)
    {
        (_settings, _avoid) = (settings, avoid);
        InitializeComponent();
        _next = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
        _next.Tick += (_, _) => Advance();
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            Win32.SetExStyle(handle, Win32.WS_EX_TRANSPARENT | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE, true);
            // The model already knows what it said, and this would cover what's under it.
            Win32.SetWindowDisplayAffinity(handle, Win32.WDA_EXCLUDEFROMCAPTURE);
        };
    }

    /// <summary>Something the AI said.</summary>
    public void Say(string text) => Play(text, Said);

    /// <summary>What it heard the person say, so they can tell whether it got that right.</summary>
    public void Echo(string text) => Play($"“{text}”", Heard);

    public void Warn(string text) => Play(text, Wrong);

    /// <summary>Stays until something else is said or <see cref="Release"/> is called.</summary>
    public void Hold(string text) => Play(text, Said, hold: true);

    /// <summary>Takes away what was being held, but nothing else.</summary>
    public void Release()
    {
        if (_held) Clear();
    }

    public void Clear()
    {
        _next.Stop();
        (_on, _held) = (false, false);
        Motion.To(Box, OpacityProperty, 0, 220, done: () => { if (!_on) Hide(); });
    }

    private void Play(string text, Brush color, bool hold = false)
    {
        var pages = Pages(text);
        if (pages.Count == 0) return;
        // Such as a download's percentage, which would otherwise flicker with every step.
        var ticking = hold && _held;
        (_pages, _page, _held) = (pages, 0, hold);
        Words.Foreground = color;
        // All of it at once, because a screen reader keeps its own pace.
        if (!ticking) Words.Announce(string.Join(" ", pages));
        Turn(jump: ticking);
    }

    private void Advance()
    {
        if (++_page < _pages.Count) Turn(jump: false);
        else Clear();
    }

    private void Turn(bool jump)
    {
        var text = _pages[_page];
        SetWords(text);
        _next.Stop();
        if (!_held)
        {
            _next.Interval = TimeToRead(text, last: _page == _pages.Count - 1);
            _next.Start();
        }
        var first = !_on;
        _on = true;
        Place();
        if (jump) return;
        Motion.Set(Box, OpacityProperty, first ? 0 : 0.35);
        Motion.To(Box, OpacityProperty, 1, 200);
        Motion.Set(Rise, TranslateTransform.YProperty, first ? 12 : 4);
        Motion.To(Rise, TranslateTransform.YProperty, 0, 280);
    }

    internal void SetWords(string text)
    {
        Words.Text = text;
        Words.FlowDirection = AnswerText.RightToLeft(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        // Its size is needed right away, and without this it would still be the size of what was there before.
        Box.InvalidateMeasure();
    }

    /// <summary>Moves it out of the bar's way, if it's showing.</summary>
    public void Reposition()
    {
        if (_on) Place();
    }

    /// <summary>Puts it on the monitor the person is using.</summary>
    private void Place()
    {
        Show();
        var handle = new WindowInteropHelper(this).Handle;
        var at = Win32.CursorPosition();
        var area = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(at.X, at.Y)).WorkingArea;
        // Move onto that monitor first, because the size in real pixels depends on its scaling.
        Win32.SetWindowPos(handle, -1, area.X, area.Y, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var size = SizeOn(area.Width / dpi, _settings.BarSize);
        Zoom.ScaleX = Zoom.ScaleY = size;
        var (width, height) = (FullWidth * size * dpi, FullHeight * size * dpi);
        Box.Measure(new Size(FullWidth, FullHeight));
        var top = Above(area.Bottom - FromBottom * size * dpi, Box.DesiredSize.Height * size * dpi, area.X + (area.Width - width) / 2, width, _avoid()) - height;
        Win32.SetWindowPos(handle, -1, (int)(area.X + (area.Width - width) / 2), (int)Math.Max(top, area.Y), (int)width, (int)height, Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
    }

    /// <summary>The same size as the bar, as far as the monitor is wide enough.</summary>
    internal static double SizeOn(double width, int percent) => Math.Min(percent / 100.0, width / FullWidth);

    /// <summary>Where the bottom of the caption goes: where it was meant to, or above the bar if that's in the way.</summary>
    internal static double Above(double bottom, double tall, double left, double wide, Rect bar) =>
        !bar.IsEmpty && bar.IntersectsWith(new Rect(left, bottom - tall, wide, tall)) ? bar.Top : bottom;

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
