using System.Windows;
using System.Windows.Media.Animation;

namespace Cloudive.UI;

/// <summary>Small animation helpers. With animations turned off in Windows, everything jumps straight to its end state.</summary>
internal static class Motion
{
    public static readonly IEasingFunction Out = new CubicEase { EasingMode = EasingMode.EaseOut };
    public static readonly IEasingFunction In = new CubicEase { EasingMode = EasingMode.EaseIn };
    public static readonly IEasingFunction Settle = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 };

    private static bool? _enabled;
    public static bool Enabled
    {
        get => _enabled ?? SystemParameters.ClientAreaAnimation;
        set => _enabled = value;
    }

    public static void To(IAnimatable target, DependencyProperty property, double value, int milliseconds, IEasingFunction? easing = null, Action? done = null)
    {
        if (!Enabled)
        {
            Set(target, property, value);
            done?.Invoke();
            return;
        }
        var animation = new DoubleAnimation(value, TimeSpan.FromMilliseconds(milliseconds)) { EasingFunction = easing ?? Out };
        if (done is not null) animation.Completed += (_, _) => done();
        target.BeginAnimation(property, animation);
    }

    /// <summary>Drifts back and forth until something else animates or sets the property.</summary>
    public static void Loop(IAnimatable target, DependencyProperty property, double from, double to, int milliseconds)
    {
        if (!Enabled)
        {
            Set(target, property, from);
            return;
        }
        var animation = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(milliseconds))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        // Slow movement looks the same at half the frame rate, and this can run for minutes.
        Timeline.SetDesiredFrameRate(animation, 30);
        target.BeginAnimation(property, animation);
    }

    public static void Set(IAnimatable target, DependencyProperty property, double value)
    {
        target.BeginAnimation(property, null);
        ((DependencyObject)target).SetValue(property, value);
    }
}
