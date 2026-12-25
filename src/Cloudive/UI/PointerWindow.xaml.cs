using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Cloudive.Native;

namespace Cloudive.UI;

/// <summary>A ring drawn over the screen: a brief flash where the agent clicks, or a lasting highlight with a label.</summary>
public partial class PointerWindow : Window
{
    private readonly DispatcherTimer _hide;
    private bool _pinned;

    public PointerWindow()
    {
        InitializeComponent();
        _hide = new DispatcherTimer(TimeSpan.FromMilliseconds(650), DispatcherPriority.Normal, (_, _) => Clear(), Dispatcher);
        _hide.Stop();
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            Win32.SetExStyle(handle, Win32.WS_EX_TRANSPARENT | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE, true);
            Win32.SetWindowDisplayAffinity(handle, Win32.WDA_EXCLUDEFROMCAPTURE);
        };
    }

    public void Flash(Px at)
    {
        if (_pinned) return;
        MoveTo(at, "");
        _hide.Stop();
        _hide.Start();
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
        Hide();
    }

    /// <summary>How far to move a label from the middle of the ring, so that all of it can be read next to the side of the screen.</summary>
    internal static double Shift(double wide, double toLeft, double toRight)
    {
        const double Gap = 6;
        var half = wide / 2 + Gap;
        return toLeft < half ? half - toLeft : toRight < half ? toRight - half : 0;
    }

    private void MoveTo(Px at, string label)
    {
        LabelText.Text = label;
        LabelBox.Visibility = label.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Show();

        var handle = new WindowInteropHelper(this).Handle;
        // Move onto the target's monitor first, because the size in real pixels depends on its scaling.
        Win32.SetWindowPos(handle, -1, at.X, at.Y, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
        var dpi = VisualTreeHelper.GetDpi(this);
        int width = (int)(Width * dpi.DpiScaleX), height = (int)(Height * dpi.DpiScaleY);

        // Put the label above the ring when there's no room below it.
        var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(at.X, at.Y)).Bounds;
        LabelBox.VerticalAlignment = at.Y + height / 2 > screen.Bottom ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        LabelBox.Measure(new Size(Width, Height));
        LabelShift.X = Shift(LabelBox.DesiredSize.Width, (at.X - screen.Left) / dpi.DpiScaleX, (screen.Right - at.X) / dpi.DpiScaleX);
        Win32.SetWindowPos(handle, -1, at.X - width / 2, at.Y - height / 2, width, height, Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);

        DoubleAnimation? pulse = null;
        if (SystemParameters.ClientAreaAnimation)
        {
            pulse = new DoubleAnimation(1.35, 0.9, TimeSpan.FromMilliseconds(label.Length > 0 ? 750 : 300)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            if (label.Length > 0) (pulse.AutoReverse, pulse.RepeatBehavior) = (true, RepeatBehavior.Forever);
        }
        RingScale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        RingScale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
    }
}
