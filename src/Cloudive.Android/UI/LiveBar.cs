using Android.Content;
using Android.Views;
using Android.Widget;

namespace Cloudive.UI;

/// <summary>All there is to press in Live, apart from the light: a round button to mute the microphone, one to type instead, and one for whether it asks first. While Cloudive is busy, it says so between them.</summary>
internal sealed class LiveBar : LinearLayout
{
    private readonly MicrophoneLight _mute;
    private readonly Glimmer _doing;

    private readonly ImageButton _shield;

    public event Action? MuteClicked, KeyboardClicked, ShieldClicked;

    /// <param name="shield">Whether there's the button for unrestricted mode, which there isn't on the lock screen.</param>
    public LiveBar(Context context, bool shield = false) : base(context)
    {
        Orientation = Orientation.Horizontal;
        SetGravity(GravityFlags.Center);
        _mute = new MicrophoneLight(context) { Clickable = true, Focusable = true };
        _mute.Click += (_, _) => { this.Buzz(FeedbackConstants.ContextClick); MuteClicked?.Invoke(); };
        _mute.Yields(0.88f);
        AddView(_mute, new LayoutParams(context.Dp(54), context.Dp(54)));
        AddView(_doing = new Glimmer(context) { Visibility = ViewStates.Gone }, new LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { LeftMargin = context.Dp(6), RightMargin = context.Dp(6) });
        _shield = context.Round(Resource.Drawable.ic_shield, "", () => ShieldClicked?.Invoke());
        _shield.SetPadding(context.Dp(16), context.Dp(16), context.Dp(16), context.Dp(16));
        AddView(_shield, new LayoutParams(context.Dp(54), context.Dp(54)));
        _shield.Show(shield);
        SetUnrestricted(false);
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

    public void SetUnrestricted(bool on) => _shield.Guards(!on, Resource.Color.haze, inset: 8);

    /// <param name="what">What Cloudive is doing, or null while it's the person's turn or it's talking.</param>
    public void SetDoing(string? what)
    {
        if (what is null)
        {
            _doing.Show(false);
            return;
        }
        what = char.IsLetterOrDigit(what.LastOrDefault()) ? what + "…" : what;
        if (_doing.Text != what) _doing.Text = what;
        if (_doing.Visibility == ViewStates.Visible) return;
        _doing.Show(true);
        _doing.Arrive(from: 0);
    }

    public void SetLevel(double level) => _mute.SetLevel(level);
}
