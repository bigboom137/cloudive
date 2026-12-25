using Android.Content;
using Android.Views;
using Android.Widget;

namespace Cloudive.UI;

/// <summary>All there is to press in Live, apart from the light: one round button to mute the microphone, and one to type instead.</summary>
internal sealed class LiveBar : LinearLayout
{
    private readonly MicrophoneLight _mute;

    public event Action? MuteClicked, KeyboardClicked;

    public LiveBar(Context context) : base(context)
    {
        Orientation = Orientation.Horizontal;
        SetGravity(GravityFlags.Center);
        _mute = new MicrophoneLight(context) { Clickable = true, Focusable = true };
        _mute.Click += (_, _) => { this.Buzz(FeedbackConstants.ContextClick); MuteClicked?.Invoke(); };
        _mute.Yields(0.88f);
        AddView(_mute, new LayoutParams(context.Dp(54), context.Dp(54)));
        var keyboard = context.Round(Resource.Drawable.ic_keyboard, "Type instead", () => KeyboardClicked?.Invoke(), back: Resource.Color.haze);
        // As large as the microphone's disc, with the space around it to press as well.
        keyboard.Background = new Android.Graphics.Drawables.InsetDrawable(keyboard.Background, context.Dp(8));
        keyboard.SetPadding(context.Dp(16), context.Dp(16), context.Dp(16), context.Dp(16));
        keyboard.TooltipText = "Type instead";
        AddView(keyboard, new LayoutParams(context.Dp(54), context.Dp(54)));
        Show(on: false, muted: false);
    }

    /// <param name="on">Whether it can hear anything now, which is shown in red.</param>
    /// <param name="muted">Whether the person muted it, rather than Cloudive turning it off for as long as it talks.</param>
    public void Show(bool on, bool muted)
    {
        _mute.SetOn(on, waits: muted);
        if (!on) SetLevel(0);
        _mute.ContentDescription = muted ? "Unmute the microphone" : "Mute the microphone";
        _mute.TooltipText = muted ? "Unmute" : "Mute";
    }

    public void SetLevel(double level) => _mute.SetLevel(level);
}
