using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using Cloudive.Agent;

namespace Cloudive.UI;

/// <summary>
/// Cloudive's button. Waiting, it's a circle at the side of the screen. It widens to show what the AI is doing, to
/// be typed in, and to ask questions. Where it goes is up to <see cref="Overlay"/>.
/// </summary>
internal sealed class BarView : LinearLayout
{
    private enum CardShows { Nothing, Question, Setup, Answer, Menu }

    public const double Circle = 56;

    private readonly SkyIcon _icon;
    private readonly TextView _status, _cardText;
    private readonly EditText _input;
    private readonly ImageButton _mic, _send, _more, _stop;
    private readonly Button _resume;
    private readonly LinearLayout _card, _cardButtons;
    private readonly ScrollView _cardScroll;
    private readonly GradientDrawable _shape;
    private TaskCompletionSource<bool>? _answer;
    private AgentPhase _phase = AgentPhase.Idle;
    private CardShows _shows;
    private string _statusText = "", _lastAnswer = "", _hint = "";
    private bool _typing, _listening, _speaking, _gettingReady, _showMe;

    public event Action<string>? Submitted;
    public event Action? StopClicked, ResumeClicked, SettingsClicked, NewTaskClicked, HideClicked, Reshaped;
    public event Action<bool>? ShowMeChanged, VoiceChanged, ComposingChanged;

    public BarView(Context context) : base(context)
    {
        Orientation = Orientation.Vertical;
        _shape = context.Rounded(Resource.Color.surface, Circle / 2, Resource.Color.line, 1.5);
        Background = _shape;
        ClipToOutline = true;
        Elevation = context.Dp(6);

        var row = new LinearLayout(context) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        _icon = new SkyIcon(context) { ContentDescription = "Cloudive. Tap to type, hold to talk.", ImportantForAccessibility = ImportantForAccessibility.Yes };
        row.AddView(_icon, new LayoutParams(context.Dp(44), context.Dp(44)) { LeftMargin = context.Dp(6), RightMargin = context.Dp(6), TopMargin = context.Dp(6), BottomMargin = context.Dp(6) });

        _status = context.Words("", 15);
        _status.SetMaxLines(1);
        _status.SetMaxWidth(context.Dp(170));
        _status.Ellipsize = TextUtils.TruncateAt.End;
        row.AddView(_status, new LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { RightMargin = context.Dp(10) });

        _input = new EditText(context) { Hint = "What should I do?", Background = null };
        _input.SetTextSize(Android.Util.ComplexUnitType.Sp, 16);
        _input.SetTextColor(context.Paint(Resource.Color.text));
        _input.SetHintTextColor(context.Paint(Resource.Color.text_quiet));
        _input.SetMaxLines(4);
        _input.InputType = InputTypes.ClassText | InputTypes.TextFlagCapSentences | InputTypes.TextFlagAutoCorrect;
        // Wraps like a message, but the keyboard's action key still sends.
        _input.SetHorizontallyScrolling(false);
        _input.ImeOptions = ImeAction.Send;
        _input.SetPadding(0, context.Dp(8), context.Dp(4), context.Dp(8));
        _input.EditorAction += (_, e) => { e.Handled = true; Submit(); };
        _input.TextChanged += (_, _) => { Reshape(); ReportComposing(); };
        row.AddView(_input, new LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));

        _resume = context.Push("Carry on", () => ResumeClicked?.Invoke(), primary: true);
        row.AddView(_resume, new LayoutParams(ViewGroup.LayoutParams.WrapContent, context.Dp(40)) { RightMargin = context.Dp(6) });
        row.AddView(_mic = context.Round(Resource.Drawable.ic_mic, "Talk instead", () => { SetTyping(false); VoiceChanged?.Invoke(true); }));
        row.AddView(_more = context.Round(Resource.Drawable.ic_more, "More", () => OpenCard(_shows == CardShows.Menu ? CardShows.Nothing : CardShows.Menu)));
        row.AddView(_send = context.Round(Resource.Drawable.ic_send, "Send", Submit, Resource.Color.on_sky, Resource.Color.sky));
        row.AddView(_stop = context.Round(Resource.Drawable.ic_stop, "Stop", () => StopClicked?.Invoke(), Resource.Color.coral));
        ((LayoutParams)_send.LayoutParameters!).RightMargin = context.Dp(7);
        ((LayoutParams)_stop.LayoutParameters!).RightMargin = context.Dp(7);
        AddView(row, new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

        _card = new LinearLayout(context) { Orientation = Orientation.Vertical };
        _card.SetPadding(context.Dp(18), context.Dp(2), context.Dp(18), context.Dp(16));
        _cardText = context.Words("", 16);
        _cardScroll = new CappedScroll(context, 0.4);
        _cardScroll.AddView(_cardText);
        _card.AddView(_cardScroll, context.Wide(bottom: 12));
        _cardButtons = new LinearLayout(context);
        _card.AddView(_cardButtons, context.Wide());
        AddView(_card, context.Wide());
        Reshape();
    }

    /// <summary>The part that moves the bar when dragged, and opens it when tapped.</summary>
    public View Grip => _icon;
    public bool Typing => _typing;
    public bool Busy => _phase != AgentPhase.Idle;
    /// <summary>Whether it needs the full width it may have, rather than just what it needs.</summary>
    public bool Wide => _typing || _shows != CardShows.Nothing;
    public bool HasCard => _shows != CardShows.Nothing;
    public EditText Input => _input;

    public void SetStatus(AgentStatus status)
    {
        (_phase, _statusText) = (status.Phase, status.Text);
        Reshape();
    }

    /// <summary>A few words beside the circle while nothing else is going on.</summary>
    public void SetHint(string hint)
    {
        _hint = hint;
        Reshape();
    }

    public void SetVoice(bool on, bool ready)
    {
        (_listening, _gettingReady) = (on, on && !ready);
        if (!on) (_speaking, _hint) = (false, "");
        if (on) _typing = false;
        Reshape();
        ReportComposing();
    }

    public void SetHearing(bool on)
    {
        if (_speaking == on) return;
        _speaking = on;
        Reshape();
    }

    /// <summary>Thickens the edge with how loud the microphone is, from 0 to 1.</summary>
    public void SetLevel(double level)
    {
        if (_listening) _shape.SetStroke(Context!.Dp(2 + level * 4), Context!.Paint(Resource.Color.sky_bright));
    }

    public void SetTyping(bool on)
    {
        if (_typing == on) return;
        _typing = on;
        if (_shows is CardShows.Answer or CardShows.Menu) _shows = CardShows.Nothing;
        Reshape();
        ReportComposing();
    }

    public void OnGripTapped()
    {
        if (_shows is CardShows.Answer or CardShows.Menu && !_typing) CloseCard();
        else SetTyping(!_typing);
    }

    private void ReportComposing() => ComposingChanged?.Invoke(_typing && _input.Text?.Length > 0);

    private void Submit()
    {
        var text = _input.Text?.Trim() ?? "";
        if (text.Length == 0) return;
        _input.Text = "";
        SetTyping(false);
        Submitted?.Invoke(text);
    }

    private void Reshape()
    {
        var typed = _input.Text?.Trim().Length > 0;
        var words = Busy ? _statusText : _hint;
        _status.Text = words;
        _status.Show(!_typing && (words.Length > 0 || Wide));
        // Beside a card, it takes up the slack, so that the buttons stay at the end.
        var place = (LayoutParams)_status.LayoutParameters!;
        (place.Width, place.Weight) = Wide ? (0, 1) : (ViewGroup.LayoutParams.WrapContent, 0);
        _status.LayoutParameters = place;
        _input.Show(_typing);
        _resume.Show(_phase == AgentPhase.TakenOver);
        _mic.Show(_typing && !typed);
        _more.Show(_typing && !typed);
        // While the agent works, Stop takes Send's place until there's something to send.
        _send.Show(_typing && (typed || !Busy));
        (_send.Enabled, _send.Alpha) = (typed, typed ? 1 : 0.45f);
        _stop.Show(Busy && !(_typing && typed));
        _card.Show(HasCard);

        var needsPerson = _phase is AgentPhase.TakenOver or AgentPhase.Confirming or AgentPhase.YourTurn;
        _shape.SetStroke(Context!.Dp(needsPerson || _listening || Busy ? 2 : 1.5), Context!.Paint(needsPerson ? Resource.Color.sun_deep : _listening || Busy || _typing ? Resource.Color.sky_bright : Resource.Color.line));
        _icon.Show(_phase switch
        {
            AgentPhase.Idle => _gettingReady || _speaking ? Weather.Windy : Weather.Calm,
            AgentPhase.Thinking => Weather.Windy,
            AgentPhase.Acting => Weather.Racing,
            _ => Weather.Sunny,
        });
        Reshaped?.Invoke();
    }

    // ----- the card

    private void OpenCard(CardShows shows, string text = "")
    {
        _shows = shows;
        _cardButtons.RemoveAllViews();
        _cardScroll.Show(text.Length > 0);
        _cardText.Text = text;
        _cardScroll.ScrollTo(0, 0);
        _cardButtons.Orientation = shows == CardShows.Menu ? Orientation.Vertical : Orientation.Horizontal;

        void Add(string label, Action clicked, bool primary = false)
        {
            var button = Context!.Push(label, clicked, primary);
            _cardButtons.AddView(button, shows == CardShows.Menu ? Context!.Wide(top: 6) : new LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { LeftMargin = _cardButtons.ChildCount > 0 ? Context!.Dp(10) : 0 });
        }
        void Choice(string label, Action? chosen) => Add(label, () => { CloseCard(); SetTyping(false); chosen?.Invoke(); });
        switch (shows)
        {
            case CardShows.Question:
                Add("No", () => _answer?.TrySetResult(false));
                Add("Yes, do it", () => _answer?.TrySetResult(true), primary: true);
                break;
            case CardShows.Setup:
                Choice("Not now", null);
                Add("Open settings", () => { CloseCard(); SettingsClicked?.Invoke(); }, primary: true);
                break;
            case CardShows.Answer:
                Add("Close", CloseCard);
                break;
            case CardShows.Menu:
                Choice("New task", NewTaskClicked);
                if (_lastAnswer.Length > 0) Add("Read the last answer", () => { SetTyping(false); OpenCard(CardShows.Answer, _lastAnswer); });
                Choice(_showMe ? "Turn off Show me mode" : "Show me where to tap instead", () => ShowMeChanged?.Invoke(_showMe = !_showMe));
                Choice("Settings", SettingsClicked);
                // With it gone, there would be no way to stop a task.
                if (!Busy) Choice("Hide Cloudive", HideClicked);
                break;
        }
        Reshape();
    }

    public void ShowSetup() => OpenCard(CardShows.Setup, "Choose an AI to get started.");

    /// <summary>Closes the card, unless there's a question in it that hasn't been answered.</summary>
    public void CloseCard()
    {
        if (_shows is not (CardShows.Question or CardShows.Nothing)) OpenCard(CardShows.Nothing);
    }

    /// <summary>Keeps what the AI last said, so that it can still be read once its caption has gone.</summary>
    public void Remember(string answer) => _lastAnswer = answer;

    public async Task<bool> ConfirmAsync(string question, CancellationToken ct)
    {
        SetTyping(false);
        OpenCard(CardShows.Question, question);
        var answer = _answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var _ = ct.Register(() => answer.TrySetCanceled(ct));
        try { return await answer.Task; }
        finally
        {
            _answer = null;
            OpenCard(CardShows.Nothing);
        }
    }

    public override bool DispatchKeyEvent(KeyEvent? e)
    {
        if (e is not { KeyCode: Keycode.Back }) return base.DispatchKeyEvent(e);
        if (e.Action == KeyEventActions.Up) SetTyping(false);
        return true;
    }

    /// <summary>Scrolls once it's taller than a share of the screen.</summary>
    private sealed class CappedScroll(Context context, double share) : ScrollView(context)
    {
        protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec) =>
            base.OnMeasure(widthMeasureSpec, MeasureSpec.MakeMeasureSpec((int)(Context!.Resources!.DisplayMetrics!.HeightPixels * share), MeasureSpecMode.AtMost));
    }
}
