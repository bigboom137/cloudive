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
/// touch the screen. It ties the agent to the bar, the captions and the microphone, as App does on Windows.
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
    private Summoner? _summoner;
    private bool _rebuild;

    protected override void OnServiceConnected()
    {
        base.OnServiceConnected();
        // Android can connect it again without having let go of it.
        if (Current is not null) TearDown();
        _settings = PhoneSettings.Current;
        BuildOverlay();
        _desktop = new PhoneDesktop(this, new Curtain(this), () => _settings.Provider.MaxImageEdge);
        _session = new AgentSession(_desktop, this, _options, () =>
            _settings.Provider.NewConversation(PhoneSettings.GetKey(_settings.Provider), _settings.CustomInstructions, _settings.Speed));
        _desktop.ActingAt += at => _main.Post(() => _overlay.Sky.Flash(at));
        _desktop.Interrupted += () => _session.OnUserActivity(UserActivity.Click);

        _voice = new PhoneListener(this);
        _voice.Heard += text => { _overlay.Sky.Echo(text, finished: true); Submit(text); };
        _voice.Hearing += text => _overlay.Sky.Echo(text, finished: false);
        _voice.StopHeard += () => { _overlay.Sky.ClearCaption(); _session.Stop(); };
        _voice.Ready += () => _overlay.Bar.SetVoice(true, ready: true);
        _voice.SpeakingChanged += on => _overlay.Bar.SetHearing(on);
        _voice.Level += level => _overlay.Bar.SetLevel(level);
        _voice.Failed += message => { _overlay.Bar.SetVoice(false, false); _overlay.Sky.Warn(message); };

        ApplySettings();
        AccessibilityButtonController.RegisterAccessibilityButtonCallback(_summoner = new Summoner(this));
        Current = this;
        if (!_settings.BarHidden) ShowBar();
    }

    private void BuildOverlay()
    {
        _overlay = new Overlay(this, _settings);
        var bar = _overlay.Bar;
        bar.Submitted += text => { _overlay.Sky.ClearCaption(); Submit(text); };
        bar.StopClicked += () => _session.Stop();
        bar.ResumeClicked += () => _session.Resume();
        bar.SettingsClicked += () => OpenSettings();
        bar.NewTaskClicked += NewTask;
        bar.HideClicked += () => HideBar();
        bar.ShowMeChanged += on => _options.ShowMe = on;
        bar.ComposingChanged += on => _session?.SetComposing(on);
        bar.VoiceChanged += SetVoice;
        _overlay.Held += () => SetVoice(!_voice.Active);
        _overlay.TouchedOutside += () =>
        {
            // While the bar has the keyboard, those are the person typing to the agent.
            if (!_desktop.Touching && !bar.Typing) _session.OnUserActivity(UserActivity.Click);
        };
    }

    private void Submit(string text)
    {
        if (!_settings.Ready)
        {
            _overlay.Bar.ShowSetup();
            return;
        }
        _overlay.Bar.CloseCard();
        _ = _session.SubmitAsync(text);
    }

    private void NewTask()
    {
        _session.Reset();
        _overlay.Bar.Remember("");
        _overlay.Sky.ClearCaption();
    }

    private void SetVoice(bool on)
    {
        if (!on)
        {
            _voice.Stop();
            _overlay.Bar.SetVoice(false, false);
        }
        else if (!_settings.Ready) _overlay.Bar.ShowSetup();
        else if (!PhoneListener.Allowed(this)) OpenSettings(askForMicrophone: true);
        else
        {
            _overlay.Bar.SetVoice(true, ready: false);
            _voice.Start();
        }
    }

    private void OpenSettings(bool askForMicrophone = false) => StartActivity(new Intent(this, typeof(SettingsActivity))
        .AddFlags(ActivityFlags.NewTask).PutExtra(SettingsActivity.AskForMicrophone, askForMicrophone));

    /// <summary>Called by the settings screen once the microphone may be used.</summary>
    internal void StartListening() => SetVoice(true);

    internal void ShowBar()
    {
        _overlay.Show();
        Remember(hidden: false);
    }

    /// <summary>Puts the bar away, and stops listening: a microphone that's on has to be in plain sight.</summary>
    private void HideBar()
    {
        SetVoice(false);
        _overlay.Hide();
        _overlay.Sky.Say("To bring Cloudive back, open its app.");
        Remember(hidden: true);
    }

    private void Remember(bool hidden)
    {
        if (_settings.BarHidden == hidden) return;
        _settings.BarHidden = hidden;
        _settings.Save();
    }

    /// <summary>Called when settings have been saved.</summary>
    internal void OnSettingsSaved()
    {
        // A conversation belongs to the model it started with.
        _session.Reset();
        _overlay.Bar.Remember("");
        _overlay.Bar.CloseCard();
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
        _overlay.Place();
        // Day or night may have changed, and with it every color. During a task that can wait.
        _rebuild = true;
        if (!_session.Running) Rebuild();
    }

    private void Rebuild()
    {
        if (!_rebuild || _overlay.Bar.Typing) return;
        _rebuild = false;
        var shown = _overlay.Shown;
        _overlay.Remove();
        BuildOverlay();
        if (shown) _overlay.Show();
        if (_voice.Active) _overlay.Bar.SetVoice(true, ready: true);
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
        if (_summoner is not null) AccessibilityButtonController.UnregisterAccessibilityButtonCallback(_summoner);
    }

    void IAgentUi.Status(AgentStatus status) => _main.Post(() =>
    {
        _overlay.Bar.SetStatus(status);
        _overlay.Sky.SetGlow(status.Phase is AgentPhase.Thinking or AgentPhase.Acting && !_options.ShowMe);
        if (status.Phase == AgentPhase.Idle) Rebuild();
    });
    void IAgentUi.Say(string text) => _main.Post(() => { _overlay.Bar.Remember(text); _overlay.Sky.Say(text); });
    void IAgentUi.Fail(string message) => _main.Post(() => _overlay.Sky.Warn(message));
    void IAgentUi.Point(Px screenPosition, string label) => _main.Post(() => _overlay.Sky.Pin(screenPosition, label));
    void IAgentUi.ClearPointer() => _main.Post(() => _overlay.Sky.ClearMark());

    Task<bool> IAgentUi.ConfirmAsync(string question, CancellationToken ct)
    {
        var asked = new TaskCompletionSource<Task<bool>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _main.Post(() => asked.TrySetResult(_overlay.Bar.ConfirmAsync(question, ct)));
        return asked.Task.Unwrap();
    }

    /// <summary>The overlay is replaced when the colors change, but the desktop needs one that stays.</summary>
    private sealed class Curtain(CloudiveService service) : ICurtain
    {
        public Task LiftAsync() => service._overlay.LiftAsync();
        public void Drop() => service._overlay.Drop();
        public Task<IDisposable> MakeWayAsync(System.Drawing.Rectangle area) => service._overlay.MakeWayAsync(area);
    }

    /// <summary>Android's accessibility button or shortcut, for those who have it turned on. It opens the bar to type in.</summary>
    private sealed class Summoner(CloudiveService service) : AccessibilityButtonController.AccessibilityButtonCallback
    {
        public override void OnClicked(AccessibilityButtonController? controller)
        {
            service.ShowBar();
            service._overlay.Bar.SetTyping(true);
        }
    }
}
