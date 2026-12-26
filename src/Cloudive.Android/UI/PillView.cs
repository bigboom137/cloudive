using Android.Content;
using Android.Text;
using Android.Views;
using Android.Widget;
using Cloudive.Agent;

namespace Cloudive.UI;

/// <summary>A small strip at the top of the screen, only there while something is going on: what it is, and a way to stop it.</summary>
internal sealed class PillView
{
    private readonly Context _context;
    private readonly SkyIcon _icon;
    private readonly TextView _status;
    private readonly Wave _wave;
    private readonly Button _resume;
    private readonly ImageButton _stop, _mute;
    private readonly ImageView _shield;
    private bool _unrestricted;
    private bool? _microphone;

    public Morph View { get; }
    /// <summary>The part that opens the panel when tapped, and moves the pill when dragged.</summary>
    public View Grip { get; }
    public event Action? StopClicked, ResumeClicked, MuteClicked;

    public PillView(Context context)
    {
        _context = context;
        var row = new LinearLayout(context) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        var grip = new LinearLayout(context) { Orientation = Orientation.Horizontal, ContentDescription = "Cloudive. Opens to send it a message." };
        grip.SetGravity(GravityFlags.CenterVertical);
        grip.AddView(_icon = new SkyIcon(context), new LinearLayout.LayoutParams(context.Dp(34), context.Dp(34)) { LeftMargin = context.Dp(9), TopMargin = context.Dp(6), BottomMargin = context.Dp(6) });
        _shield = new ImageView(context) { ContentDescription = "Unrestricted", Visibility = ViewStates.Gone, ImageTintList = Android.Content.Res.ColorStateList.ValueOf(context.Paint(Resource.Color.coral)) };
        _shield.SetImageResource(Resource.Drawable.ic_shield_off);
        grip.AddView(_shield, new LinearLayout.LayoutParams(context.Dp(19), context.Dp(19)) { LeftMargin = context.Dp(7) });
        _status = context.Words("", 15, bold: true);
        _status.SetSingleLine(true);
        // More of it for larger letters, as far as the screen goes.
        _status.SetMaxWidth((int)(context.Dp(190) * Math.Clamp(context.Resources!.Configuration!.FontScale, 1, 1.6f)));
        _status.Ellipsize = TextUtils.TruncateAt.End;
        grip.AddView(_status, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent, 1) { LeftMargin = context.Dp(9), RightMargin = context.Dp(8) });
        grip.AddView(_wave = new Wave(context), new LinearLayout.LayoutParams(context.Dp(27), context.Dp(20)) { RightMargin = context.Dp(4) });
        // When there isn't enough space, it's the words that give way, and never the buttons.
        row.AddView(Grip = grip, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent, 1));
        _resume = context.Push("Carry on", () => ResumeClicked?.Invoke(), primary: true);
        _resume.SetMinHeight(context.Dp(34));
        _resume.SetMinimumHeight(context.Dp(34));
        _resume.SetPadding(context.Dp(15), 0, context.Dp(15), 0);
        row.AddView(_resume, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent));
        _mute = context.Round(Resource.Drawable.ic_mic, "", () => MuteClicked?.Invoke());
        _mute.Show(false);
        row.AddView(_mute, new LinearLayout.LayoutParams(context.Dp(38), context.Dp(38)) { LeftMargin = context.Dp(3), RightMargin = context.Dp(1) });
        _stop = context.Round(Resource.Drawable.ic_stop, "Stop", () => StopClicked?.Invoke(), Resource.Color.coral);
        row.AddView(_stop, new LinearLayout.LayoutParams(context.Dp(40), context.Dp(40)) { LeftMargin = context.Dp(2), RightMargin = context.Dp(4) });
        View = new Morph(context, row, context.Dp(24), fromBottom: false, full: false);
    }

    /// <summary>What's going on, or null for the moment after it's finished.</summary>
    /// <param name="microphone">Whether the microphone is on, or null when it isn't a matter of listening.</param>
    public void Show(AgentPhase? phase, string text, bool? microphone, bool speaking)
    {
        if (_status.Text != text)
        {
            _status.Text = text;
            // Rolls in from below.
            _status.Put(Moves.Alpha, 0);
            _status.Put(Moves.Y, _context.Dp(9));
            _status.Go(Moves.Alpha, 1, 300, 1);
            _status.Go(Moves.Y, 0, 420, 0.7f);
        }
        if (_microphone != microphone)
        {
            // While it's on, that has to be noticed, whatever else is going on.
            var on = microphone == true;
            _mute.SetImageResource(on ? Resource.Drawable.ic_mic : Resource.Drawable.ic_mic_off);
            _mute.ImageTintList = Android.Content.Res.ColorStateList.ValueOf(_context.Paint(on ? Resource.Color.on_sky : Resource.Color.text_quiet));
            _mute.Background = _context.Pressable(_context.Rounded(on ? Resource.Color.coral : Resource.Color.haze, Look.Circle), Look.Circle);
            _mute.ContentDescription = on ? "Microphone on. Mute it" : "Microphone muted. Unmute it";
            _mute.Show(microphone is not null);
        }
        _microphone = microphone;
        // Muted, it leaves its space empty, so that the buttons stay where they are for the next tap.
        _wave.Visibility = microphone switch { true => ViewStates.Visible, false => ViewStates.Invisible, _ => ViewStates.Gone };
        _resume.Show(phase == AgentPhase.TakenOver);
        _stop.Show(phase is not null);
        _stop.SetImageResource(phase == AgentPhase.Idle ? Resource.Drawable.ic_close : Resource.Drawable.ic_stop);
        _stop.ContentDescription = phase == AgentPhase.Idle ? "Stop listening" : "Stop";
        var theirs = phase is AgentPhase.TakenOver or AgentPhase.YourTurn;
        View.SetLight(phase is not null && !theirs);
        View.SetEdge(theirs ? Resource.Color.sun_deep : _unrestricted ? Resource.Color.coral : Resource.Color.sky_bright, 1.5);
        _icon.Show(phase switch
        {
            AgentPhase.Thinking => Weather.Windy,
            AgentPhase.Acting => Weather.Racing,
            AgentPhase.Idle => speaking ? Weather.Windy : Weather.Calm,
            _ => Weather.Sunny,
        });
    }

    /// <summary>Whether it goes ahead without asking first. The next <see cref="Show"/> has all of it.</summary>
    public void SetUnrestricted(bool on)
    {
        _unrestricted = on;
        _shield.Show(on);
    }

    public void SetLevel(double level)
    {
        _wave.SetLevel(level);
        _icon.SetLevel(_microphone == true ? level : 0);
    }
}
