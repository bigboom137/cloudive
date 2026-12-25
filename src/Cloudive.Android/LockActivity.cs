using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using Cloudive.Agent;
using Cloudive.Native;
using Cloudive.Phone;
using Cloudive.UI;

namespace Cloudive;

/// <summary>
/// What there is of Cloudive on a locked phone: a place to ask something, and the answer. It has a conversation of its own
/// that's limited to <see cref="PhoneTools.WhenLocked"/>, knows nothing of the person's chats or instructions, isn't saved,
/// and is forgotten when this closes. Everything else of Cloudive's stays hidden until the phone is unlocked.
/// </summary>
[Activity(Name = "app.cloudive.android.LockActivity", Label = "Cloudive", Exported = false, ShowWhenLocked = true, Theme = "@style/Cloudive.Unseen",
    TaskAffinity = "", LaunchMode = LaunchMode.SingleInstance, ExcludeFromRecents = true, WindowSoftInputMode = SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.KeyboardHidden | ConfigChanges.Keyboard)]
public sealed class LockActivity : Activity, IAgentUi
{
    /// <summary>Opens this if the phone is locked, everything is set up and the person allows it, or closes it if it's open.</summary>
    /// <returns>Whether it did.</returns>
    internal static bool Open(Context from)
    {
        // A phone that would unlock without asking for anything has nothing to protect.
        if (from.GetSystemService(KeyguardService) is not KeyguardManager { IsKeyguardLocked: true, IsDeviceLocked: true }) return false;
        if (CloudiveService.Current is null || PhoneSettings.Current is not { AnswersWhenLocked: true, Ready: true }) return false;
        from.StartActivity(new Intent(from, typeof(LockActivity)).AddFlags(ActivityFlags.NewTask | ActivityFlags.NoAnimation));
        return true;
    }

    private readonly Handler _main = new(Looper.MainLooper!);
    private readonly PhoneSettings _settings = PhoneSettings.Current;
    private AgentSession _session = null!;
    private PhoneListener _voice = null!;
    private Speaker _speaker = null!;
    private Away? _away;
    private SkyIcon _icon = null!;
    private TextView _state = null!, _asked = null!, _answer = null!;
    private ScrollView _answerScroll = null!;
    private EditText _input = null!;
    private ImageButton _mic = null!, _send = null!, _stop = null!;
    private MicrophoneBar _microphone = null!;
    private string _question = "";
    private bool _spoken, _working;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        var options = new AgentOptions { Limits = PhoneTools.WhenLocked, Speed = _settings.Speed, MaxSteps = 12 };
        _session = new AgentSession(new Behind(new PhoneSystem(this, locked: true)), this, options,
            () => _settings.Provider.NewConversation(PhoneSettings.GetKey(_settings.Provider), "", _settings.Speed, PhoneTools.WhenLocked));
        _speaker = new Speaker(this) { Speed = _settings.TalkingSpeed / 100f };
        _voice = new PhoneListener(this);
        _voice.Hearing += text => { _asked.Text = text; _asked.Show(true); WaitForWords(); };
        _voice.Heard += text => { Ask(text); _spoken = true; };
        _voice.StopHeard += () => { Listen(false); _session.Stop(); };
        _voice.Level += level => { _microphone.SetLevel(level); _icon.SetLevel(level); };
        _voice.Failed += message => { Listen(false); Say(message); };

        Window!.SetDecorFitsSystemWindows(false);
        SetContentView(Page());
        // Whoever has the phone next shouldn't find what was asked before.
        RegisterReceiver(_away = new Away(this), new IntentFilter(Intent.ActionScreenOff));
        if (_settings.Opens is OpensAs.Listening or OpensAs.Live && PhoneListener.Allowed(this)) Listen(true);
        else Type();
    }

    private View Page()
    {
        var page = new Fitted(this) { ContentDescription = "Close Cloudive" };
        page.SetBackgroundColor(Android.Graphics.Color.Argb(110, 6, 18, 32));
        page.Click += (_, _) => Finish();

        var panel = new LinearLayout(this) { Orientation = Orientation.Vertical, Clickable = true, Background = this.Rounded(Resource.Color.surface, 28, Resource.Color.line) };
        panel.SetPadding(this.Dp(16), this.Dp(14), this.Dp(16), this.Dp(16));

        var top = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        top.SetGravity(GravityFlags.CenterVertical);
        top.AddView(_icon = new SkyIcon(this), new LinearLayout.LayoutParams(this.Dp(42), this.Dp(42)) { RightMargin = this.Dp(10) });
        _state = this.Words("What would you like to know?", 17, bold: true);
        top.AddView(_state, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        top.AddView(this.Round(Resource.Drawable.ic_close, "Close", Finish));
        panel.AddView(top, this.Wide());

        panel.AddView(_asked = this.Words("", 15, Resource.Color.text_quiet), this.Wide(top: 8));
        _asked.SetMaxLines(3);
        _asked.Ellipsize = TextUtils.TruncateAt.End;
        _asked.Show(false);
        _answer = this.Words("", 17);
        _answerScroll = new Capped(this);
        _answerScroll.AddView(_answer);
        _answerScroll.Show(false);
        panel.AddView(_answerScroll, this.Wide(top: 8));

        panel.AddView(_microphone = new MicrophoneBar(this), this.Wide(top: 12));
        _microphone.MuteClicked += () => Listen(false);
        _microphone.Show(on: true, muted: false, "Microphone on", "Until you've asked something.");
        _microphone.Show(false);

        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal, Background = this.Rounded(Resource.Color.haze, 24) };
        row.SetGravity(GravityFlags.CenterVertical);
        row.SetPadding(this.Dp(16), this.Dp(3), this.Dp(4), this.Dp(3));
        _input = new EditText(this) { Hint = "Ask, or set a timer", Background = null, LongClickable = false, ImportantForAutofill = ImportantForAutofill.No };
        _input.SetTextSize(Android.Util.ComplexUnitType.Sp, 17);
        _input.SetTextColor(this.Paint(Resource.Color.text));
        _input.SetHintTextColor(this.Paint(Resource.Color.text_quiet));
        _input.SetMaxLines(4);
        // The keyboard shouldn't suggest what the owner usually writes, or learn from somebody else.
        _input.InputType = InputTypes.ClassText | InputTypes.TextFlagCapSentences | InputTypes.TextFlagNoSuggestions;
        _input.SetHorizontallyScrolling(false);
        _input.ImeOptions = ImeAction.Send | (ImeAction)(int)(ImeFlags.NoExtractUi | ImeFlags.NoFullscreen | ImeFlags.NoPersonalizedLearning);
        _input.EditorAction += (_, e) => { e.Handled = true; Send(); };
        _input.KeyPress += (_, e) =>
        {
            e.Handled = e.KeyCode is Keycode.Enter or Keycode.NumpadEnter;
            if (e.Handled) Send();
        };
        _input.TextChanged += (_, _) => ShowButtons();
        row.AddView(_input, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        row.AddView(_mic = this.Round(Resource.Drawable.ic_mic, "Talk instead", () => Listen(true), back: Resource.Color.haze));
        row.AddView(_stop = this.Round(Resource.Drawable.ic_stop, "Stop", () => _session.Stop(), Resource.Color.coral, Resource.Color.haze));
        row.AddView(_send = this.Round(Resource.Drawable.ic_send, "Send", Send, Resource.Color.on_sky, Resource.Color.sky));
        panel.AddView(row, this.Wide(top: 14));
        panel.AddView(this.Push("Unlock for everything else", Unlock), this.Wide(top: 10));
        ShowButtons();

        page.AddView(panel, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom)
            { LeftMargin = this.Dp(8), RightMargin = this.Dp(8), BottomMargin = this.Dp(8) });
        panel.Arrive(0, 60);
        return page;
    }

    private void ShowButtons()
    {
        var typed = _input.Text?.Trim().Length > 0;
        _send.Show(typed);
        _stop.Show(!typed && _working);
        _mic.Show(!typed && !_working && !_voice.Active);
    }

    // ----- asking

    private void Type()
    {
        _input.RequestFocus();
        Window!.SetSoftInputMode(SoftInput.AdjustResize | SoftInput.StateVisible);
    }

    private void Send()
    {
        if (_input.Text?.Trim() is not { Length: > 0 } text) return;
        _input.Text = "";
        ((InputMethodManager)GetSystemService(InputMethodService)!).HideSoftInputFromWindow(_input.WindowToken, HideSoftInputFlags.None);
        Ask(text);
    }

    private void Ask(string text)
    {
        Listen(false);
        _speaker.Hush();
        (_question, _spoken) = (text, false);
        _asked.Text = text;
        _asked.Show(true);
        _answerScroll.Show(false);
        _ = _session.SubmitAsync(text, look: false);
    }

    private void Listen(bool on)
    {
        _main.RemoveCallbacksAndMessages(null);
        if (on && !PhoneListener.Allowed(this))
        {
            Say("To talk to Cloudive, unlock the phone and allow the microphone first.");
            return;
        }
        if (on)
        {
            // Otherwise it would hear itself.
            _speaker.Hush();
            ((InputMethodManager)GetSystemService(InputMethodService)!).HideSoftInputFromWindow(_input.WindowToken, HideSoftInputFlags.None);
            _voice.Start();
        }
        else _voice.Stop();
        _icon.SetLevel(0);
        _microphone.Show(_voice.Active);
        if (_voice.Active) _state.Text = "I'm listening";
        else if (!_working) _state.Text = _question.Length > 0 ? "Answer" : "What would you like to know?";
        ShowButtons();
        if (_voice.Active) WaitForWords();
    }

    /// <summary>A microphone that nobody is talking to shouldn't stay on.</summary>
    private void WaitForWords()
    {
        _main.RemoveCallbacksAndMessages(null);
        _main.PostDelayed(() => Listen(false), _settings.MicrophoneSeconds * 1000L);
    }

    private void Say(string text)
    {
        _answer.TextFormatted = this.Written(text);
        _answerScroll.Show(true);
        _answerScroll.ScrollTo(0, 0);
        _answer.Reveal();
    }

    private void Unlock() => (GetSystemService(KeyguardService) as KeyguardManager)?.RequestDismissKeyguard(this, new Unlocking(this));

    private sealed class Unlocking(LockActivity page) : KeyguardManager.KeyguardDismissCallback
    {
        public override void OnDismissSucceeded()
        {
            var question = page._question;
            page.Finish();
            // It may have been what it had to be unlocked for. It's there to be sent, changed or thrown away.
            CloudiveService.Current?.Attach(null, question);
        }
    }

    // ----- coming and going

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        // The same button again closes it.
        Finish();
    }

    protected override void OnStop()
    {
        base.OnStop();
        // The clock app comes and goes when it's given a timer. Anything else means that they've moved on.
        if (!_working) Finish();
    }

    protected override void OnDestroy()
    {
        _main.RemoveCallbacksAndMessages(null);
        if (_away is not null) UnregisterReceiver(_away);
        _voice?.Stop();
        _speaker?.Dispose();
        _session?.Reset();
        base.OnDestroy();
    }

    private sealed class Away(LockActivity page) : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent) => page.Finish();
    }

    // ----- what the agent has to say

    private void OnMain(Action action) => RunOnUiThread(() => { if (!IsDestroyed) action(); });

    void IAgentUi.Status(AgentStatus status) => OnMain(() =>
    {
        _working = status.Phase != AgentPhase.Idle;
        _state.Text = _working ? status.Text : _question.Length > 0 ? "Answer" : "What would you like to know?";
        _icon.Show(_working ? Weather.Windy : Weather.Calm);
        if (_working) Window!.AddFlags(WindowManagerFlags.KeepScreenOn);
        else Window!.ClearFlags(WindowManagerFlags.KeepScreenOn);
        ShowButtons();
    });
    void IAgentUi.Say(string text) => OnMain(() => Say(text));
    void IAgentUi.Answer(string text) => OnMain(() =>
    {
        Say(text);
        if (_settings.ReadsAloud == ReadsAloud.Always || _spoken && (_settings.ReadsAloud == ReadsAloud.WhenSpokenTo || _settings.Opens == OpensAs.Live)) _speaker.Say(AnswerText.Plain(text));
    });
    void IAgentUi.Fail(string message) => OnMain(() => Say(message));
    // Within the limits there's nothing to ask about or point at.
    Task<bool> IAgentUi.ConfirmAsync(string question, CancellationToken ct) => Task.FromResult(false);
    void IAgentUi.Point(Px screenPosition, string label) { }
    void IAgentUi.ClearPointer() { }

    /// <summary>What's behind the lock screen, which can't be seen or touched from here.</summary>
    private sealed class Behind(PhoneSystem system) : IDesktop
    {
        private const string Locked = "The phone is locked.";
        public ScreenView View { get; } = new(new System.Drawing.Rectangle(0, 0, 1, 1), 1);
        public Px Cursor => new(0, 0);
        public void SelectScreen() { }
        public void ReleaseAll() { }
        public Task<Shot> CaptureAsync(CancellationToken ct) => throw new ArgumentException(Locked);
        public Task<Shot> CaptureSettledAsync(CancellationToken ct) => throw new ArgumentException(Locked);
        public Task<Shot> CaptureCloseUpAsync(Px a, Px b, CancellationToken ct) => throw new ArgumentException(Locked);
        public Task<ActionTarget> InspectAsync(ComputerAction action) => throw new ArgumentException(Locked);
        public Task PerformAsync(ComputerAction action, Speed speed, CancellationToken ct) => throw new ArgumentException(Locked);
        public Task<string> UseSystemAsync(ComputerAction action, CancellationToken ct) => system.UseAsync(action, ct);
    }

    /// <summary>Stays clear of the keyboard and the edges of the screen.</summary>
    private sealed class Fitted(Context context) : FrameLayout(context)
    {
        public override WindowInsets? OnApplyWindowInsets(WindowInsets? insets)
        {
            if (insets?.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout() | WindowInsets.Type.Ime()) is { } kept) SetPadding(kept.Left, kept.Top, kept.Right, kept.Bottom);
            return WindowInsets.Consumed;
        }
    }

    /// <summary>Scrolls once it would take up most of the screen.</summary>
    private sealed class Capped(Context context) : ScrollView(context)
    {
        protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec) =>
            base.OnMeasure(widthMeasureSpec, MeasureSpec.MakeMeasureSpec((int)(Resources!.DisplayMetrics!.HeightPixels * 0.4), MeasureSpecMode.AtMost));
    }
}
