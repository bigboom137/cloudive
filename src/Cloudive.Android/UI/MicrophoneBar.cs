using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Views;
using Android.Widget;

namespace Cloudive.UI;

/// <summary>Says plainly whether the microphone is on, with a button to mute it.</summary>
internal sealed class MicrophoneBar : LinearLayout
{
    private readonly MicrophoneLight _light;
    private readonly TextView _title, _note;
    private readonly Button _mute;
    private (bool, bool)? _shown;

    public event Action? MuteClicked;

    public MicrophoneBar(Context context) : base(context)
    {
        Orientation = Orientation.Horizontal;
        SetGravity(GravityFlags.CenterVertical);
        SetPadding(context.Dp(8), context.Dp(8), context.Dp(10), context.Dp(8));
        AddView(_light = new MicrophoneLight(context), new LayoutParams(context.Dp(44), context.Dp(44)) { RightMargin = context.Dp(8) });
        var words = new LinearLayout(context) { Orientation = Orientation.Vertical };
        words.AddView(_title = context.Words("", 15, bold: true));
        words.AddView(_note = context.Words("", 13, Resource.Color.text_quiet));
        AddView(words, new LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { RightMargin = context.Dp(8) });
        _mute = context.Push("Mute", () => { this.Buzz(FeedbackConstants.ContextClick); MuteClicked?.Invoke(); });
        AddView(_mute, new LayoutParams(ViewGroup.LayoutParams.WrapContent, context.Dp(44)));
    }

    /// <param name="on">Whether it can hear anything now.</param>
    /// <param name="muted">Whether the person muted it, rather than Cloudive turning it off for as long as it talks.</param>
    public void Show(bool on, bool muted, string title, string note)
    {
        (_title.Text, _note.Text) = (title, note);
        _note.Show(note.Length > 0);
        if (_shown == (on, muted)) return;
        _shown = (on, muted);
        _light.SetOn(on);
        var back = new GradientDrawable();
        back.SetCornerRadius(Context!.Corner(26));
        var coral = Context!.Paint(Resource.Color.coral);
        back.SetColor(on ? Color.Argb(34, coral.R, coral.G, coral.B) : Context!.Paint(Resource.Color.haze));
        back.SetStroke(Context!.Dp(1.5), on ? coral : Context!.Paint(Resource.Color.line));
        Background = back;
        _mute.Text = muted ? "Unmute" : "Mute";
        _mute.ContentDescription = muted ? "Unmute the microphone" : "Mute the microphone";
        _mute.SetTextColor(Context!.Paint(muted ? Resource.Color.on_sky : Resource.Color.text));
        _mute.Background = Context!.Pressable(Context!.Rounded(muted ? Resource.Color.sky : Resource.Color.surface, 26), 26);
    }

    public void SetLevel(double level) => _light.SetLevel(level);
}

/// <summary>A microphone in a red disc, with a ring that moves with the voice. When it's off it's crossed out: in gray, or in blue if it's waiting to be turned on again.</summary>
internal sealed class MicrophoneLight : View
{
    private readonly Paint _paint = new(PaintFlags.AntiAlias);
    private readonly Drawable _onPicture, _offPicture;
    private bool _on, _waits;
    private float _level, _wanted;
    private long _last;

    public MicrophoneLight(Context context) : base(context)
    {
        _onPicture = context.GetDrawable(Resource.Drawable.ic_mic)!.Mutate();
        _onPicture.SetTint(context.Paint(Resource.Color.on_sky));
        _offPicture = context.GetDrawable(Resource.Drawable.ic_mic_off)!.Mutate();
        _offPicture.SetTint(context.Paint(Resource.Color.text_quiet));
    }

    /// <param name="waits">If it's off, whether that's until the person taps it.</param>
    public void SetOn(bool on, bool waits = false)
    {
        if ((_on, _waits) == (on, waits)) return;
        (_on, _waits) = (on, waits);
        _offPicture.SetTint(Context!.Paint(waits ? Resource.Color.on_sky : Resource.Color.text_quiet));
        Invalidate();
    }

    public void SetLevel(double level) => _wanted = (float)level;

    protected override void OnDraw(Canvas canvas)
    {
        var now = SystemClock.UptimeMillis();
        _level = Motion.Mix(_level, _wanted, 1 - MathF.Exp(-Math.Min(50, now - _last) / 1000f * 14));
        _last = now;
        float x = Width / 2f, y = Height / 2f, disc = Width * 0.34f;
        _paint.Color = Context!.Paint(_on ? Resource.Color.coral : _waits ? Resource.Color.sky : Resource.Color.line);
        if (_on)
        {
            // It also breathes when nobody is talking, so that it's noticed.
            var breath = Motion.On ? 0.5f + 0.5f * MathF.Sin(now % 100_000 / 1000f * 3.2f) : 0.5f;
            _paint.Alpha = 80;
            canvas.DrawCircle(x, y, disc + Width * 0.16f * Math.Min(1, 0.45f * breath + _level), _paint);
            _paint.Alpha = 255;
        }
        canvas.DrawCircle(x, y, disc, _paint);
        var picture = _on ? _onPicture : _offPicture;
        var half = (int)(disc * 0.68f);
        picture.SetBounds((int)x - half, (int)y - half, (int)x + half, (int)y + half);
        picture.Draw(canvas);
        if (_on) this.Again();
    }
}
