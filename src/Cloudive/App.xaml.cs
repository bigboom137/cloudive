using System.Windows;
using Cloudive.Agent;
using Cloudive.Native;
using Cloudive.UI;
using Cloudive.Voice;

namespace Cloudive;

public partial class App : Application, IAgentUi
{
    private static readonly string[] StopWords = ["stop", "stop it", "cancel", "never mind", "nevermind"];

    private Mutex? _single;
    private EventWaitHandle? _summon;
    private AppSettings _settings = null!;
    private AgentOptions _options = null!;
    private AgentSession _session = null!;
    private BarWindow _bar = null!;
    private PointerWindow _pointer = null!;
    private EdgeGlow _glow = null!;
    private IDesktop _desktop = null!;
    private SettingsWindow? _settingsWindow;
    private ForegroundTracker _foreground = null!;
    private UserInputMonitor _monitor = null!;
    private VoiceListener _voice = null!;
    private HotKey _hotKey = null!;
    private System.Windows.Forms.NotifyIcon _tray = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _single = new Mutex(true, "Cloudive.SingleInstance", out var first);
        _summon = new EventWaitHandle(false, EventResetMode.AutoReset, "Cloudive.Summon");
        if (!first)
        {
            // Opened again while already running, so bring up the bar that's there.
            Win32.AllowSetForegroundWindow(-1);
            _summon.Set();
            Shutdown();
            return;
        }

        _settings = AppSettings.Load();
        _options = new AgentOptions();
        _foreground = new ForegroundTracker();
        _monitor = new UserInputMonitor();
        _voice = new VoiceListener();
        _hotKey = new HotKey();
        _bar = new BarWindow(_settings);
        _pointer = new PointerWindow();
        _glow = new EdgeGlow();
        // In case an earlier run was ended by force while it had the mouse.
        BlueCursor.Restore();
        AppDomain.CurrentDomain.UnhandledException += (_, _) => BlueCursor.Restore();
        SessionEnding += (_, _) => BlueCursor.Restore();

        var desktop = new WindowsDesktop(new InputSender(), _foreground, () => _settings.Provider.MaxImageEdge) { SetClickThrough = _bar.SetClickThrough };
        desktop.ActingAt += at => Dispatcher.InvokeAsync(() => _pointer.Flash(at));
        _desktop = desktop;
        _session = new AgentSession(desktop, this, _options, () =>
            _settings.Provider.NewConversation(AppSettings.GetKey(_settings.Provider), _settings.CustomInstructions, _settings.Speed));

        _monitor.Activity += _session.OnUserActivity;
        _monitor.StopRequested += _session.Stop;

        _bar.Submitted += Submit;
        _bar.StopClicked += _session.Stop;
        _bar.ResumeClicked += Resume;
        _bar.SettingsClicked += OpenSettings;
        _bar.NewTaskClicked += NewTask;
        _bar.HideClicked += _bar.Dismiss;
        _bar.QuitClicked += Shutdown;
        _bar.ShowMeChanged += on => _options.ShowMe = on;
        _bar.ComposingChanged += _session.SetComposing;
        _bar.VoiceChanged += ToggleVoice;

        _voice.Heard += text => Dispatcher.InvokeAsync(() => OnHeard(text));
        _voice.SpeakingChanged += on => Dispatcher.InvokeAsync(() => _bar.SetHearing(on));
        _voice.Failed += message => Dispatcher.InvokeAsync(() =>
        {
            _bar.SetVoice(false);
            _bar.SetHearing(false);
            _bar.ShowReply(message, isError: true);
        });

        _hotKey.Pressed += _bar.Toggle;

        _tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(GetResourceStream(new Uri("pack://application:,,,/Cloudive;component/Assets/cloudive.ico")).Stream, System.Windows.Forms.SystemInformation.SmallIconSize),
            Text = "Cloudive",
            Visible = true,
            ContextMenuStrip = new System.Windows.Forms.ContextMenuStrip(),
        };
        _tray.ContextMenuStrip.Items.Add("Open", null, (_, _) => _bar.Summon());
        _tray.ContextMenuStrip.Items.Add("Settings", null, (_, _) => OpenSettings());
        _tray.ContextMenuStrip.Items.Add("Quit", null, (_, _) => Shutdown());
        _tray.MouseClick += (_, args) => { if (args.Button == System.Windows.Forms.MouseButtons.Left) _bar.Summon(); };

        _bar.Summon();
        ThreadPool.RegisterWaitForSingleObject(_summon, (_, _) => Dispatcher.InvokeAsync(_bar.Summon), null, Timeout.Infinite, executeOnlyOnce: false);
        ApplySettings();
        if (!_settings.Ready) _bar.ShowSetup();
    }

    private void ApplySettings()
    {
        _options.Speed = _settings.Speed;
        _options.Guard = new RiskGuard(_settings.AskBefore.Split(','));
        _options.ResumeAfter = _settings.ResumeAfterSeconds > 0 ? TimeSpan.FromSeconds(_settings.ResumeAfterSeconds) : null;
        if (!_hotKey.Set(_settings.Shortcut))
            _bar.ShowReply($"Another app is using {_settings.Shortcut}. Choose a different shortcut in Settings.", isError: true);
    }

    private void Submit(string text)
    {
        if (!_settings.Ready)
        {
            _bar.ShowSetup();
            return;
        }
        _bar.SetAsked(text);
        // The app being worked on needs the keyboard back before the first screenshot.
        _foreground.Restore();
        _ = _session.SubmitAsync(text);
    }

    private void Resume()
    {
        _foreground.Restore();
        _bar.SetStatus(new AgentStatus(AgentPhase.Thinking, "Carrying on"));
        _session.Resume();
    }

    /// <summary>Shows whose hands are on the mouse: blue pointer and glowing screen for the agent, neither for the person.</summary>
    private void ShowControl(bool agent)
    {
        if (!agent)
        {
            _glow.Hide();
            BlueCursor.Restore();
            return;
        }
        _glow.Show(_desktop.View.Bounds, _bar.Handle);
        BlueCursor.Apply(System.Windows.Media.VisualTreeHelper.GetDpi(_bar).DpiScaleX);
    }

    private void NewTask()
    {
        _session.Reset();
        _bar.ClearCard();
    }

    private void OnHeard(string text)
    {
        if (StopWords.Contains(text.Trim().TrimEnd('.', '!', ',').ToLowerInvariant())) _session.Stop();
        else Submit(text);
    }

    private async void ToggleVoice(bool on)
    {
        if (!on)
        {
            _voice.Stop();
            _bar.SetVoice(false);
            _bar.SetHearing(false);
            return;
        }
        if (!VoiceListener.ModelInstalled) _bar.ShowReply("Downloading speech recognition (about 60 MB). This happens once.");
        var downloading = !VoiceListener.ModelInstalled;
        _bar.SetVoice(true);
        await _voice.StartAsync();
        if (!_voice.Active) return;
        if (downloading) _bar.ShowReply("Ready. Go ahead and talk.");
        _bar.SetHearing(false);
    }

    private void OpenSettings()
    {
        if (_settingsWindow is not null)
        {
            _settingsWindow.Activate();
            return;
        }
        _settingsWindow = new SettingsWindow(_settings);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Saved += () =>
        {
            // A conversation belongs to the model it started with.
            _session.Reset();
            _bar.ClearCard();
            ApplySettings();
        };
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _session?.Reset();
        if (_glow is not null) BlueCursor.Restore();
        _voice?.Dispose();
        _monitor?.Dispose();
        _foreground?.Dispose();
        _hotKey?.Dispose();
        _tray?.Dispose();
        _summon?.Dispose();
        _single?.Dispose();
        base.OnExit(e);
    }

    void IAgentUi.Status(AgentStatus status) => Dispatcher.InvokeAsync(() =>
    {
        _bar.SetStatus(status);
        ShowControl(status.Phase is AgentPhase.Thinking or AgentPhase.Acting && !_options.ShowMe);
        if (status.Phase == AgentPhase.Idle) _bar.SetHearing(false);
    });
    void IAgentUi.Say(string text) => Dispatcher.InvokeAsync(() => _bar.ShowReply(text));
    void IAgentUi.Fail(string message) => Dispatcher.InvokeAsync(() => _bar.ShowReply(message, isError: true));
    Task<bool> IAgentUi.ConfirmAsync(string question, CancellationToken ct) => Dispatcher.InvokeAsync(() => _bar.ConfirmAsync(question, ct)).Task.Unwrap();
    void IAgentUi.Point(Px screenPosition, string label) => Dispatcher.InvokeAsync(() => _pointer.Pin(screenPosition, label));
    void IAgentUi.ClearPointer() => Dispatcher.InvokeAsync(_pointer.Clear);
}
