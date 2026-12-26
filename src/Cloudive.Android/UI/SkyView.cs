using Android.Animation;
using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Widget;
using Cloudive.Native;

namespace Cloudive.UI;

/// <summary>
/// What lies over the whole screen without ever being touchable: the glow while the agent has control, a mark where it
/// touches or points, and the captions.
/// </summary>
internal sealed class SkyView : FrameLayout
{
    private readonly Glow _glow;
    private readonly Spot _spot;
    private readonly TextView _caption, _label;
    private readonly Handler _clock = new(Looper.MainLooper!), _breath = new(Looper.MainLooper!), _rest = new(Looper.MainLooper!);
    private ValueAnimator? _reading;
    private bool _glowing, _hushed;

    public SkyView(Context context) : base(context)
    {
        var fill = new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent);
        AddView(_glow = new Glow(context) { Alpha = 0 }, fill);
        AddView(_spot = new Spot(context) { Visibility = ViewStates.Gone }, new LayoutParams(context.Dp(120), context.Dp(120)));

        _label = context.Words("", 15, bold: true);
        _label.Background = context.Rounded(Resource.Color.surface, 14, Resource.Color.sky_bright, 1.5);
        _label.SetPadding(context.Dp(12), context.Dp(7), context.Dp(12), context.Dp(7));
        _label.SetMaxWidth(context.Dp(260));
        _label.Visibility = ViewStates.Gone;
        AddView(_label, new LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent));

        _caption = context.Words("", context.Reads(17));
        _caption.SetTextColor(Color.White);
        _caption.Gravity = GravityFlags.CenterHorizontal;
        var back = new Android.Graphics.Drawables.GradientDrawable();
        back.SetColor(Color.Argb(232, 12, 27, 44));
        back.SetCornerRadius(context.Corner(28));
        back.SetStroke(context.Dp(1), Color.Argb(48, 160, 215, 250));
        _caption.Background = back;
        _caption.SetPadding(context.Dp(20), context.Dp(13), context.Dp(20), context.Dp(14));
        _caption.SetMaxLines(9);
        _caption.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        _caption.Alpha = 0;
        _caption.Visibility = ViewStates.Gone;
        // Read out by screen readers, since it's gone again soon.
        _caption.AccessibilityLiveRegion = AccessibilityLiveRegion.Polite;
        AddView(_caption, new LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom | GravityFlags.CenterHorizontal)
        {
            LeftMargin = context.Dp(20), RightMargin = context.Dp(20), BottomMargin = context.Dp(84),
        });
        Visibility = ViewStates.Invisible;
    }

    /// <summary>Whether a caption is still there to be read.</summary>
    public bool Talking => _caption.Visibility == ViewStates.Visible;

    /// <summary>Shows the layer for as long as there's anything on it. An empty one would still cost the phone something, all day long.</summary>
    private void Wake()
    {
        Visibility = ViewStates.Visible;
        _rest.RemoveCallbacksAndMessages(null);
        _rest.PostDelayed(() =>
        {
            if (_glowing || _glow.Alpha > 0 || new View[] { _spot, _label, _caption }.Any(v => v.Visibility == ViewStates.Visible)) Wake();
            else Visibility = ViewStates.Invisible;
        }, 1000);
    }

    protected override void OnDetachedFromWindow()
    {
        foreach (var handler in new[] { _clock, _breath, _rest }) handler.RemoveCallbacksAndMessages(null);
        base.OnDetachedFromWindow();
    }

    /// <param name="on">Whether the agent has the screen.</param>
    public void SetGlow(bool on)
    {
        if (_glowing == on) return;
        _glowing = on;
        _breath.RemoveCallbacksAndMessages(null);
        _glow.Animate()!.Cancel();
        if (!on)
        {
            _glow.Animate()!.Alpha(0)!.ScaleX(1.03f)!.ScaleY(1.02f)!.SetDuration(420)!.Start();
            return;
        }
        Wake();
        // It closes in from just outside the screen, and then breathes.
        (_glow.ScaleX, _glow.ScaleY) = (1.08f, 1.05f);
        _glow.Animate()!.Alpha(1)!.ScaleX(1)!.ScaleY(1)!.SetDuration(620)!.SetInterpolator(Motion.Settle)!.WithEndAction(new Java.Lang.Runnable(() =>
        {
            if (_glowing && Motion.On) Breathe(SystemClock.UptimeMillis());
        }))!.Start();
    }

    /// <summary>So slow that a few steps a second look smooth. As an animation it would redraw the whole screen for every frame.</summary>
    private void Breathe(long from)
    {
        var way = (SystemClock.UptimeMillis() - from) / 4200.0;
        _glow.Alpha = (float)(0.71 + 0.29 * Math.Cos(way * 2 * Math.PI));
        _breath.PostDelayed(() => Breathe(from), 60);
    }

    // ----- captions

    /// <summary>Takes away whatever there is to read, and keeps it away.</summary>
    public void Hush(bool on)
    {
        _hushed = on;
        if (!on) return;
        _clock.RemoveCallbacksAndMessages(null);
        _reading?.Cancel();
        _caption.Animate()!.Cancel();
        _caption.Alpha = 0;
        _caption.Visibility = ViewStates.Gone;
        _label.Show(false);
    }

    private void Caption(string text, int color, long stays, bool written)
    {
        if (_hushed) return;
        Wake();
        _clock.RemoveCallbacksAndMessages(null);
        _reading?.Cancel();
        _caption.SetTextColor(new Color(color));
        _caption.AccessibilityLiveRegion = AccessibilityLiveRegion.Polite;
        _caption.Text = text;
        if (_caption.Visibility != ViewStates.Visible || _caption.Alpha < 0.2f)
        {
            _caption.Visibility = ViewStates.Visible;
            (_caption.TranslationY, _caption.ScaleX, _caption.ScaleY) = (Context!.Dp(26), 0.94f, 0.94f);
        }
        _caption.Animate()!.Cancel();
        _caption.Animate()!.Alpha(1)!.TranslationY(0)!.ScaleX(1)!.ScaleY(1)!.SetDuration(Motion.In)!.SetInterpolator(Motion.Settle)!.WithEndAction(null)!.Start();
        if (written && Motion.On) WriteOut(text);
        if (stays > 0) _clock.PostDelayed(ClearCaption, stays);
    }

    /// <summary>Lets the words appear one after another, in the places they'll have when all of them are there.</summary>
    private void WriteOut(string text)
    {
        var words = new Android.Text.SpannableString(text);
        var unseen = new Android.Text.Style.ForegroundColorSpan(Color.Transparent);
        void Seen(int count)
        {
            // Up to the end of the word it's in.
            while (count < text.Length && text[count] != ' ') count++;
            words.RemoveSpan(unseen);
            if (count < text.Length) words.SetSpan(unseen, count, text.Length, Android.Text.SpanTypes.ExclusiveExclusive);
            _caption.SetText(words, TextView.BufferType.Spannable);
        }
        // It's been read out by now, and shouldn't be again for each word.
        _caption.AccessibilityLiveRegion = AccessibilityLiveRegion.None;
        Seen(0);
        _reading = Motion.Run(Math.Clamp(text.Length * 11, 200, 1500), Motion.Settle, share => Seen((int)(share * text.Length)));
    }

    /// <summary>Long enough to read at an easy pace.</summary>
    public static long ReadingTime(string text) => Math.Clamp(1800 + text.Length * 65, 3000, 14000);

    /// <summary>How long what the person was heard saying stays there if nothing more comes, in milliseconds.</summary>
    public const int HeardTime = 6000;

    public void Say(string text) => Caption(text, Color.White, ReadingTime(text), written: true);
    public void Warn(string text) => Caption(text, Color.Argb(255, 255, 190, 170), ReadingTime(text) + 2500, written: false);
    /// <summary>What the person is heard saying.</summary>
    public void Echo(string text, bool finished) => Caption(text, Color.Argb(255, 160, 215, 250), finished ? 2200 : HeardTime, written: false);

    public void ClearCaption()
    {
        _clock.RemoveCallbacksAndMessages(null);
        _caption.Animate()!.Cancel();
        _caption.Animate()!.Alpha(0)!.TranslationY(Context!.Dp(12))!.SetDuration(Motion.Out)!.SetInterpolator(Motion.Leave)!.WithEndAction(new Java.Lang.Runnable(() => { if (_caption.Alpha == 0) _caption.Visibility = ViewStates.Gone; }))!.Start();
    }

    // ----- marks

    /// <summary>Marks where the agent touches, for a moment.</summary>
    public void Flash(Px at)
    {
        Place(at);
        _label.Show(false);
        _spot.Ripple();
    }

    /// <summary>Marks a place until <see cref="ClearMark"/>, with a few words about it.</summary>
    public void Pin(Px at, string label)
    {
        Place(at);
        _spot.Beckon();
        _label.Text = label;
        _label.Show(label.Length > 0 && !_hushed);
        _label.Measure(MeasureSpec.MakeMeasureSpec(Context!.Dp(260), MeasureSpecMode.AtMost), MeasureSpec.MakeMeasureSpec(0, MeasureSpecMode.Unspecified));
        var margin = Context!.Dp(10);
        var beyond = Context!.Dp(46);
        _label.TranslationX = Math.Clamp(at.X - _label.MeasuredWidth / 2, margin, Math.Max(margin, Width - _label.MeasuredWidth - margin));
        // Under it, unless there's no space left there.
        _label.TranslationY = at.Y + beyond + _label.MeasuredHeight + margin < Height ? at.Y + beyond : at.Y - beyond - _label.MeasuredHeight;
        _label.Animate()!.Cancel();
        (_label.Alpha, _label.ScaleX, _label.ScaleY) = (0, 0.7f, 0.7f);
        _label.Animate()!.Alpha(1)!.ScaleX(1)!.ScaleY(1)!.SetStartDelay(140)!.SetDuration(Motion.In)!.SetInterpolator(Motion.Spring)!.Start();
    }

    public void ClearMark()
    {
        _label.Show(false);
        _spot.Show(false);
    }

    private void Place(Px at)
    {
        Wake();
        _spot.TranslationX = at.X - Context!.Dp(60);
        _spot.TranslationY = at.Y - Context!.Dp(60);
        _spot.Show(true);
    }

    /// <summary>A drop falling on water: a dot that sinks in, and rings that spread from it.</summary>
    private sealed class Spot(Context context) : View(context)
    {
        private const long Time = 720, Turn = 1700;
        private readonly Paint _paint = new(PaintFlags.AntiAlias);
        private readonly Color _sky = context.Dye(new Color(0x0A, 0x90, 0xE2));
        private long _from;
        private bool _stays;

        public void Ripple() => Begin(stays: false);
        /// <summary>Goes on until it's hidden.</summary>
        public void Beckon() => Begin(stays: true);

        private void Begin(bool stays)
        {
            (_from, _stays) = (SystemClock.UptimeMillis(), stays);
            Invalidate();
        }

        private void Ring(Canvas canvas, float share, float from, float to)
        {
            if (share is <= 0 or >= 1) return;
            var spread = 1 - MathF.Pow(1 - share, 2.6f);
            var radius = Context!.Dp(1) * Motion.Mix(from, to, spread);
            _paint.SetStyle(Paint.Style.Stroke);
            _paint.StrokeWidth = Context!.Dp(1) * Motion.Mix(6.5f, 2.5f, spread);
            // Light around the blue, so that it can be seen on anything.
            _paint.Color = Color.Argb((int)(130 * (1 - share)), 255, 255, 255);
            canvas.DrawCircle(Width / 2f, Height / 2f, radius, _paint);
            _paint.StrokeWidth *= 0.6f;
            _paint.Color = _sky;
            _paint.Alpha = (int)(255 * (1 - share));
            canvas.DrawCircle(Width / 2f, Height / 2f, radius, _paint);
        }

        protected override void OnDraw(Canvas canvas)
        {
            var passed = SystemClock.UptimeMillis() - _from;
            float middle = Width / 2f, unit = Context!.Dp(1);
            if (!_stays && passed > Time)
            {
                Visibility = ViewStates.Gone;
                return;
            }
            if (_stays)
            {
                Ring(canvas, passed % Turn / (float)Turn, 15, 54);
                Ring(canvas, (passed + Turn / 2) % Turn / (float)Turn, 15, 54);
            }
            else
            {
                Ring(canvas, passed / (float)Time, 10, 46);
                Ring(canvas, (passed - 130) / (float)(Time - 130), 6, 30);
            }
            var pop = Motion.On ? Motion.Spring.GetInterpolation(Math.Min(1, passed / 380f)) : 1;
            var there = _stays ? 1 : Math.Clamp(1 - (passed - 180) / 380f, 0, 1);
            _paint.SetStyle(Paint.Style.Fill);
            _paint.Color = Color.Argb((int)(210 * there), 255, 255, 255);
            canvas.DrawCircle(middle, middle, unit * 15 * pop, _paint);
            _paint.Color = _sky;
            _paint.Alpha = (int)(255 * there);
            canvas.DrawCircle(middle, middle, unit * 11.5f * pop, _paint);
            if (_stays) this.Again();
            else PostInvalidateOnAnimation();
        }
    }

    /// <summary>Brightest at the edges of the screen, fading to nothing, and round where the screen is.</summary>
    private sealed class Glow : View
    {
        private readonly Paint _paint = new(PaintFlags.AntiAlias);

        private readonly Aurora _light;

        public Glow(Context context) : base(context)
        {
            _light = new Aurora(context, Light.Edge);
            _paint.SetStyle(Paint.Style.Stroke);
            // One that doesn't flow is only drawn once.
            if (!Aurora.Flows) SetLayerType(LayerType.Hardware, null);
        }

        private float Corner()
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(31) || RootWindowInsets is not { } insets) return Context!.Dp(18);
            return Math.Max(Context!.Dp(18), insets.GetRoundedCorner(0)?.Radius ?? 0);
        }

        protected override void OnDraw(Canvas canvas)
        {
            if (Aurora.Flows)
            {
                float deep = Context!.Dp(34);
                var light = _light.At(Width, Height, deep, Corner());
                // Only where there's something to see. The middle of the screen would cost as much again many times over.
                var tall = Math.Max(deep, Corner());
                canvas.DrawRect(0, 0, Width, tall, light);
                canvas.DrawRect(0, Height - tall, Width, Height, light);
                canvas.DrawRect(0, tall, deep, Height - tall, light);
                canvas.DrawRect(Width - deep, tall, Width, Height - tall, light);
                if (Motion.On && Alpha > 0) this.Again();
                return;
            }
            const int Rings = 30;
            float depth = Context!.Dp(30), step = depth / Rings, corner = Corner();
            // A little more than the step, or there would be lines between them.
            _paint.StrokeWidth = step * 1.5f;
            for (var i = 0; i < Rings; i++)
            {
                var far = i / (float)Rings;
                var inset = step * (i + 0.5f);
                // From sky blue at the very edge to a paler, greener blue further in.
                _paint.Color = Context!.Dye(new Color((int)Motion.Mix(0x1E, 0x6E, far), (int)Motion.Mix(0x9C, 0xE4, far), (int)Motion.Mix(0xF5, 0xF2, far)));
                _paint.Alpha = (int)(200 * MathF.Pow(1 - far, 2.7f));
                var radius = Math.Max(Context!.Dp(8), corner - inset);
                canvas.DrawRoundRect(inset, inset, Width - inset, Height - inset, radius, radius, _paint);
            }
        }
    }
}
