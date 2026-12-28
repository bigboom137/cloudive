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
using Cloudive.Voice;

namespace Cloudive;

/// <summary>
/// What there is of Cloudive on a locked phone: a place to ask something, and the answer. It has a conversation of its own
/// that's limited to <see cref="PhoneTools.WhenLocked"/>, knows nothing of the person's chats or instructions, isn't saved,
/// and is forgotten when this closes. Everything else of Cloudive's stays hidden until the phone is unlocked. Live is
/// the same conversation out loud, and works as it does in <see cref="CloudiveService"/>.
/// </summary>
[Activity(Name = "app.cloudive.android.LockActivity", Label = "Cloudive", Exported = false, ShowWhenLocked = true, Theme = "@style/Cloudive.Unseen",
    TaskAffinity = "", LaunchMode = LaunchMode.SingleInstance, ExcludeFromRecents = true, WindowSoftInputMode = SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.KeyboardHidden | ConfigChanges.Keyboard | ConfigChanges.UiMode)]
public sealed class LockActivity : DressedActivity, IAgentUi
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

    private readonly Handler _quiet = new(Looper.MainLooper!), _read = new(Looper.MainLooper!), _beat = new(Looper.MainLooper!);
    private readonly PhoneSettings _settings = PhoneSettings.Current;
    private AgentSession _session = null!;
    private PhoneListener _voice = null!;
    private Speaker _speaker = null!;
    private Away? _away;
    private View _page = null!;
    private Morph _panel = null!;
    private Surge _surge = null!;
    private SkyView _sky = null!;
    private Orb _orb = null!;
    private LiveBar _bar = null!;
    private Captions _captions = null!;
    private SkyIcon _icon = null!;
    private LinearLayout _column = null!, _top = null!, _row = null!;
    private View _handle = null!;
    private TextView _state = null!, _asked = null!, _answer = null!;
    private ScrollView _answerScroll = null!;
    private EditText _input = null!;
    private Button _unlock = null!;
    private ImageButton _mic = null!, _talk = null!, _send = null!, _stop = null!;
    private MicrophoneBar _microphone = null!;
    private string _question = "", _doing = "", _saying = "", _words = "";
    private bool _spoken, _working, _live, _muted, _ready, _speaking, _there, _noted, _heard;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        var options = new AgentOptions { Limits = PhoneTools.WhenLocked, Speed = _settings.Speed, MaxSteps = 12 };
        _session = new AgentSession(new Behind(new PhoneSystem(this, locked: true)), this, options,
            () => _settings.Provider.NewConversation(PhoneSettings.GetKey(_settings.Provider), "", _settings.Speed, PhoneTools.WhenLocked));
        _speaker = new Speaker(this) { Speed = _settings.TalkingSpeed / 100f };
        _voice = new PhoneListener(this);
        _speaker.Word += end =>
        {
            if (!_live) return;
            _captions.Follow(end);
            _orb.SetLevel(0.75);
            _beat.PostDelayed(() => { if (_speaker.Talking) _orb.SetLevel(0.2); }, 130);
        };
        _speaker.Failed += message => Toast.MakeText(this, message, ToastLength.Long)!.Show();
        _voice.IsOwnVoice = text => _live && _speaker.Talking && !TalkingOver.IsPerson(text, _saying);
        _voice.Hearing += text =>
        {
            if (Theirs(text) is not { Length: > 0 } theirs) return;
            _asked.Text = theirs;
            if (_live && _settings.LiveShowsWords)
            {
                Caption(theirs, heard: true);
                // Nothing may come of it.
                _read.PostDelayed(() => { Caption(""); Refresh(); }, SkyView.HeardTime);
            }
            WaitForWords();
            Refresh();
        };
        _voice.Heard += text =>
        {
            // What's left may only have been meant to have it stop talking, which it has.
            if (Theirs(text) is not { Length: > 0 } theirs || theirs != text && Spoken.IsStop(theirs)) return;
            Ask(theirs);
            _spoken = true;
        };
        _voice.StopHeard += () =>
        {
            if (_live && _speaker.Talking) Interrupt();
            // With nothing to stop, it's the conversation that's over.
            else if (_live && !_session.Running) Finish();
            else
            {
                if (!_live) Listen(false);
                _session.Stop();
            }
        };
        _voice.Ready += () =>
        {
            // What it hears from here on is after that.
            if (!_speaker.Talking) _saying = "";
            _ready = true;
            Refresh();
        };
        _voice.SpeakingChanged += on => _speaking = on;
        _voice.Level += level =>
        {
            // While Cloudive talks, that's what it would mostly be hearing.
            if (_live && _speaker.Talking) return;
            foreach (var show in new Action<double>[] { _microphone.SetLevel, _bar.SetLevel, _icon.SetLevel, _orb.Hear }) show(level);
        };
        _voice.Failed += message => { if (_live) EndLive(); else Listen(false); Say(message); };
        _voice.Noted += Say;

        Window!.SetDecorFitsSystemWindows(false);
        SetContentView(Page());
        // Whoever has the phone next shouldn't find what was asked before.
        RegisterReceiver(_away = new Away(this), new IntentFilter(Intent.ActionScreenOff));
        _page.Post(() => { _surge.Rise(); _page.Buzz(FeedbackConstants.ContextClick); });
        if (_settings.Opens == OpensAs.Live && PhoneListener.Allowed(this)) StartLive();
        else if (_settings.Opens == OpensAs.Listening && PhoneListener.Allowed(this)) Listen(true);
        else Type();
    }

    private View Page()
    {
        var all = new FrameLayout(this);
        all.SetBackgroundColor(Android.Graphics.Color.Argb(110, 6, 18, 32));
        var fill = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent);
        all.AddView(_surge = new Surge(this), fill);
        all.AddView(_sky = new SkyView(this), new FrameLayout.LayoutParams(fill));
        var page = new Fitted(this) { ContentDescription = "Close Cloudive" };
        page.Click += (_, _) => Finish();
        all.AddView(_page = page, new FrameLayout.LayoutParams(fill));

        page.AddView(_orb = new Orb(this) { Visibility = ViewStates.Gone, DefaultFocusHighlightEnabled = false }, new FrameLayout.LayoutParams(this.Ball(), this.Ball(), GravityFlags.Top | GravityFlags.CenterHorizontal) { TopMargin = this.Dp(8) });
        _orb.Click += (_, _) => { if (_speaker.Talking) Interrupt(); else SetMuted(!_muted); };
        _orb.Yields(0.92f);

        var panel = _column = new LinearLayout(this) { Orientation = Orientation.Vertical, Clickable = true };
        // Says that it can be pulled down.
        panel.AddView(_handle = new View(this) { Background = this.Rounded(Resource.Color.line, 2) }, new LinearLayout.LayoutParams(this.Dp(34), this.Dp(4)) { Gravity = GravityFlags.CenterHorizontal, BottomMargin = this.Dp(8) });

        var top = _top = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        top.SetGravity(GravityFlags.CenterVertical);
        top.AddView(_icon = new SkyIcon(this), new LinearLayout.LayoutParams(this.Dp(42), this.Dp(42)) { RightMargin = this.Dp(10) });
        _state = this.Words("What would you like to know?", 17, bold: true);
        top.AddView(_state, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        top.AddView(this.Round(Resource.Drawable.ic_close, "Close", Finish));
        panel.AddView(top, this.Wide());

        panel.AddView(_asked = this.Words("", this.Reads(15), Resource.Color.text_quiet), this.Wide(top: 8));
        _asked.SetMaxLines(3);
        _asked.Ellipsize = TextUtils.TruncateAt.End;
        _asked.Show(false);
        _answer = this.Words("", this.Reads(17));
        _answerScroll = new Capped(this);
        _answerScroll.AddView(_answer);
        _answerScroll.Show(false);
        panel.AddView(_answerScroll, this.Wide(top: 8));

        panel.AddView(_microphone = new MicrophoneBar(this), this.Wide(top: 12));
        _microphone.MuteClicked += () => Listen(false);
        _microphone.Show(on: true, muted: false, "Microphone on", "Until you've asked something.");
        _microphone.Show(false);

        var row = _row = new LinearLayout(this) { Orientation = Orientation.Horizontal, Background = this.Rounded(Resource.Color.haze, 28) };
        row.SetGravity(GravityFlags.CenterVertical);
        row.SetPadding(this.Dp(16), this.Dp(3), this.Dp(4), this.Dp(3));
        _input = new EditText(this) { Hint = "Ask, or set a timer", Background = null, LongClickable = false, ImportantForAutofill = ImportantForAutofill.No };
        _input.SetTextSize(Android.Util.ComplexUnitType.Sp, this.Reads(17));
        _input.Matching();
        _input.SetTextColor(this.Paint(Resource.Color.text));
        _input.SetHintTextColor(this.Paint(Resource.Color.text_quiet));
        _input.SetPadding(this.Dp(4), 0, this.Dp(4), 0);
        // The keyboard shouldn't suggest what the owner usually writes, or learn from somebody else.
        _input.InputType = InputTypes.ClassText | InputTypes.TextFlagCapSentences | InputTypes.TextFlagNoSuggestions;
        _input.SetHorizontallyScrolling(false);
        // After the type, which would set it to one.
        _input.SetMaxLines(4);
        _input.ImeOptions = ImeAction.Send | (ImeAction)(int)(ImeFlags.NoExtractUi | ImeFlags.NoFullscreen | ImeFlags.NoPersonalizedLearning);
        _input.EditorAction += (_, e) => { e.Handled = true; Send(); };
        _input.KeyPress += (_, e) =>
        {
            e.Handled = e.KeyCode is Keycode.Enter or Keycode.NumpadEnter;
            if (e.Handled) Send();
        };
        _input.TextChanged += (_, _) => Refresh();
        row.AddView(_input, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        row.AddView(_mic = this.Round(Resource.Drawable.ic_mic, "Talk instead", () => Listen(true), back: Resource.Color.haze));
        row.AddView(_talk = this.Round(Resource.Drawable.ic_live, "Live: talk out loud", StartLive, back: Resource.Color.haze));
        row.AddView(_stop = this.Round(Resource.Drawable.ic_stop, "Stop", () => _session.Stop(), Resource.Color.coral, Resource.Color.haze));
        row.AddView(_send = this.Round(Resource.Drawable.ic_send, "Send", Send, Resource.Color.on_sky, Resource.Color.sky));
        // The phone's own space around the words is uneven on a Samsung, and puts them too high.
        row.Along(_input);
        panel.AddView(row, this.Wide(top: 14));
        panel.AddView(_unlock = this.Push("Unlock for everything else", Unlock), this.Wide(top: 10));
        panel.AddView(_captions = new Captions(this), this.Wide(top: 4, bottom: 8));
        panel.AddView(_bar = new LiveBar(this), new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { Gravity = GravityFlags.CenterHorizontal });
        _bar.MuteClicked += () => SetMuted(!_muted);
        _bar.KeyboardClicked += () => { EndLive(); Type(); };

        _panel = new Morph(this, panel, this.Corner(Look.PanelCorner), fromBottom: true, full: true);
        page.AddView(_panel, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom | GravityFlags.CenterHorizontal));
        _panel.Pulled = down => _panel.Put(Moves.Y, Math.Max(0, down));
        _panel.LetGo = speed =>
        {
            if (_panel.TranslationY > _panel.Height * 0.33f && speed > -300 || speed > 1400) Finish();
            else _panel.Go(Moves.Y, 0, 420, 0.72f, speed: speed);
        };
        _panel.Put(Moves.Y, this.Dp(170));
        _panel.Put(Moves.Alpha, 0);
        _panel.Go(Moves.Y, 0, 300, 0.76f);
        _panel.Go(Moves.Alpha, 1, 500, 1);
        Refresh();
        return all;
    }

    /// <summary>Shows how things are now. In Live that's the light, two buttons, and what there is to read.</summary>
    private void Refresh()
    {
        var (typed, talking, listening) = (_input.Text?.Trim().Length > 0, _live && _speaker.Talking, !_live && _voice.Active);
        _top.Show(!_live);
        _state.Text = _working ? _doing : listening ? "I'm listening" : _question.Length > 0 ? "Answer" : "What would you like to know?";
        _asked.Show(!_live && _asked.Text?.Length > 0);
        _answerScroll.Show(!_live && _answer.Text?.Length > 0);
        _captions.Show(_live ? _words : "", aloud: talking, _heard);
        _captions.Show(_captions.Any);
        // In Live, the panel is only a pill around its two buttons, unless there's something to read.
        var pill = _live && !_captions.Any;
        _handle.Show(!pill);
        _panel.SetFull(!pill);
        int side = this.Dp(pill ? 5 : 16), above = this.Dp(pill ? 3 : 8), under = this.Dp(pill ? 3 : _live ? 6 : 16);
        _column.SetPadding(side, above, side, under);
        _microphone.Show(listening);
        _row.Show(!_live);
        _unlock.Show(!_live);
        _send.Show(typed);
        _stop.Show(!typed && _working);
        _mic.Show(!typed && !_working && !listening);
        _talk.Show(!typed && !_working && !listening);

        _bar.Show(_live);
        _bar.SetDoing(_working && !talking ? _doing.Length > 0 ? _doing : "Thinking" : null);
        _bar.Show(on: !_muted && (!talking || _settings.LiveInterrupts), _muted);
        _orb.SetThere(_live);
        _orb.StateDescription = talking ? "Talking" : _working ? "Thinking" : _muted ? "Muted" : _ready ? "Listening" : "Getting ready";
        _orb.ContentDescription = talking ? "Interrupt" : _muted ? "Unmute the microphone" : "Mute the microphone";
        _orb.SetThinking(_working && !talking);
        _orb.SetDim(_muted && !talking);

        _icon.Show(_working ? Weather.Windy : Weather.Calm);
        _panel.SetLight(_live || listening || _working);
        _sky.SetGlow(_settings.Glows && _working);
        // Not in a conversation, which somebody holding the phone would keep ending by accident.
        _page.Clickable = !_live;
        if (_live || _working) Window!.AddFlags(WindowManagerFlags.KeepScreenOn);
        else Window!.ClearFlags(WindowManagerFlags.KeepScreenOn);
    }

    // ----- asking

    private void Type()
    {
        _input.RequestFocus();
        // That's for when this is only just opening. After Live, it has to be asked for.
        Window!.SetSoftInputMode(SoftInput.AdjustResize | SoftInput.StateVisible);
        _input.Post(() => { if (!_live) Window!.InsetsController?.Show(WindowInsets.Type.Ime()); });
    }

    private void Send()
    {
        if (_input.Text?.Trim() is not { Length: > 0 } text) return;
        _input.Text = "";
        HideKeyboard();
        Ask(text);
    }

    private void Ask(string text)
    {
        if (!_live) Listen(false);
        _speaker.Hush();
        (_question, _spoken) = (text, false);
        _asked.Text = text;
        _answer.Text = "";
        // What they said stays until there's an answer.
        if (_live && _settings.LiveShowsWords) Caption(text, heard: true);
        else Caption("");
        Refresh();
        _ = _session.SubmitAsync(_live ? CloudiveService.InLive(text, _settings.LiveTalks) : text, look: false);
    }

    private void HideKeyboard() => ((InputMethodManager)GetSystemService(InputMethodService)!).HideSoftInputFromWindow(_input.WindowToken, HideSoftInputFlags.None);

    private void Listen(bool on)
    {
        if (on && !PhoneListener.Allowed(this))
        {
            Say(NoMicrophone);
            return;
        }
        _ready = false;
        if (on)
        {
            // Otherwise it would hear itself.
            _speaker.Hush();
            HideKeyboard();
            _voice.Start();
        }
        else _voice.Stop();
        _icon.SetLevel(0);
        WaitForWords();
        Refresh();
    }

    private const string NoMicrophone = "To talk to Cloudive, unlock the phone and allow the microphone first.";

    /// <summary>A microphone that nobody is talking to shouldn't stay on.</summary>
    private void WaitForWords()
    {
        _quiet.RemoveCallbacksAndMessages(null);
        void After(long wait, Action then)
        {
            if (wait > 0) _quiet.PostDelayed(() =>
            {
                // Whoever is in the middle of a sentence gets to finish it.
                if (_speaking) _quiet.PostDelayed(then, 5000);
                else then();
            }, wait);
        }
        if (!_live)
        {
            if (_voice.Active) After(_settings.MicrophoneSeconds * 1000L, () => Listen(false));
            return;
        }
        // However long it takes to think or talk, that's not the person being quiet.
        if (_working || _speaker.Talking) return;
        if (!_muted) After(_settings.LiveMuteSeconds * 1000L, () => SetMuted(true));
        After(_settings.LiveEndsAfterMinutes * 60_000L, Finish);
    }

    /// <summary>What there is to read in Live.</summary>
    /// <param name="note">Whether it's something to know while it works, rather than an answer.</param>
    /// <param name="heard">Whether it's what the person said.</param>
    private void Caption(string words, bool note = false, bool heard = false)
    {
        _read.RemoveCallbacksAndMessages(null);
        (_words, _noted, _heard) = (words, note, heard);
    }

    /// <summary>Whoever missed some of what it said can still read that, and then there's only the pill again.</summary>
    private void Finished()
    {
        _read.RemoveCallbacksAndMessages(null);
        _read.PostDelayed(() => { Caption(""); Refresh(); }, SkyView.ReadingTime(_words));
    }

    private void Say(string text)
    {
        Caption(AnswerText.Plain(text), note: true);
        _answer.TextFormatted = this.Written(text);
        _answerScroll.ScrollTo(0, 0);
        Refresh();
        _answer.Reveal();
    }

    // ----- a spoken conversation

    private void StartLive()
    {
        if (_live) return;
        if (!PhoneListener.Allowed(this))
        {
            Say(NoMicrophone);
            return;
        }
        Listen(false);
        _speaker.Hush();
        HideKeyboard();
        (_live, _muted, _saying) = (true, false, "");
        _answer.Text = "";
        Caption("");
        _speaker.PauseOthers(_settings.LivePausesSounds);
        ListenLive();
    }

    /// <summary>Goes back to the panel to type in, with what was said last.</summary>
    private void EndLive()
    {
        (_live, _muted) = (false, false);
        _speaker.Hush();
        _speaker.PauseOthers(false);
        Listen(false);
    }

    private void ListenLive()
    {
        if (!_live) return;
        Hear();
        WaitForWords();
        Refresh();
    }

    /// <summary>Turns the microphone on, unless they muted it, it would hear itself, or something else is on the screen.</summary>
    private void Hear()
    {
        if (!_live || !_there || _muted || _voice.Active || _speaker.Talking && !_settings.LiveInterrupts) return;
        _ready = false;
        _voice.Start();
    }

    private void SetMuted(bool on)
    {
        if (!_live || _muted == on) return;
        _muted = on;
        if (on)
        {
            _voice.Stop();
            if (!_speaker.Talking) _orb.SetLevel(0);
            // They weren't finished, so it won't be sent.
            _asked.Text = _question;
            if (_heard && !_working) Caption("");
        }
        ListenLive();
    }

    private void SayLive(string text)
    {
        _noted = false;
        // Otherwise it would hear itself.
        if (_settings.LiveTalks && !_settings.LiveInterrupts) _voice.Stop();
        if (_settings.LiveTalks)
        {
            _saying = text;
            _speaker.Say(text, () => { StopTalking(); Answered(); });
            ListenLive();
        }
        else Answered();
    }

    private void Answered()
    {
        if (_settings.LiveMutesAfterAnswer) SetMuted(true);
        ListenLive();
    }

    /// <summary>Whatever was heard up to now may have been Cloudive itself, so listening starts over after this.</summary>
    private void StopTalking()
    {
        _speaker.Hush();
        _voice.Stop();
        _saying = "";
        _orb.SetLevel(0);
        Finished();
    }

    private void Interrupt()
    {
        StopTalking();
        ListenLive();
    }

    /// <summary>What the person said, if Cloudive may have been talking as well. In that case it stops.</summary>
    private string Theirs(string heard)
    {
        if (!_live || _saying.Length == 0) return heard;
        // They're still talking, so it goes on listening to the same sentence.
        if (_speaker.Talking)
        {
            _speaker.Hush();
            Finished();
            Refresh();
        }
        return TalkingOver.Without(heard, _saying);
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

    protected override void OnStart()
    {
        base.OnStart();
        _there = true;
        Hear();
    }

    protected override void OnStop()
    {
        base.OnStop();
        _there = false;
        // The clock app comes and goes when it's given a timer. Anything else means that they've moved on.
        if (!_working) Finish();
        else _voice.Stop();
    }

    public override void Finish()
    {
        // This can take a while to go, and nobody should be heard until then.
        _live = false;
        _quiet.RemoveCallbacksAndMessages(null);
        _voice?.Stop();
        _speaker?.Hush();
        base.Finish();
    }

    protected override void OnDestroy()
    {
        _quiet.RemoveCallbacksAndMessages(null);
        _read.RemoveCallbacksAndMessages(null);
        _beat.RemoveCallbacksAndMessages(null);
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

    private void OnMain(Action action) => RunOnUiThread(() => { if (!IsFinishing && !IsDestroyed) action(); });

    void IAgentUi.Status(AgentStatus status) => OnMain(() =>
    {
        // What it said while it worked is only for as long as that takes. An answer has come before this.
        if ((_noted || _heard) && status.Phase == AgentPhase.Idle) Caption("");
        (_working, _doing) = (status.Phase != AgentPhase.Idle, status.Text);
        WaitForWords();
        Refresh();
    });
    void IAgentUi.Say(string text) => OnMain(() => Say(text));
    void IAgentUi.Answer(string text) => OnMain(() =>
    {
        Say(text);
        // They can get another message in just before this.
        if (_session.Running) return;
        if (_live) SayLive(AnswerText.Plain(text));
        else if (_settings.ReadsAloud == ReadsAloud.Always || _spoken && _settings.ReadsAloud == ReadsAloud.WhenSpokenTo) _speaker.Say(Speaker.Words(text));
    });
    void IAgentUi.Fail(string message) => OnMain(() =>
    {
        Say(message);
        if (_live) SayLive(message);
    });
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
