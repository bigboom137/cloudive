using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Runtime;
using Android.Views;
using Android.Views.InputMethods;
using Cloudive.Agent;
using Cloudive.Phone;
using Rectangle = System.Drawing.Rectangle;

namespace Cloudive.UI;

/// <summary>
/// Everything Cloudive puts over other apps, and when. With nothing going on, that's nothing at all. The panel comes when
/// it's asked for, the pill is there while the agent works or the microphone is on, and the sky can't be touched.
/// </summary>
internal sealed class Overlay : ICurtain
{
    /// <summary>How soon after a touch the shortcut follows, if that touch was part of the shortcut.</summary>
    private const long Moment = 1500;

    private readonly Context _context;
    private readonly IWindowManager _windows;
    private readonly PhoneSettings _settings;
    private readonly Handler _main = new(Looper.MainLooper!), _quiet = new(Looper.MainLooper!), _read = new(Looper.MainLooper!), _goodbye = new(Looper.MainLooper!);
    private readonly IslandLink _island;
    private readonly PillView _pill;
    private readonly SheetView _sheet;
    private readonly Layer _pillLayer, _sheetLayer, _watchLayer;
    private readonly WindowManagerLayoutParams _skyPlace;
    private AgentPhase _phase = AgentPhase.Idle;
    private SheetShows _shows;
    private TaskCompletionSource<bool>? _answer;
    private string _status = "", _lastAnswer = "", _question = "";
    private bool _listening, _ready, _speaking, _leaving, _failed, _composing, _letsThrough, _dragging, _carryOn, _removed, _away;
    private int _lifted;
    private bool _live, _circled, _muted, _talking, _interruptible, _sent, _noted, _heard, _unrestricted;
    private string _note = "", _words = "";
    private string? _look;
    private long _takenOverAt = -Moment, _backAt = -Moment;
    private (Bitmap Screen, Task<ScreenMap> Map)? _behind;
    private int _typing;

    public SkyView Sky { get; }
    public event Action<string>? Submitted;
    public event Action? StopClicked, ResumeClicked, SettingsClicked, NewTaskClicked, UnrestrictedClicked;
    public event Action<bool>? ShowMeChanged, VoiceChanged, ComposingChanged, ReadAloudChanged;
    public event Action<Quick>? QuickClicked;
    public event Action<string>? SearchClicked;
    /// <summary>Something typed about what's circled.</summary>
    public event Action<string>? Asked;
    /// <summary>The panel has closed.</summary>
    public event Action? Left;
    public event Action? PictureDropped, OrbClicked, MuteClicked, Raised;
    /// <summary>In a conversation, nobody has said anything for as long as the microphone should wait.</summary>
    public event Action? Quieted;
    /// <summary>Something other than the pill was touched, by the person or by the agent.</summary>
    /// <summary>Says whether it was certainly a finger. If not, it may have been the agent.</summary>
    public event Action<bool>? TouchedOutside;

    public Overlay(Context context, PhoneSettings settings, IslandLink island, bool showMe)
    {
        (_context, _settings, _island) = (context, settings, island);
        _windows = context.GetSystemService(Context.WindowService).JavaCast<IWindowManager>()!;
        // When it gets dark partway through a task, these are only replaced after it. Until then they keep the colors they
        // were made with, rather than some of each.
        var look = Style.Now.On(context);
        Sky = new SkyView(look);
        _skyPlace = NewPlace(ViewGroup.LayoutParams.MatchParent, WindowManagerFlags.NotFocusable | WindowManagerFlags.NotTouchable | WindowManagerFlags.LayoutNoLimits, "Cloudive captions");

        _pill = new PillView(look);
        _pill.StopClicked += StopOrHush;
        _pill.ResumeClicked += () => ResumeClicked?.Invoke();
        _pill.MuteClicked += () => MuteClicked?.Invoke();
        _pill.View.Touch += (_, e) =>
        {
            e.Handled = false;
            if (e.Event?.Action == MotionEventActions.Outside && _pillLayer!.There) TouchedOutside?.Invoke(IsFinger(e.Event));
        };
        _pill.Grip.SetOnTouchListener(new Dragger(this));
        _pill.Grip.Click += (_, _) => { if (_shows == SheetShows.Nothing && !_leaving && !_away) Compose(); };
        _pillLayer = new Layer(this, _pill.View, NewPlace(ViewGroup.LayoutParams.WrapContent, WindowManagerFlags.NotFocusable | WindowManagerFlags.NotTouchModal | WindowManagerFlags.WatchOutsideTouch | WindowManagerFlags.LayoutNoLimits, "Cloudive"));
        // Stops the phone from switching off partway through a task.
        _pillLayer.Place.Flags |= WindowManagerFlags.KeepScreenOn;

        _sheet = new SheetView(look);
        _sheet.SetShowMe(showMe);
        _sheet.Submitted += text =>
        {
            if (_circled)
            {
                Asked?.Invoke(text);
                return;
            }
            Submitted?.Invoke(text);
            Close();
        };
        _sheet.QuickClicked += quick => QuickClicked?.Invoke(quick);
        _sheet.SearchClicked += look => { Close(); SearchClicked?.Invoke(look); };
        _sheet.PictureDropped += () => PictureDropped?.Invoke();
        _sheet.OrbClicked += () => OrbClicked?.Invoke();
        _sheet.MuteClicked += () => MuteClicked?.Invoke();
        _sheet.Raised += () => Raised?.Invoke();
        _sheet.ReadAloudChanged += on => ReadAloudChanged?.Invoke(on);
        _sheet.Circle.Picked += _ => { _note = ""; if (_shows == SheetShows.Answer) _shows = SheetShows.Circle; Refresh(); };
        _sheet.Circle.Touched += CloseKeyboard;
        _sheet.Drawing += () =>
        {
            if (_behind is not var (screen, map))
            {
                // It has to be looked at first, so this one only gets it ready to be drawn on.
                QuickClicked?.Invoke(Quick.Circle);
                return;
            }
            _behind = null;
            BeginCircle(screen, map.IsCompletedSuccessfully ? map.Result : ScreenMap.Empty, dimmed: 0.5f);
        };
        _sheet.Dismissed += Dismiss;
        _sheet.ReplyClicked += () =>
        {
            // The button to stop it goes away along with the answer.
            ReadAloudChanged?.Invoke(false);
            if (!_circled) Compose();
            else
            {
                // Still about what's circled.
                (_shows, _note) = (SheetShows.Circle, "");
                Refresh();
                OpenKeyboard();
            }
        };
        _sheet.StopClicked += () => { Close(); Stop(); };
        _sheet.SettingsClicked += () => { Close(); SettingsClicked?.Invoke(); };
        _sheet.NewTaskClicked += () => { NewTaskClicked?.Invoke(); Refresh(); };
        _sheet.ShowMeChanged += on => ShowMeChanged?.Invoke(on);
        _sheet.MoreOpened += CloseKeyboard;
        _sheet.UnrestrictedClicked += () => UnrestrictedClicked?.Invoke();
        _sheet.VoiceChanged += on =>
        {
            if (!on) _shows = SheetShows.Compose;
            VoiceChanged?.Invoke(on);
        };
        _sheet.Answered += yes => _answer?.TrySetResult(yes);
        _sheetLayer = new Layer(this, _sheet, NewPlace(ViewGroup.LayoutParams.MatchParent, WindowManagerFlags.NotFocusable, "Cloudive panel"));
        _sheetLayer.Gone += () => { if (!_circled) _sheet.Circle.Forget(); };
        // While the island takes the pill's place, there's still something that has to notice touches and keep the phone on.
        var watcher = new View(context);
        watcher.Touch += (_, e) =>
        {
            e.Handled = false;
            if (e.Event?.Action == MotionEventActions.Outside && _watchLayer!.There) TouchedOutside?.Invoke(IsFinger(e.Event));
        };
        _watchLayer = new Layer(this, watcher, NewPlace(1, WindowManagerFlags.NotFocusable | WindowManagerFlags.NotTouchModal | WindowManagerFlags.WatchOutsideTouch | WindowManagerFlags.KeepScreenOn, "Cloudive watcher"));
        _windows.AddView(Sky, _skyPlace);
        _island.RoomChanged += Refresh;
        SetAway(Locked);
    }

    private static WindowManagerLayoutParams NewPlace(int size, WindowManagerFlags flags, string title)
    {
        var place = new WindowManagerLayoutParams(size, size, WindowManagerTypes.AccessibilityOverlay, flags | WindowManagerFlags.LayoutInScreen | WindowManagerFlags.HardwareAccelerated, Format.Translucent)
        {
            Gravity = GravityFlags.Top | GravityFlags.CenterHorizontal,
            LayoutInDisplayCutoutMode = LayoutInDisplayCutoutMode.Always,
            // Positions are then counted from the corner of the screen, not from below the status bar.
            FitInsetsTypes = 0,
            SoftInputMode = SoftInput.AdjustResize | SoftInput.StateUnspecified,
            Title = title,
        };
        // While it slides somewhere, it catches touches along the way.
        if (OperatingSystem.IsAndroidVersionAtLeast(35)) place.SetCanPlayMoveAnimation(false);
        return place;
    }

    public void Remove()
    {
        // The session still reports that it has ended, after the windows are gone.
        _removed = true;
        _island.RoomChanged -= Refresh;
        _island.Show(IslandPhase.Nothing);
        _quiet.RemoveCallbacksAndMessages(null);
        _goodbye.RemoveCallbacksAndMessages(null);
        _read.RemoveCallbacksAndMessages(null);
        _answer?.TrySetCanceled();
        _pillLayer.Drop();
        _sheetLayer.Drop();
        _watchLayer.Drop();
        _sheet.Circle.Forget();
        ForgetBehind();
        _windows.RemoveView(Sky);
    }

    // ----- what's going on

    private bool Busy => _phase != AgentPhase.Idle;
    /// <summary>Touches made by an app don't come from a device.</summary>
    private static bool IsFinger(MotionEvent touch) => touch.DeviceId >= 0;

    /// <summary>Whether what's going on is shown at the top of the screen, by the pill or by the island.</summary>
    private bool Aside => _pillLayer.There || _watchLayer.There;
    /// <summary>Whether the panel is up, and mustn't be replaced by one in other colors.</summary>
    public bool Open => _shows != SheetShows.Nothing;
    /// <summary>Whether an answer is there to be read.</summary>
    public bool ShowsAnswer => _shows == SheetShows.Answer && !_away;

    private bool Locked => _context.GetSystemService(Context.KeyguardService) is Android.App.KeyguardManager { IsKeyguardLocked: true };

    /// <summary>
    /// Whether the phone is locked, or its screen is off. Overlays show on the lock screen too, where anybody could read
    /// the answer, or say Yes to a question. So whatever was open waits until the person is back.
    /// </summary>
    public void SetAway(bool away)
    {
        if (_away == away) return;
        _away = away;
        Sky.Hush(away);
        if (!away && Open) _backAt = SystemClock.UptimeMillis();
        if (away && _listening) VoiceChanged?.Invoke(false);
        Refresh();
    }

    /// <summary>The accessibility shortcut: opens the panel, or closes it if it's open.</summary>
    /// <returns>Whether it opened, and so whether it should start listening if that's what the person likes.</returns>
    /// <param name="write">Whether it should open to write in, or something else is about to come up instead.</param>
    public bool Summon(bool ready, bool write = true)
    {
        SetAway(false);
        // Unlocking the phone to get here has just brought back what was open.
        if (_shows == SheetShows.Question || Open && SystemClock.UptimeMillis() - _backAt < Moment) return false;
        if (Open)
        {
            Dismiss();
            return false;
        }
        Sky.ClearCaption();
        // Swiping up with two fingers, or tapping Android's floating button, also counts as touching the screen. That was
        // to get here, and not to take over, so the agent carries on afterwards.
        _carryOn = _phase == AgentPhase.TakenOver && SystemClock.UptimeMillis() - _takenOverAt < Moment;
        if (!ready) ShowSetup();
        else if (write || Busy) Compose();
        return ready;
    }

    // ----- the app

    private bool _inApp;

    /// <summary>Whether the app is open, which shows what's going on by itself.</summary>
    public void SetInApp(bool on)
    {
        if (_inApp == on) return;
        _inApp = on;
        Refresh();
    }

    /// <summary>The answer grows to fill the screen. It's closed once the app is there.</summary>
    public void Grow() => _sheet.Grow();

    // ----- circling something

    /// <summary>Whether it's about something on the frozen screen.</summary>
    public bool Circling => _circled;
    public CircleView Circle => _sheet.Circle;

    /// <summary>Whether there's nothing of Cloudive's on the screen, not even on its way out.</summary>
    public bool Clear => !_sheetLayer.Seen && !_pillLayer.Seen && Sky.Visibility != ViewStates.Visible;

    /// <summary>Keeps what's behind the panel for as long as that's open to write in, so that it can be drawn on at once.</summary>
    public void KeepBehind(Bitmap screen, Task<ScreenMap> map)
    {
        ForgetBehind();
        _behind = (screen, map);
        // The panel may be gone again, or be about something else.
        if (!WantsBehind) ForgetBehind();
    }

    private bool WantsBehind => !_removed && !_away && !Busy && _shows is SheetShows.Compose or SheetShows.Listen;

    private void ForgetBehind()
    {
        _behind?.Screen.Dispose();
        _behind = null;
    }

    /// <summary>An app has come to the front. Going home leaves the panel open, and then it's no longer what was there.</summary>
    public void OnFront(string app)
    {
        if (_behind is { Map: { IsCompletedSuccessfully: true, Result.App: { Length: > 0 } was } } && was != app) ForgetBehind();
    }

    /// <param name="screen">What's on the screen. It's let go of when this closes.</param>
    /// <param name="map">What was where on it.</param>
    /// <param name="dimmed">How much darker the panel had already made it.</param>
    public void BeginCircle(Bitmap screen, ScreenMap map, float dimmed = 0)
    {
        if (_removed || _away || _shows == SheetShows.Question)
        {
            screen.Dispose();
            return;
        }
        (_circled, _shows, _note) = (true, SheetShows.Circle, "");
        _sheet.Circle.Begin(screen, map, dimmed);
        // Not before, because the panel closes along with the microphone while it's only there for that.
        if (_listening) VoiceChanged?.Invoke(false);
        Refresh();
    }

    /// <summary>Says something in the panel, where captions would be behind it.</summary>
    public void Note(string text)
    {
        if (_shows != SheetShows.Circle) return;
        _note = text;
        Refresh();
    }

    /// <summary>The picture of the screen no longer fits it.</summary>
    public void OnTurned()
    {
        PlacePill();
        ForgetBehind();
        if (_circled) Close();
    }

    // ----- talking back and forth

    public void SetLive(bool on)
    {
        if (_live == on) return;
        (_live, _muted, _talking, _sent) = (on, false, false, false);
        Caption("");
        if (on) (_circled, _shows) = (false, SheetShows.Live);
        else if (_shows == SheetShows.Live) _shows = SheetShows.Nothing;
        Refresh();
    }

    /// <summary>Shows an answer in the conversation.</summary>
    /// <param name="aloud">Whether it's being said as well, until <see cref="LiveSaid"/>.</param>
    /// <param name="interruptible">Whether talking interrupts it, and not only a tap.</param>
    public void LiveSays(string words, bool aloud, bool interruptible)
    {
        if (!_live) return;
        // However long it takes to say it, that's not the person being quiet.
        (_talking, _interruptible, _sent) = (aloud, interruptible, false);
        Caption(words);
        WaitForWords();
        Refresh();
    }

    /// <param name="note">Whether it's something to know while it works, rather than an answer.</param>
    /// <param name="heard">Whether it's what the person said.</param>
    private void Caption(string words, bool note = false, bool heard = false)
    {
        _read.RemoveCallbacksAndMessages(null);
        (_words, _noted, _heard) = (words, note, heard);
    }

    /// <summary>What it has to say while it works: in the conversation if that's open, and otherwise on the screen.</summary>
    public void Say(string text)
    {
        if (_live && _shows == SheetShows.Live && !_away)
        {
            Caption(AnswerText.Plain(text), note: true);
            Refresh();
        }
        else Sky.Say(text);
    }

    /// <summary>The voice has got this far into the answer.</summary>
    public void Follow(int end) => _sheet.Follow(end);

    /// <summary>It has said all of it, or was interrupted.</summary>
    public void LiveSaid()
    {
        if (!_talking) return;
        _talking = false;
        SetLevel(0);
        // Whoever missed some of it can still read that, and then there's only the pill again.
        _read.RemoveCallbacksAndMessages(null);
        _read.PostDelayed(() => { Caption(""); Refresh(); }, SkyView.ReadingTime(_words));
        WaitForWords();
        Refresh();
    }

    /// <summary>Muted, it's still a matter of listening, but the microphone is off until the person wants it back.</summary>
    public void SetMuted(bool on)
    {
        if (_muted == on) return;
        _muted = on;
        if (on)
        {
            SetHearing(false);
            if (!_talking) SetLevel(0);
            // They weren't finished, so it won't be sent.
            if (_heard && !_sent) Caption("");
        }
        WaitForWords();
        Refresh();
    }

    private void ShowLive()
    {
        var thinking = !_talking && (Busy || _sent);
        _sheet.SetLight(_talking ? "Talking" : thinking ? "Thinking" : _muted ? "Muted" : _ready ? "Listening" : "Getting ready",
            _talking ? "Interrupt" : _muted ? "Unmute the microphone" : "Mute the microphone", thinking, dim: _muted && !_talking);
        _sheet.SetLive(_words, _talking, thinking ? Busy && _status.Length > 0 ? _status : "Thinking" : null, on: !_muted && (!_talking || _interruptible), _muted, _heard);
    }

    /// <summary>Opens the conversation again after something was done on the screen.</summary>
    public void BackToLive()
    {
        if (!_live || _shows == SheetShows.Question) return;
        _shows = SheetShows.Live;
        Refresh();
    }

    /// <summary>Shows whether it goes ahead without asking first, for as long as that lasts.</summary>
    public void SetUnrestricted(bool on)
    {
        _unrestricted = on;
        _sheet.SetUnrestricted(on);
        _pill.SetUnrestricted(on);
        Refresh();
    }

    public void SetReading(bool on) => _sheet.SetReading(on);

    /// <summary>What goes along with the next message.</summary>
    public void SetPicture(Bitmap? picture)
    {
        _sheet.SetPicture(picture);
        if (Open) Refresh();
    }

    /// <summary>Opens the panel to write in.</summary>
    /// <param name="draft">What's already written, if anything.</param>
    public void Write(string draft = "")
    {
        if (_shows == SheetShows.Question) return;
        if (draft.Length > 0)
        {
            _sheet.Input.Text = draft;
            _sheet.Input.SetSelection(_sheet.Input.Text?.Length ?? 0);
        }
        Sky.ClearCaption();
        Compose();
    }

    private void Compose()
    {
        (_shows, _circled) = (SheetShows.Compose, false);
        // Typing and talking at once would send the sound of the keys.
        if (_listening) VoiceChanged?.Invoke(false);
        Refresh();
    }

    public void ShowSetup()
    {
        _shows = SheetShows.Setup;
        if (_listening) VoiceChanged?.Invoke(false);
        Refresh();
    }

    /// <summary>Opens the panel to read the last answer in, unless there's something else in it.</summary>
    public void ShowAnswer()
    {
        // Somebody who's already writing the next message sees it above that.
        if (_shows == SheetShows.Compose) return;
        if (Open && !_circled)
        {
            Sky.Say(_lastAnswer);
            return;
        }
        // In case it was locked without the screen going off.
        if (Locked) SetAway(true);
        Sky.ClearCaption();
        _shows = SheetShows.Answer;
        // Nothing in it shows that the microphone is on.
        if (_listening) VoiceChanged?.Invoke(false);
        Refresh();
    }

    public void Close()
    {
        if (_shows is SheetShows.Nothing or SheetShows.Question) return;
        (_shows, _circled) = (SheetShows.Nothing, false);
        Refresh();
    }

    private void Dismiss()
    {
        // Nobody is waiting for that answer any more.
        if (_circled && Busy) Stop();
        Close();
        if (_live) VoiceChanged?.Invoke(false);
        if (_listening && !Busy) VoiceChanged?.Invoke(false);
    }

    /// <summary>The button on the pill, and the one on the island.</summary>
    public void StopOrHush()
    {
        if (Busy) Stop();
        else VoiceChanged?.Invoke(false);
    }

    private void Stop()
    {
        // Nothing to celebrate.
        _failed = true;
        StopClicked?.Invoke();
    }

    public void SetStatus(AgentStatus status)
    {
        var was = _phase;
        (_phase, _status) = (status.Phase, status.Text);
        if (_phase == AgentPhase.TakenOver && was != _phase) _takenOverAt = SystemClock.UptimeMillis();
        _goodbye.RemoveCallbacksAndMessages(null);
        // The answer says well enough that it's done.
        _leaving = was != AgentPhase.Idle && !Busy && !_failed && !_listening && _shows != SheetShows.Answer;
        if (_leaving) _goodbye.PostDelayed(() => { _leaving = false; Refresh(); }, 1400);
        if (Busy && was == AgentPhase.Idle) _failed = false;
        if (Busy != (was != AgentPhase.Idle)) WaitForWords();
        // Stopped without an answer. Otherwise that follows right away.
        if (_live && !Busy && was != AgentPhase.Idle)
        {
            _sent = false;
            if (_noted || _heard) Caption("");
        }
        // It's about to do something on the screen, which has to be there for that.
        if (_phase == AgentPhase.Acting && _shows is SheetShows.Circle or SheetShows.Live)
        {
            (_shows, _circled) = (SheetShows.Nothing, false);
            // What it said about that shouldn't go along with the panel.
            if (_noted && _live) Sky.Say(_words);
            if (_noted || _heard) Caption("");
        }
        Refresh();
    }

    public void Fail(string message)
    {
        _failed = true;
        // In a conversation, it's said like an answer.
        if (_live) return;
        if (_shows == SheetShows.Circle) Note(message);
        else Sky.Warn(message);
    }

    /// <param name="aside">Whether to leave the panel closed, and show only the pill.</param>
    public void SetVoice(bool on, bool ready, bool aside = false)
    {
        // It's told so again each time the phone's speech recognition starts over, which it does every few seconds.
        var changed = _listening != on;
        (_listening, _ready) = (on, ready);
        if (changed) WaitForWords();
        if (!on) (_speaking, _muted) = (false, false);
        if (_live)
        {
            Refresh();
            return;
        }
        if (on && Busy && _shows == SheetShows.Compose) _shows = SheetShows.Nothing;
        else if (on && !Busy && !aside && _shows is SheetShows.Nothing or SheetShows.Compose && !(_shows == SheetShows.Nothing && Aside)) _shows = SheetShows.Listen;
        else if (!on && _shows == SheetShows.Listen) _shows = SheetShows.Nothing;
        Refresh();
    }

    public void SetHearing(bool on)
    {
        if (_speaking == on) return;
        _speaking = on;
        _sheet.SetSpeaking(on);
        Refresh();
    }

    public void SetLevel(double level)
    {
        if (_shows is SheetShows.Listen or SheetShows.Live) _sheet.SetLevel(level, heard: !_talking);
        else _pill.SetLevel(level);
    }

    /// <summary>What the person is heard saying.</summary>
    public void Echo(string text, bool finished)
    {
        if (_shows == SheetShows.Listen) _sheet.SetHeard(text);
        else if (_live && _shows == SheetShows.Live)
        {
            _sent = finished || Busy;
            if (PhoneSettings.Current.LiveShowsWords)
            {
                Caption(text, heard: true);
                // Once it's sent, it stays until there's an answer. Otherwise nothing may come of it.
                if (!finished) _read.PostDelayed(() => { Caption(""); Refresh(); }, SkyView.HeardTime);
            }
            // The last answer stays there to be read until there's something new to answer.
            else if (_sent) Caption("");
            Refresh();
        }
        else Sky.Echo(text, finished);
        WaitForWords();
    }

    /// <summary>Keeps what the AI last said, so that it's there when the panel is next opened.</summary>
    /// <param name="look">What to look up on the web to find out more, if anything.</param>
    public void Remember(string answer, string? look = null) => (_lastAnswer, _look) = (answer, look);

    public async Task<bool> ConfirmAsync(string question, CancellationToken ct)
    {
        // Anything said while it waits would count as a No, and nothing here shows that the microphone is on.
        // Live goes on after it, so that only gets muted.
        var hushed = _live && _listening && !_muted;
        if (hushed) MuteClicked?.Invoke();
        else if (_listening && !_live) VoiceChanged?.Invoke(false);
        if (Locked) SetAway(true);
        (_shows, _question, _circled) = (SheetShows.Question, question, false);
        Refresh();
        var answer = _answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var _ = ct.Register(() => answer.TrySetCanceled(ct));
        try { return await answer.Task; }
        finally
        {
            _answer = null;
            if (_shows == SheetShows.Question) _shows = _live ? SheetShows.Live : SheetShows.Nothing;
            Refresh();
            if (hushed && _live && _muted) MuteClicked?.Invoke();
        }
    }

    /// <summary>A microphone that nobody is talking to shouldn't stay on, and neither should the pill that says so.</summary>
    private void WaitForWords()
    {
        _quiet.RemoveCallbacksAndMessages(null);
        if (!_listening || Busy || _talking) return;
        // Only words count: speech recognition takes all kinds of sounds for someone starting to speak. But whoever is in
        // the middle of a sentence gets to finish it.
        void After(long wait, Action then)
        {
            if (wait > 0) _quiet.PostDelayed(() =>
            {
                if (_speaking) _quiet.PostDelayed(then, 5000);
                else then();
            }, wait);
        }
        if (_live && !_muted) After(_settings.LiveMuteSeconds * 1000L, () => Quieted?.Invoke());
        // Muted, there's no hurry, but the strip at the top would keep the phone's screen on.
        After(_live ? _settings.LiveEndsAfterMinutes * 60_000L : _muted ? Math.Max(60, _settings.MicrophoneSeconds) * 1000L : _settings.MicrophoneSeconds * 1000L, () => VoiceChanged?.Invoke(false));
    }

    // ----- showing it

    private void Refresh()
    {
        if (_removed) return;
        if (!WantsBehind) ForgetBehind();
        var open = Open && !_away;
        if (open)
        {
            if (!_circled) _sheet.Circle.Forget();
            _sheet.Show(_shows, _shows switch
            {
                SheetShows.Question => _question,
                SheetShows.Setup => "Choose which AI does the work, and then tell it what to do.",
                SheetShows.Compose when !Busy => _lastAnswer,
                SheetShows.Answer => _lastAnswer,
                SheetShows.Circle => _note,
                _ => "",
            }, Busy, _look);
            if (_shows == SheetShows.Listen)
            {
                if (_muted) _sheet.SetHeard("", "Muted");
                else if (!_ready) _sheet.SetHeard("", "Getting ready…");
                else if (!_speaking) _sheet.SetHeard("");
                _sheet.SetMicrophone(!_muted, _muted, _muted ? "Muted" : "Microphone on", _muted ? "I can't hear you." : _settings.ListensOnce ? "Until you've given me one task." : "It stays on while I work.");
            }
            else if (_shows == SheetShows.Live) ShowLive();
            var typing = _shows == SheetShows.Compose;
            // Back closes it only while it has the focus. A question leaves that with the app it's about.
            _sheetLayer.Flag(WindowManagerFlags.NotFocusable, _shows == SheetShows.Question);
            _sheetLayer.Flag(WindowManagerFlags.KeepScreenOn, Busy || _live);
            if (_sheetLayer.Come()) _sheet.Arrive();
            if (typing) OpenKeyboard();
            else CloseKeyboard();
        }
        else if (_away)
        {
            CloseKeyboard();
            // At once, because it could still be seen leaving when the screen comes back on.
            _sheetLayer.Drop();
        }
        else if (_sheetLayer.There)
        {
            CloseKeyboard();
            _sheetLayer.Go(_sheet.Leave);
            Left?.Invoke();
        }

        var going = !open && (Busy || _listening || _leaving) && !(_inApp && !_listening && _phase is (AgentPhase.Idle or AgentPhase.Thinking));
        var text = Busy ? _status : _leaving ? "Done" : _muted ? "Muted" : _ready ? "Listening" : "Getting ready";
        bool? microphone = _listening ? !_muted : null;
        // The island is told even while it has no room, because it may have some again before this is over.
        _island.Show(!going ? IslandPhase.Nothing : _phase switch
        {
            AgentPhase.Idle => _leaving ? IslandPhase.Done : IslandPhase.Listening,
            AgentPhase.Thinking => IslandPhase.Thinking,
            AgentPhase.TakenOver => IslandPhase.Paused,
            AgentPhase.YourTurn => IslandPhase.YourTurn,
            _ => IslandPhase.Acting,
            // The island has no sign of its own for it during a task.
        }, !going ? "" : (Busy && microphone == true ? "Mic on · " : "") + (Busy && _unrestricted ? "Unrestricted · " : "") + text, going && _speaking);
        if (going && _island.HasRoom) _watchLayer.Come();
        else _watchLayer.Drop();

        if (going && !_island.HasRoom)
        {
            _pill.Show(_leaving && !Busy ? null : _phase, text, microphone, _speaking);
            if (!_dragging) PlacePill();
            if (_pillLayer.Come())
            {
                var view = _pill.View;
                view.Forget();
                view.Put(Moves.Y, -_context.Dp(52));
                view.Put(Moves.Alpha, 0);
                view.Put(Moves.Scale, 0.6f);
                view.Go(Moves.Y, 0, 340, 0.68f);
                view.Go(Moves.Alpha, 1, 500, 1);
                view.Go(Moves.Scale, 1, 340, 0.66f);
            }
        }
        else if (_pillLayer.There)
        {
            _pillLayer.Go(done =>
            {
                _pill.View.Go(Moves.Y, -_context.Dp(40), 700, 1);
                _pill.View.Go(Moves.Scale, 0.7f, 700, 1);
                _pill.View.Go(Moves.Alpha, 0, 900, 1, done: done);
            });
        }

        // The agent holds still while it's being written to.
        var composing = _shows == SheetShows.Compose && Busy;
        if (composing != _composing) ComposingChanged?.Invoke(_composing = composing);
        if (!_carryOn || open) return;
        _carryOn = false;
        if (_phase == AgentPhase.TakenOver) ResumeClicked?.Invoke();
    }

    private (Rect Screen, Insets Kept) Area()
    {
        var metrics = _windows.CurrentWindowMetrics;
        return (metrics.Bounds, metrics.WindowInsets.GetInsetsIgnoringVisibility(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout()));
    }

    /// <summary>Puts the pill where the person left it, or below the status bar.</summary>
    public void PlacePill()
    {
        var (screen, kept) = Area();
        var room = _pill.View.Room;
        double top = kept.Top + _context.Dp(5), bottom = screen.Height() - kept.Bottom - _context.Dp(56);
        _pillLayer.Place.Y = (int)Math.Clamp(screen.Height() * _settings.PillHeight, top, Math.Max(top, bottom)) - room;
        _pillLayer.Update();
    }

    private InputMethodManager? Keyboard => (InputMethodManager?)_context.GetSystemService(Context.InputMethodService);

    private void OpenKeyboard(int tries = 0)
    {
        var (input, typing) = (_sheet.Input, _typing);
        input.RequestFocus();
        // The window has to have become focusable first, which takes a moment.
        _main.PostDelayed(() =>
        {
            // It may have been closed again by then, such as to draw.
            if (_shows is not (SheetShows.Compose or SheetShows.Circle) || tries > 8 || typing != _typing) return;
            if (!input.HasWindowFocus || Keyboard?.ShowSoftInput(input, ShowFlags.Implicit) != true) OpenKeyboard(tries + 1);
        }, tries == 0 ? 40 : 70);
    }

    private void CloseKeyboard()
    {
        _typing++;
        // What was typed in may be gone from the panel already, and the focus with it.
        if (!_sheet.Input.HasFocus && _sheet.RootWindowInsets?.IsVisible(WindowInsets.Type.Ime()) != true) return;
        Keyboard?.HideSoftInputFromWindow(_sheet.WindowToken, HideSoftInputFlags.None);
        _sheet.Input.ClearFocus();
    }

    /// <summary>One of the windows that can be touched.</summary>
    private sealed class Layer(Overlay overlay, View view, WindowManagerLayoutParams place)
    {
        private Rectangle _covered;
        private long _coveredUntil;
        private int _visit;
        private bool _attached;

        public WindowManagerLayoutParams Place => place;
        /// <summary>It's off the screen, after any way it had of leaving.</summary>
        public event Action? Gone;
        /// <summary>Whether it's on the screen and staying there.</summary>
        public bool There { get; private set; }
        /// <summary>Whether it's on the screen, if only until it has left.</summary>
        public bool Seen => _attached;

        /// <summary>Puts it on the screen, and says whether it wasn't there yet.</summary>
        public bool Come()
        {
            if (There)
            {
                Update();
                return false;
            }
            (There, _visit) = (true, _visit + 1);
            Flag(WindowManagerFlags.NotTouchable, overlay._letsThrough);
            if (_attached) Update();
            else
            {
                _attached = true;
                overlay._windows.AddView(view, place);
            }
            return true;
        }

        /// <summary>Lets it leave in its own way. From now on it no longer catches touches.</summary>
        public void Go(Action<Action> leave)
        {
            Covers();
            There = false;
            Flag(WindowManagerFlags.NotTouchable, true);
            Flag(WindowManagerFlags.NotFocusable, true);
            Update();
            var visit = _visit;
            void Finish() { if (visit == _visit && !There) Drop(); }
            leave(() => overlay._main.Post(Finish));
            // Whatever becomes of the animation, it mustn't stay.
            overlay._main.PostDelayed(Finish, 2 * Motion.Out);
        }

        public void Drop()
        {
            There = false;
            if (!_attached) return;
            _attached = false;
            view.Animate()!.Cancel();
            view.Halt();
            overlay._windows.RemoveView(view);
            Gone?.Invoke();
        }

        public void Flag(WindowManagerFlags flag, bool on)
        {
            if (on) place.Flags |= flag;
            else place.Flags &= ~flag;
        }

        public void Update()
        {
            if (_attached) overlay._windows.UpdateViewLayout(view, place);
        }

        /// <summary>The part of the screen where it catches touches, or did until a moment ago: the phone takes a while to catch up.</summary>
        public Rectangle Covers()
        {
            var now = SystemClock.UptimeMillis();
            if (There)
            {
                var at = new int[2];
                view.GetLocationOnScreen(at);
                // Where it's heading, rather than where it is on its way there.
                var covers = new Rectangle(at[0], at[1] - (int)view.TranslationY, view.Width, view.Height);
                _covered = now < _coveredUntil ? Rectangle.Union(_covered, covers) : covers;
                _coveredUntil = now + 700;
            }
            return now < _coveredUntil ? _covered : Rectangle.Empty;
        }
    }

    // ----- getting out of the way. These are called from other threads.

    private Task OnMainAsync(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _main.Post(() =>
        {
            try { action(); done.TrySetResult(); }
            catch (Exception e) { done.TrySetException(e); }
        });
        return done.Task;
    }

    /// <summary>Waits for a change to be drawn and to reach the screen, however busy the phone is.</summary>
    /// <param name="also">Something else that has to be done by then.</param>
    private async Task DrawnAsync(Task? also = null)
    {
        for (var i = 0; i < 2; i++)
        {
            var frame = new Frame();
            await OnMainAsync(() => Choreographer.Instance!.PostFrameCallback(frame));
            // There are no frames while the screen is off.
            await Task.WhenAny(frame.Task, Task.Delay(250));
        }
        if (also is not null) await also;
        await Task.Delay(45);
    }

    private sealed class Frame : Java.Lang.Object, Choreographer.IFrameCallback
    {
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Task => _done.Task;
        public void DoFrame(long frameTimeNanos) => _done.TrySetResult();
    }

    private IEnumerable<View> Views => [Sky, _pill.View, _sheet];

    /// <summary>In a conversation the panel stays up, and would blink with every message.</summary>
    public bool Stays => _live && _shows == SheetShows.Live;

    public async Task LiftAsync()
    {
        await OnMainAsync(() =>
        {
            _lifted++;
            // Not with Alpha, which the views are using to come and go.
            foreach (var view in Views) view.TransitionAlpha = 0;
        });
        await DrawnAsync(_island.LiftAsync(true));
    }

    public void Drop() => _main.Post(() =>
    {
        if (_lifted == 0 || --_lifted > 0) return;
        foreach (var view in Views) view.TransitionAlpha = 1;
        _ = _island.LiftAsync(false);
    });

    public async Task<IWay> MakeWayAsync(Rectangle area)
    {
        var slack = _context.Dp(12);
        var inTheWay = false;
        await OnMainAsync(() =>
        {
            inTheWay = new[] { _pillLayer, _sheetLayer }.Any(layer => layer.Covers() is { IsEmpty: false } covers && Rectangle.Inflate(covers, slack, slack).IntersectsWith(area));
            if (inTheWay) LetThrough(true);
        });
        var island = _island.MakeWayAsync(area);
        if (inTheWay) await DrawnAsync(island);
        // It does the same, and says whether it had to.
        else if (await island) await Task.Delay(45);
        return new Way(this, await island);
    }

    private void LetThrough(bool on)
    {
        if (_letsThrough == on) return;
        _letsThrough = on;
        foreach (var layer in new[] { _pillLayer, _sheetLayer }.Where(l => l.There))
        {
            layer.Flag(WindowManagerFlags.NotTouchable, on);
            layer.Update();
        }
    }

    /// <param name="pastIsland">Whether the island was there.</param>
    private sealed class Way(Overlay overlay, bool pastIsland) : IWay
    {
        private int _caught = overlay._island.Caught;

        public async Task<bool> CaughtAsync(int touches)
        {
            if (!pastIsland) return false;
            // It takes a moment to say so.
            await Task.Delay(60);
            var before = _caught;
            _caught = overlay._island.Caught;
            return _caught - before >= touches;
        }

        public void Dispose()
        {
            overlay._main.Post(() => overlay.LetThrough(false));
            _ = overlay._island.MakeWayAsync(null);
        }
    }

    /// <summary>Tells a tap on the pill from dragging it up or down.</summary>
    private sealed class Dragger(Overlay overlay) : Java.Lang.Object, View.IOnTouchListener
    {
        private float _y;
        private int _fromY;

        public bool OnTouch(View? view, MotionEvent? e)
        {
            // The agent's own touch, on its way to the app underneath, isn't meant for this.
            if (view is null || e is null || overlay._letsThrough) return true;
            var layer = overlay._pillLayer;
            switch (e.Action)
            {
                case MotionEventActions.Down:
                    (_y, _fromY, overlay._dragging) = (e.RawY, layer.Place.Y, false);
                    overlay._pill.View.Go(Moves.Scale, 0.94f, 900, 0.9f);
                    break;

                case MotionEventActions.Move when overlay._dragging || Math.Abs(e.RawY - _y) > ViewConfiguration.Get(overlay._context)!.ScaledTouchSlop * 1.5:
                    overlay._dragging = true;
                    layer.Place.Y = _fromY + (int)(e.RawY - _y);
                    layer.Update();
                    break;

                case MotionEventActions.Up or MotionEventActions.Cancel:
                    overlay._pill.View.Go(Moves.Scale, 1, 420, 0.5f);
                    if (overlay._dragging)
                    {
                        overlay._dragging = false;
                        overlay._settings.PillHeight = Math.Clamp((layer.Place.Y + overlay._pill.View.Room) / (double)overlay.Area().Screen.Height(), 0, 1);
                        overlay._settings.Save();
                        overlay.PlacePill();
                    }
                    else if (e.Action == MotionEventActions.Up) view.PerformClick();
                    break;
            }
            return true;
        }
    }
}
