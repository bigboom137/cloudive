using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;

namespace Cloudive.UI;

/// <summary>All there is to press in Live, apart from the light: a big button to mute the microphone, and one to type instead.</summary>
internal sealed class LiveBar : LinearLayout
{
    private readonly LinearLayout _mute;
    private readonly MicrophoneLight _light;
    private readonly TextView _label;
    private (bool, bool)? _shown;

    public event Action? MuteClicked, KeyboardClicked;

    public LiveBar(Context context) : base(context)
    {
        Orientation = Orientation.Horizontal;
        SetGravity(GravityFlags.CenterVertical);
        _mute = new LinearLayout(context) { Orientation = Orientation.Horizontal, Clickable = true, Focusable = true };
        _mute.SetGravity(GravityFlags.Center);
        _mute.AddView(_light = new MicrophoneLight(context), new LayoutParams(context.Dp(46), context.Dp(46)) { RightMargin = context.Dp(6) });
        _mute.AddView(_label = context.Words("", 17, bold: true));
        _mute.Click += (_, _) => { this.Buzz(FeedbackConstants.ContextClick); MuteClicked?.Invoke(); };
        _mute.Yields(0.96f);
        AddView(_mute, new LayoutParams(0, context.Dp(60), 1) { RightMargin = context.Dp(10) });
        var keyboard = context.Round(Resource.Drawable.ic_keyboard, "Type instead", () => KeyboardClicked?.Invoke());
        keyboard.Background = context.Pressable(context.Rounded(Resource.Color.haze, 30), 30);
        keyboard.SetPadding(context.Dp(17), context.Dp(17), context.Dp(17), context.Dp(17));
        AddView(keyboard, new LayoutParams(context.Dp(60), context.Dp(60)));
        Show(on: false, muted: false);
    }

    /// <param name="on">Whether it can hear anything now, which is shown in red.</param>
    /// <param name="muted">Whether the person muted it, rather than Cloudive turning it off for as long as it talks.</param>
    public void Show(bool on, bool muted)
    {
        if (_shown == (on, muted)) return;
        _shown = (on, muted);
        _light.SetOn(on);
        if (!on) SetLevel(0);
        var coral = Context!.Paint(Resource.Color.coral);
        var back = new GradientDrawable();
        back.SetCornerRadius(Context!.Dp(30));
        back.SetColor(on ? Color.Argb(34, coral.R, coral.G, coral.B) : Context!.Paint(muted ? Resource.Color.sky : Resource.Color.haze));
        if (on) back.SetStroke(Context!.Dp(1.5), coral);
        _mute.Background = Context!.Pressable(back, 30);
        _label.Text = muted ? "Unmute" : "Mute";
        _label.SetTextColor(Context!.Paint(muted ? Resource.Color.on_sky : Resource.Color.text));
        _mute.ContentDescription = muted ? "Unmute the microphone" : "Mute the microphone";
    }

    public void SetLevel(double level) => _light.SetLevel(level);
}
