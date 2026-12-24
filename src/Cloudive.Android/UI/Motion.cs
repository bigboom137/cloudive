using Android.Animation;
using Android.Views;

namespace Cloudive.UI;

/// <summary>How things move: they spring into place, and leave quicker than they came.</summary>
internal static class Motion
{
    public const long In = 460, Out = 190;

    /// <summary>False when the phone is set to remove animations. Then things only change from one state to the next.</summary>
    public static bool On => ValueAnimator.AreAnimatorsEnabled();

    /// <summary>Goes a little past where it's headed, then settles.</summary>
    public static readonly ITimeInterpolator Spring = new Curve(t => 1 - Math.Exp(-7.2 * t) * (Math.Cos(6.4 * t) + 0.55 * Math.Sin(6.4 * t)));
    /// <summary>Quick at first, then slower and slower.</summary>
    public static readonly ITimeInterpolator Settle = new Curve(t => 1 - Math.Pow(1 - t, 3.4));
    public static readonly ITimeInterpolator Leave = new Curve(t => t * t);

    private sealed class Curve(Func<double, double> shape) : Java.Lang.Object, ITimeInterpolator
    {
        public float GetInterpolation(float input) => input >= 1 ? 1 : (float)shape(input);
    }

    /// <summary>Runs from 0 to 1.</summary>
    public static ValueAnimator Run(long time, ITimeInterpolator curve, Action<float> step, Action? done = null)
    {
        var run = ValueAnimator.OfFloat(0, 1)!;
        run.SetDuration(time);
        run.SetInterpolator(curve);
        run.Update += (_, e) => step((float)e.Animation.AnimatedValue!);
        if (done is not null) run.AnimationEnd += (_, _) => done();
        run.Start();
        return run;
    }

    /// <summary>Fades and lifts a view in, such as the parts of a panel one after another.</summary>
    public static void Arrive(this View view, long after = 0, double from = 14)
    {
        view.Animate()!.Cancel();
        (view.Alpha, view.TranslationY) = (0, view.Context!.Dp(from));
        view.Animate()!.Alpha(1)!.TranslationY(0)!.SetStartDelay(after)!.SetDuration(In)!.SetInterpolator(Settle)!.Start();
    }

    /// <summary>Draws a view again before long: for motion that never ends, where every frame the screen can show would waste the battery.</summary>
    public static void Again(this View view, int framesPerSecond = 30) => view.PostInvalidateDelayed(1000 / framesPerSecond);

    public static float Mix(float from, float to, float share) => from + (to - from) * share;
}
