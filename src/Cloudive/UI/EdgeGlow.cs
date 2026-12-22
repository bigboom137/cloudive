using System.Drawing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using Cloudive.Native;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;

namespace Cloudive.UI;

/// <summary>
/// A blue glow around the edge of the monitor the agent is using, with gusts of wind running round it. It's four thin strips rather than one window over
/// the whole screen, which would have to be redrawn in full for every frame of the animation.
/// </summary>
internal sealed class EdgeGlow
{
    internal enum Edge { Top, Bottom, Left, Right }

    private readonly (Edge Edge, Window Window)[] _strips = Enum.GetValues<Edge>().Select(e => (e, NewWindow(e))).ToArray();
    private bool _on;

    /// <param name="above">A window to stay underneath.</param>
    public void Show(Rectangle screen, nint above)
    {
        if (_on) return;
        _on = true;
        foreach (var (edge, window) in _strips)
        {
            var root = (UIElement)window.Content;
            if (!window.IsVisible) Motion.Set(root, UIElement.OpacityProperty, 0);
            window.Show();
            var place = Place(edge, screen);
            Win32.SetWindowPos(new WindowInteropHelper(window).Handle, above, place.X, place.Y, place.Width, place.Height, Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
            Motion.To(root, UIElement.OpacityProperty, 1, 450);
            Motion.Loop(((Grid)root).Children[0], UIElement.OpacityProperty, 1, 0.6, 1700);
            // They all run together, so one gust reaches each corner just as the next edge's sets off from it.
            Motion.Flow(GustPlace((Grid)root), Along(edge), -Clockwise(edge), Clockwise(edge), 2600);
        }
    }

    public void Hide()
    {
        if (!_on) return;
        _on = false;
        foreach (var (_, window) in _strips)
            Motion.To((UIElement)window.Content, UIElement.OpacityProperty, 0, 300, done: () => { if (!_on) window.Hide(); });
    }

    /// <summary>Where a strip goes, in real pixels. The top and bottom ones include the corners.</summary>
    internal static Rectangle Place(Edge edge, Rectangle screen)
    {
        var depth = Math.Clamp(Math.Min(screen.Width, screen.Height) / 20, 36, 110);
        return edge switch
        {
            Edge.Top => new Rectangle(screen.X, screen.Y, screen.Width, depth),
            Edge.Bottom => new Rectangle(screen.X, screen.Bottom - depth, screen.Width, depth),
            Edge.Left => new Rectangle(screen.X, screen.Y + depth, depth, screen.Height - 2 * depth),
            _ => new Rectangle(screen.Right - depth, screen.Y + depth, depth, screen.Height - 2 * depth),
        };
    }

    private static Window NewWindow(Edge edge)
    {
        var window = new Window
        {
            Title = "Cloudive glow",
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = System.Windows.Media.Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            Topmost = true,
            ShowInTaskbar = false,
            ShowActivated = false,
            IsHitTestVisible = false,
            Content = NewStrip(edge),
        };
        window.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(window).Handle;
            Win32.SetExStyle(handle, Win32.WS_EX_TRANSPARENT | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE, true);
            Win32.SetWindowDisplayAffinity(handle, Win32.WDA_EXCLUDEFROMCAPTURE);
        };
        return window;
    }

    internal static Grid NewStrip(Edge edge)
    {
        var glow = new Grid { Children = { new Border { Background = Fade(edge) } } };
        if (edge is Edge.Top or Edge.Bottom)
        {
            // The corners also get the light from the side, so the glow turns the corner instead of stopping there.
            foreach (var side in new[] { Edge.Left, Edge.Right })
            {
                var corner = new Border { Background = Fade(side), HorizontalAlignment = side == Edge.Left ? HorizontalAlignment.Left : HorizontalAlignment.Right };
                corner.SetBinding(FrameworkElement.WidthProperty, new System.Windows.Data.Binding(nameof(FrameworkElement.ActualHeight)) { Source = glow });
                glow.Children.Add(corner);
            }
        }
        return new Grid { Children = { glow, new Border { Background = Gust(edge), OpacityMask = Fade(edge) } } };
    }

    internal static Transform GustPlace(Grid strip) => ((Border)strip.Children[1]).Background.RelativeTransform;
    internal static DependencyProperty Along(Edge edge) => edge is Edge.Top or Edge.Bottom ? TranslateTransform.XProperty : TranslateTransform.YProperty;
    private static double Clockwise(Edge edge) => edge is Edge.Top or Edge.Right ? 1 : -1;

    /// <summary>A bright patch with a tail, which waits out of sight before one end of the edge.</summary>
    private static Brush Gust(Edge edge)
    {
        var (start, end) = edge switch
        {
            Edge.Top => (new Point(0, 0), new Point(1, 0)),
            Edge.Bottom => (new Point(1, 0), new Point(0, 0)),
            Edge.Left => (new Point(0, 1), new Point(0, 0)),
            _ => (new Point(0, 0), new Point(0, 1)),
        };
        static GradientStop Stop(byte alpha, double at) => new(Color.FromArgb(alpha, 0xF2, 0xFB, 0xFF), at);
        var shift = new TranslateTransform();
        shift.SetValue(Along(edge), -Clockwise(edge));
        return new LinearGradientBrush([Stop(0, 0), Stop(90, 0.45), Stop(230, 0.72), Stop(0, 0.8)], start, end) { RelativeTransform = shift };
    }

    /// <summary>Brightest at the given edge, fading to nothing.</summary>
    private static Brush Fade(Edge edge)
    {
        var (start, end) = edge switch
        {
            Edge.Top => (new Point(0, 0), new Point(0, 1)),
            Edge.Bottom => (new Point(0, 1), new Point(0, 0)),
            Edge.Left => (new Point(0, 0), new Point(1, 0)),
            _ => (new Point(1, 0), new Point(0, 0)),
        };
        static GradientStop Stop(byte alpha, double at) => new(Color.FromArgb(alpha, 0x38, 0xBD, 0xF8), at);
        var brush = new LinearGradientBrush([Stop(235, 0), Stop(150, 0.07), Stop(84, 0.24), Stop(30, 0.55), Stop(0, 1)], start, end);
        brush.Freeze();
        return brush;
    }
}
