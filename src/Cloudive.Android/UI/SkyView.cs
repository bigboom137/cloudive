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
    private readonly Handler _clock = new(Looper.MainLooper!);
    private ObjectAnimator? _breath;
    private bool _glowing;

    public SkyView(Context context) : base(context)
    {
        var fill = new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent);
        AddView(_glow = new Glow(context) { Alpha = 0 }, fill);
        AddView(_spot = new Spot(context) { Visibility = ViewStates.Gone }, new LayoutParams(context.Dp(84), context.Dp(84)));

        _label = context.Words("", 15, bold: true);
        _label.Background = context.Rounded(Resource.Color.surface, 14, Resource.Color.sky_bright, 1.5);
        _label.SetPadding(context.Dp(12), context.Dp(7), context.Dp(12), context.Dp(7));
        _label.SetMaxWidth(context.Dp(260));
        _label.Visibility = ViewStates.Gone;
        AddView(_label, new LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent));

        _caption = context.Words("", 17);
        _caption.SetTextColor(Color.White);
        _caption.Gravity = GravityFlags.CenterHorizontal;
        var back = new Android.Graphics.Drawables.GradientDrawable();
        back.SetColor(Color.Argb(222, 10, 24, 40));
        back.SetCornerRadius(context.Dp(16));
        _caption.Background = back;
        _caption.SetPadding(context.Dp(16), context.Dp(10), context.Dp(16), context.Dp(11));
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
    }

    public void SetGlow(bool on)
    {
        if (_glowing == on) return;
        _glowing = on;
        _breath?.Cancel();
        if (!on)
        {
            _glow.Animate()!.Alpha(0)!.SetDuration(300)!.Start();
            return;
        }
        _breath = ObjectAnimator.OfFloat(_glow, "alpha", 1, 0.35f)!;
        _breath.SetDuration(1900);
        _breath.RepeatMode = ValueAnimatorRepeatMode.Reverse;
        _breath.RepeatCount = ValueAnimator.Infinite;
        _breath.Start();
    }

    // ----- captions

    private void Caption(string text, int color, long stays)
    {
        _clock.RemoveCallbacksAndMessages(null);
        _caption.Text = text;
        _caption.SetTextColor(new Color(color));
        _caption.Visibility = ViewStates.Visible;
        _caption.Animate()!.Alpha(1)!.SetDuration(160)!.Start();
        if (stays > 0) _clock.PostDelayed(ClearCaption, stays);
    }

    /// <summary>Long enough to read at an easy pace.</summary>
    private static long ReadingTime(string text) => Math.Clamp(1800 + text.Length * 65, 3000, 14000);

    public void Say(string text) => Caption(text, Color.White, ReadingTime(text));
    public void Warn(string text) => Caption(text, Color.Argb(255, 255, 190, 170), ReadingTime(text) + 2500);
    /// <summary>What the person is heard saying.</summary>
    public void Echo(string text, bool finished) => Caption(text, Color.Argb(255, 160, 215, 250), finished ? 2200 : 6000);

    public void ClearCaption()
    {
        _clock.RemoveCallbacksAndMessages(null);
        _caption.Animate()!.Alpha(0)!.SetDuration(200)!.WithEndAction(new Java.Lang.Runnable(() => { if (_caption.Alpha == 0) _caption.Visibility = ViewStates.Gone; }))!.Start();
    }

    // ----- marks

    /// <summary>Marks where the agent touches, for a moment.</summary>
    public void Flash(Px at)
    {
        Place(at);
        _label.Show(false);
        _spot.Animate()!.Cancel();
        (_spot.ScaleX, _spot.ScaleY, _spot.Alpha) = (0.45f, 0.45f, 1);
        _spot.Animate()!.ScaleX(0.9f)!.ScaleY(0.9f)!.Alpha(0)!.SetDuration(520)!.WithEndAction(new Java.Lang.Runnable(() => { if (_spot.Alpha == 0) _spot.Show(false); }))!.Start();
    }

    /// <summary>Marks a place until <see cref="ClearMark"/>, with a few words about it.</summary>
    public void Pin(Px at, string label)
    {
        Place(at);
        _spot.Animate()!.Cancel();
        (_spot.ScaleX, _spot.ScaleY, _spot.Alpha) = (1.4f, 1.4f, 1);
        _spot.Animate()!.ScaleX(1)!.ScaleY(1)!.SetDuration(320)!.Start();
        _label.Text = label;
        _label.Show(label.Length > 0);
        _label.Measure(MeasureSpec.MakeMeasureSpec(Context!.Dp(260), MeasureSpecMode.AtMost), MeasureSpec.MakeMeasureSpec(0, MeasureSpecMode.Unspecified));
        var margin = Context!.Dp(10);
        var beyond = Context!.Dp(46);
        _label.TranslationX = Math.Clamp(at.X - _label.MeasuredWidth / 2, margin, Math.Max(margin, Width - _label.MeasuredWidth - margin));
        // Under it, unless there's no space left there.
        _label.TranslationY = at.Y + beyond + _label.MeasuredHeight + margin < Height ? at.Y + beyond : at.Y - beyond - _label.MeasuredHeight;
    }

    public void ClearMark()
    {
        _label.Show(false);
        _spot.Show(false);
    }

    private void Place(Px at)
    {
        _spot.TranslationX = at.X - Context!.Dp(42);
        _spot.TranslationY = at.Y - Context!.Dp(42);
        _spot.Show(true);
    }

    private sealed class Spot(Context context) : View(context)
    {
        private readonly Paint _paint = new(PaintFlags.AntiAlias);

        protected override void OnDraw(Canvas canvas)
        {
            float middle = Width / 2f, line = Context!.Dp(4);
            _paint.SetStyle(Paint.Style.Fill);
            _paint.Color = Color.Argb(60, 0x38, 0xAE, 0xF2);
            canvas.DrawCircle(middle, middle, middle - line, _paint);
            _paint.SetStyle(Paint.Style.Stroke);
            _paint.StrokeWidth = line * 1.7f;
            _paint.Color = Color.Argb(150, 255, 255, 255);
            canvas.DrawCircle(middle, middle, middle - line, _paint);
            _paint.StrokeWidth = line;
            _paint.Color = Color.Argb(255, 0x0A, 0x90, 0xE2);
            canvas.DrawCircle(middle, middle, middle - line, _paint);
        }
    }

    /// <summary>Brightest at the edges of the screen, fading to nothing. Drawn once; only how see-through it is changes.</summary>
    private sealed class Glow : View
    {
        private readonly Paint _paint = new();

        public Glow(Context context) : base(context) => SetLayerType(LayerType.Hardware, null);

        protected override void OnDraw(Canvas canvas)
        {
            float depth = Context!.Dp(26), w = Width, h = Height;
            int[] colors = [Shade(215), Shade(120), Shade(45), Shade(0)];
            float[] stops = [0, 0.12f, 0.45f, 1];
            void Strip(float x0, float y0, float x1, float y1, float left, float top, float right, float bottom)
            {
                using var fade = new LinearGradient(x0, y0, x1, y1, colors, stops, Shader.TileMode.Clamp!);
                _paint.SetShader(fade);
                canvas.DrawRect(left, top, right, bottom, _paint);
            }
            Strip(0, 0, 0, depth, 0, 0, w, depth);
            Strip(0, h, 0, h - depth, 0, h - depth, w, h);
            Strip(0, 0, depth, 0, 0, 0, depth, h);
            Strip(w, 0, w - depth, 0, w - depth, 0, w, h);
        }

        private static int Shade(int alpha) => Color.Argb(alpha, 0x38, 0xBD, 0xF8);
    }
}
