using Android.AccessibilityServices;
using Android.App;
using Android.Content;
using Android.Content.Res;
using Android.OS;
using Android.Views.Accessibility;
using Cloudive.Agent;
using Cloudive.Native;
using Cloudive.Phone;
using Cloudive.UI;

namespace Cloudive;

/// <summary>
/// Cloudive while it's turned on in Accessibility settings. Android starts this, keeps it running, and lets it see and
/// touch the screen. It ties the agent to the panel, the captions and the microphone, as App does on Windows.
/// </summary>
[Service(Name = "app.cloudive.android.CloudiveService", Label = "Cloudive", Exported = true, Permission = Android.Manifest.Permission.BindAccessibilityService)]
[IntentFilter(["android.accessibilityservice.AccessibilityService"])]
[MetaData("android.accessibilityservice", Resource = "@xml/cloudive_service")]
public sealed class CloudiveService : AccessibilityService, IAgentUi
{
    /// <summary>The running service, or null while it's turned off.</summary>
    public static CloudiveService? Current { get; private set; }

    private readonly Handler _main = new(Looper.MainLooper!);
    private readonly AgentOptions _options = new();
    private PhoneSettings _settings = null!;
    private PhoneDesktop _desktop = null!;
    private AgentSession _session = null!;
    private Overlay _overlay = null!;
    private PhoneListener _voice = null!;
    private IslandLink _island = null!;
    private Summoner? _summoner;
    private Watcher? _watcher;
    private string _lastAnswer = "";
    private bool _rebuild;
    /// <summary>When a finger last came down on the island, and when one last got in the way of the agent's own touch.</summary>
    private long _islandTouched = -Together, _interrupted = -Together;
    /// <summary>How far apart two reports of the same touch can be.</summary>
    private const long Together = 400;
    private (UiMode, int, float) _style;

    protected override void OnServiceConnected()
    {
        base.OnServiceConnected();
        // Android can connect it again without having let go of it.
        if (Current is not null) TearDown();
        _settings = PhoneSettings.Current;
        _island = new IslandLink(this);
        BuildOverlay();
        _desktop = new PhoneDesktop(this, new Curtain(this), () => _settings.Provider.MaxImageEdge);
        _session = new AgentSession(_desktop, this, _options, () =>
            _settings.Provider.NewConversation(PhoneSettings.GetKey(_settings.Provider), _settings.CustomInstructions, _settings.Speed));
        _desktop.ActingAt += at => _main.Post(() => _overlay.Sky.Flash(at));
        _desktop.Interrupted += () =>
        {
            _session.OnUserActivity(UserActivity.Click);
            _main.Post(() => { _interrupted = SystemClock.UptimeMillis(); CarryOnIfIsland(); });
        };

        _voice = new PhoneListener(this);
        _voice.Heard += text => { _overlay.Echo(text, finished: true); Submit(text); };
        _voice.Hearing += text => _overlay.Echo(text, finished: false);
        _voice.StopHeard += () => { _overlay.Sky.ClearCaption(); _session.Stop(); };
        _voice.Ready += () => _overlay.SetVoice(true, ready: true);
        _voice.SpeakingChanged += on => _overlay.SetHearing(on);
        _voice.Level += level => _overlay.SetLevel(level);
        _voice.Failed += message => { _overlay.SetVoice(false, false); _overlay.Sky.Warn(message); };

        _style = StyleOf(Resources!.Configuration!);
        ApplySettings();
        AccessibilityButtonController.RegisterAccessibilityButtonCallback(_summoner = new Summoner(this));
        var screen = new IntentFilter(Intent.ActionScreenOff);
        screen.AddAction(Intent.ActionScreenOn);
        screen.AddAction(Intent.ActionUserPresent);
        RegisterReceiver(_watcher = new Watcher(this), screen);
        Current = this;

        _island.Touched += () => { _islandTouched = SystemClock.UptimeMillis(); CarryOnIfIsland(); };
        _island.StopClicked += () => _overlay.StopOrHush();
        _island.ResumeClicked += () => _session.Resume();
        _island.AskClicked += () => { if (!_overlay.Open && !Locked) Summon(); };
        _island.ListenClicked += () => { if (!_overlay.Open && !Locked) SetVoice(true, aside: _island.HasRoom); };
        _island.Open();
    }

    private bool IslandTouched => SystemClock.UptimeMillis() - _islandTouched < Together;

    /// <summary>A finger on the island is there to look or to press something. It drops the agent's touch, but isn't taking over.</summary>
    private void CarryOnIfIsland()
    {
        if (!IslandTouched || SystemClock.UptimeMillis() - _interrupted >= Together) return;
        _interrupted = -Together;
        // Once what it was doing has come to an end.
        _main.PostDelayed(() => { if (Current is not null && !_overlay.Open) _session.Resume(); }, 300);
    }

    private void TouchedOutside(bool finger)
    {
        if (!finger && _desktop.Touching) return;
        if (!_island.HasRoom) _session.OnUserActivity(UserActivity.Click);
        // It may have been the island that was touched, which takes a moment to say so.
        else _main.PostDelayed(() => { if (Current is not null && !IslandTouched) _session.OnUserActivity(UserActivity.Click); }, 90);
    }

    private void BuildOverlay()
    {
        _overlay = new Overlay(this, _settings, _island, _options.ShowMe);
        _overlay.Submitted += text => { _overlay.Sky.ClearCaption(); Submit(text); };
        _overlay.StopClicked += () => _session.Stop();
        _overlay.ResumeClicked += () => _session.Resume();
        _overlay.SettingsClicked += () => OpenSettings();
        _overlay.NewTaskClicked += NewTask;
        _overlay.ShowMeChanged += on => _options.ShowMe = on;
        _overlay.ComposingChanged += on => _session?.SetComposing(on);
        _overlay.VoiceChanged += on => SetVoice(on);
        _overlay.TouchedOutside += TouchedOutside;
    }

    private void Submit(string text)
    {
        if (!_settings.Ready)
        {
            _overlay.ShowSetup();
            return;
        }
        _overlay.Close();
        _island.Connect();
        _ = _session.SubmitAsync(text);
    }

    private void Remember(string answer) => _overlay.Remember(_lastAnswer = answer);

    private void NewTask()
    {
        _session.Reset();
        Remember("");
        _overlay.Sky.ClearCaption();
    }

    /// <param name="aside">Whether to listen without opening the panel.</param>
    private void SetVoice(bool on, bool aside = false)
    {
        if (!on)
        {
            _voice.Stop();
            _overlay.SetVoice(false, false);
        }
        else if (!_settings.Ready) _overlay.ShowSetup();
        else if (!PhoneListener.Allowed(this))
        {
            _overlay.Close();
            OpenSettings(askForMicrophone: true);
        }
        else
        {
            _overlay.SetVoice(true, ready: false, aside);
            _voice.Start();
        }
    }

    private void OpenSettings(bool askForMicrophone = false) => StartActivity(new Intent(this, typeof(SettingsActivity))
        .AddFlags(ActivityFlags.NewTask).PutExtra(SettingsActivity.AskForMicrophone, askForMicrophone));

    /// <summary>Called by the settings screen once the microphone may be used.</summary>
    internal void StartListening() => SetVoice(true);

    private bool Locked => GetSystemService(KeyguardService) is KeyguardManager { IsKeyguardLocked: true };

    /// <summary>What the accessibility shortcut and holding the power button do: opens the panel, or closes it.</summary>
    internal void Summon()
    {
        _island.Connect();
        if (_overlay.Summon(_settings.Ready) && _settings.OpensListening && !_session.Running) SetVoice(true);
    }

    /// <summary>Called when settings have been saved.</summary>
    internal void OnSettingsSaved()
    {
        // A conversation belongs to the model it started with.
        _session.Reset();
        Remember("");
        _overlay.Close();
        ApplySettings();
    }

    private void ApplySettings()
    {
        _options.Speed = _settings.Speed;
        _options.Guard = new RiskGuard(_settings.AskBefore.Split(','));
        _options.ResumeAfter = _settings.ResumeAfterSeconds > 0 ? TimeSpan.FromSeconds(_settings.ResumeAfterSeconds) : null;
    }

    public override void OnAccessibilityEvent(AccessibilityEvent? e)
    {
        if (e?.PackageName != PackageName) _desktop?.OnChange();
    }

    public override void OnInterrupt() { }

    public override void OnConfigurationChanged(Configuration? newConfig)
    {
        base.OnConfigurationChanged(newConfig!);
        if (Current is null) return;
        _overlay.PlacePill();
        // Every color changes from day to night, and every size with the size of text. During a task that can wait.
        if (StyleOf(newConfig!) is var style && style == _style) return;
        (_style, _rebuild) = (style, true);
        Rebuild();
    }

    private static (UiMode, int, float) StyleOf(Configuration look) => (look.UiMode & UiMode.NightMask, look.DensityDpi, look.FontScale);

    private void Rebuild()
    {
        if (!_rebuild || Current is null) return;
        if (_session.Running || _overlay.Open || _overlay.Sky.Talking)
        {
            _main.PostDelayed(Rebuild, 2000);
            return;
        }
        _rebuild = false;
        var answer = _lastAnswer;
        _overlay.Remove();
        BuildOverlay();
        _overlay.Remember(answer);
        if (_voice.Active) _overlay.SetVoice(true, ready: true, aside: true);
    }

    public override bool OnUnbind(Intent? intent)
    {
        TearDown();
        return base.OnUnbind(intent);
    }

    private void TearDown()
    {
        if (Current is null) return;
        Current = null;
        _session.Reset();
        _voice.Stop();
        _overlay.Remove();
        _island.Dispose();
        if (_watcher is not null) UnregisterReceiver(_watcher);
        _watcher = null;
        if (_summoner is not null) AccessibilityButtonController.UnregisterAccessibilityButtonCallback(_summoner);
    }

    void IAgentUi.Status(AgentStatus status) => _main.Post(() =>
    {
        _overlay.SetStatus(status);
        _overlay.Sky.SetGlow(status.Phase is AgentPhase.Thinking or AgentPhase.Acting && !_options.ShowMe);
    });
    void IAgentUi.Say(string text) => _main.Post(() => { Remember(text); _overlay.Sky.Say(text); });
    void IAgentUi.Answer(string text) => _main.Post(() =>
    {
        Remember(text);
        // The person can get another message in just before this.
        if (_session.Running) _overlay.Sky.Say(text);
        else _overlay.ShowAnswer();
    });
    void IAgentUi.Fail(string message)
    {
        Android.Util.Log.Warn("Cloudive", message);
        _main.Post(() => _overlay.Fail(message));
    }
    void IAgentUi.Point(Px screenPosition, string label) => _main.Post(() => _overlay.Sky.Pin(screenPosition, label));
    void IAgentUi.ClearPointer() => _main.Post(() => _overlay.Sky.ClearMark());

    Task<bool> IAgentUi.ConfirmAsync(string question, CancellationToken ct)
    {
        var asked = new TaskCompletionSource<Task<bool>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _main.Post(() => asked.TrySetResult(_overlay.ConfirmAsync(question, ct)));
        return asked.Task.Unwrap();
    }

    /// <summary>The overlay is replaced when the colors change, but the desktop needs one that stays.</summary>
    private sealed class Curtain(CloudiveService service) : ICurtain
    {
        public Task LiftAsync() => service._overlay.LiftAsync();
        public void Drop() => service._overlay.Drop();
        public Task<IWay> MakeWayAsync(System.Drawing.Rectangle area) => service._overlay.MakeWayAsync(area);
    }

    /// <summary>Android's accessibility shortcut: both volume keys, a swipe with two fingers, or a button, whichever the person ticked. Android counts Cloudive as turned on while one of them is.</summary>
    private sealed class Summoner(CloudiveService service) : AccessibilityButtonController.AccessibilityButtonCallback
    {
        public override void OnClicked(AccessibilityButtonController? controller)
        {
            // On a locked phone, that could be anybody. Only holding the power button can ask for it to be unlocked first.
            if (!service.Locked) service.Summon();
        }
    }

    /// <summary>Notices the phone being locked and unlocked. Waking the screen is enough on a phone that doesn't lock, or hasn't yet.</summary>
    private sealed class Watcher(CloudiveService service) : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent)
        {
            if (Current == service) service._overlay.SetAway(intent?.Action == Intent.ActionScreenOff || service.Locked);
        }
    }
}
