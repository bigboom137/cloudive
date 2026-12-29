namespace Cloudive.UI;

/// <summary>A number that glides to where it should be. With animations turned off, it jumps straight there.</summary>
/// <param name="widget">What it's about. It only moves while that's on the screen.</param>
/// <param name="apply">Uses the number, each time it changes.</param>
internal sealed class Glide(Gtk.Widget widget, double value, Action<double> apply)
{
    public static double Out(double t) => 1 - Math.Pow(1 - t, 3);
    /// <summary>Goes a little too far, and comes back.</summary>
    public static double Settle(double t) => 1 + 2.1 * Math.Pow(t - 1, 3) + 1.1 * Math.Pow(t - 1, 2);

    public static bool Enabled => Gtk.Settings.GetDefault()?.GtkEnableAnimations != false;

    private int _round;

    public double Value { get; private set; } = value;
    public double Goal { get; private set; } = value;

    public void Set(double to)
    {
        _round++;
        Value = Goal = to;
        apply(to);
    }

    public void To(double to, int milliseconds, Func<double, double>? shape = null, Action? done = null)
    {
        if (!Enabled || !widget.GetMapped())
        {
            Set(to);
            done?.Invoke();
            return;
        }
        var mine = ++_round;
        var (from, start) = (Value, 0L);
        Goal = to;
        widget.AddTickCallback((_, clock) =>
        {
            if (mine != _round) return false;
            var now = clock.GetFrameTime();
            if (start == 0) start = now;
            var t = Math.Min(1, (now - start) / 1000.0 / milliseconds);
            Value = from + (to - from) * (shape ?? Out)(t);
            apply(Value);
            if (t < 1) return true;
            done?.Invoke();
            return false;
        });
    }
}
