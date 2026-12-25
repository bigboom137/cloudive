using Android.Animation;
using Android.Views;

namespace Cloudive.UI;

/// <summary>What a spring can move.</summary>
internal enum Moves { X, Y, Scale, Alpha }

/// <summary>How things move: on springs, which can be caught halfway and sent elsewhere without a jolt.</summary>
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
    public static void Arrive(this View view, long after = 0, double from = 18)
    {
        view.Animate()!.Cancel();
        view.Put(Moves.Alpha, 0);
        view.Put(Moves.Y, view.Context!.Dp(from));
        view.Put(Moves.Scale, 0.97f);
        view.Go(Moves.Alpha, 1, 170, 1, after);
        view.Go(Moves.Y, 0, 260, 0.82f, after);
        view.Go(Moves.Scale, 1, 260, 0.82f, after);
    }

    /// <summary>Gives a little under a finger, and springs back.</summary>
    public static T Yields<T>(this T view, float to = 0.94f) where T : View
    {
        view.Touch += (_, e) =>
        {
            e.Handled = false;
            if (e.Event?.ActionMasked == MotionEventActions.Down) view.Go(Moves.Scale, to, 900, 0.9f);
            else if (e.Event?.ActionMasked is MotionEventActions.Up or MotionEventActions.Cancel) view.Go(Moves.Scale, 1, 420, 0.5f);
        };
        return view;
    }

    /// <summary>A small vibration, unless the person has turned those off.</summary>
    public static void Buzz(this View view, FeedbackConstants kind)
    {
        if (PhoneSettings.Current.Vibrates) view.PerformHapticFeedback(kind);
    }

    /// <summary>Draws a view again before long: for motion that never ends, where every frame the screen can show would waste the battery.</summary>
    public static void Again(this View view, int framesPerSecond = 30) => view.PostInvalidateDelayed(1000 / framesPerSecond);

    public static float Mix(float from, float to, float share) => from + (to - from) * share;

    // ----- springs

    private static readonly List<Running> Springs = [];
    private static readonly Ticker Clock = new();

    private sealed class Running(View view, Moves moves)
    {
        public View View => view;
        public Moves Moves => moves;
        public float To, Speed, Stiffness, Damping;
        public long Starts;
        public Action? Done;
    }

    private static float Get(View view, Moves moves) => moves switch { Moves.X => view.TranslationX, Moves.Y => view.TranslationY, Moves.Scale => view.ScaleX, _ => view.Alpha };

    private static void Set(View view, Moves moves, float value)
    {
        switch (moves)
        {
            case Moves.X: view.TranslationX = value; break;
            case Moves.Y: view.TranslationY = value; break;
            case Moves.Scale: (view.ScaleX, view.ScaleY) = (value, value); break;
            default: view.Alpha = Math.Clamp(value, 0, 1); break;
        }
    }

    /// <summary>Puts it somewhere at once.</summary>
    public static void Put(this View view, Moves moves, float value)
    {
        Springs.RemoveAll(s => s.View == view && s.Moves == moves);
        Set(view, moves, value);
    }

    /// <summary>Stops whatever is moving it, where it is.</summary>
    public static void Halt(this View view) => Springs.RemoveAll(s => s.View == view);

    /// <summary>Sends it somewhere on a spring. If it's already on its way, it keeps its speed.</summary>
    /// <param name="damping">1 comes to rest without going past, and less than that bounces.</param>
    /// <param name="speed">How fast a finger was moving it, per second.</param>
    /// <param name="done">Called when it's there, but not if it's sent elsewhere first.</param>
    public static void Go(this View view, Moves moves, float to, float stiffness = 380, float damping = 0.8f, long after = 0, float? speed = null, Action? done = null)
    {
        var spring = Springs.FirstOrDefault(s => s.View == view && s.Moves == moves);
        if (!On)
        {
            if (spring is not null) Springs.Remove(spring);
            Set(view, moves, to);
            done?.Invoke();
            return;
        }
        if (spring is null) Springs.Add(spring = new Running(view, moves));
        (spring.To, spring.Stiffness, spring.Damping, spring.Done) = (to, stiffness, damping, done);
        spring.Speed = speed ?? spring.Speed;
        spring.Starts = Android.OS.SystemClock.UptimeMillis() + after;
        Clock.Wake();
    }

    private sealed class Ticker : Java.Lang.Object, Choreographer.IFrameCallback
    {
        private bool _awake;
        private long _last;

        public void Wake()
        {
            if (_awake) return;
            (_awake, _last) = (true, 0);
            Choreographer.Instance!.PostFrameCallback(this);
        }

        public void DoFrame(long frameTimeNanos)
        {
            // After a hiccup it carries on from where it was, rather than leaping ahead.
            var passed = _last == 0 ? 1 / 120f : Math.Clamp((frameTimeNanos - _last) / 1e9f, 0, 1 / 24f);
            _last = frameTimeNanos;
            var now = Android.OS.SystemClock.UptimeMillis();
            List<Action>? done = null;
            foreach (var spring in Springs.ToArray())
            {
                if (now < spring.Starts) continue;
                var at = Get(spring.View, spring.Moves);
                const int Steps = 4;
                for (var i = 0; i < Steps; i++)
                {
                    spring.Speed += (spring.Stiffness * (spring.To - at) - 2 * spring.Damping * MathF.Sqrt(spring.Stiffness) * spring.Speed) * passed / Steps;
                    at += spring.Speed * passed / Steps;
                }
                var fine = spring.Moves is Moves.X or Moves.Y ? 0.4f : 0.002f;
                // What fades is there as soon as it can't get any clearer.
                var there = Math.Abs(spring.To - at) < fine && Math.Abs(spring.Speed) < fine * 25 || spring.Moves == Moves.Alpha && (spring.To >= 1 && at >= 1 || spring.To <= 0 && at <= 0);
                Set(spring.View, spring.Moves, there ? spring.To : at);
                if (!there) continue;
                Springs.Remove(spring);
                if (spring.Done is { } then) (done ??= []).Add(then);
            }
            _awake = Springs.Count > 0;
            if (_awake) Choreographer.Instance!.PostFrameCallback(this);
            foreach (var then in done ?? []) then();
        }
    }
}
