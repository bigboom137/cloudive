using System.Windows;
using Cloudive.Agent;
using Cloudive.Link;
using Cloudive.Native;
using Cloudive.Providers;
using Cloudive.UI;
using Cloudive.Voice;

namespace Cloudive;

public partial class App : Application, IAgentUi
{
    private Mutex? _single;
    private EventWaitHandle? _summon;
    private AppSettings _settings = null!;
    private AgentOptions _options = null!;
    private AgentSession _session = null!;
    private BarWindow _bar = null!;
    private CaptionWindow _captions = null!;
    private PointerWindow _pointer = null!;
    private EdgeGlow _glow = null!;
    private IDesktop _desktop = null!;
    private SettingsWindow? _settingsWindow;
    private AnswerWindow? _answerWindow;
    private ForegroundTracker _foreground = null!;
    private UserInputMonitor _monitor = null!;
    private VoiceListener _voice = null!;
    private Reader _reader = null!;
    /// <summary>Whether the person said what's being worked on, rather than typing it.</summary>
    private bool _spoken;
    private PhoneLink _phones = null!;
    private HotKey _talkKey = null!, _typeKey = null!;
    private System.Windows.Forms.NotifyIcon _tray = null!;
    private UpdateNotice _updates = null!;

    /// <summary>For tests that only want its resources. Otherwise it opens as soon as messages are handled, even without Run.</summary>
    internal bool Idle { get; init; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (Idle) return;
        _single = new Mutex(true, $"{AppSettings.InstanceName}.SingleInstance", out var first);
        _summon = new EventWaitHandle(false, EventResetMode.AutoReset, $"{AppSettings.InstanceName}.Summon");
        if (!first)
        {
            // Opened again while already running, so bring up the bar that's there.
            Win32.AllowSetForegroundWindow(-1);
            _summon.Set();
            Shutdown();
            return;
        }

        _settings = AppSettings.Load();
        Skin.Apply(_settings.Appearance);
        _options = new AgentOptions();
        _foreground = new ForegroundTracker();
        _monitor = new UserInputMonitor();
        _voice = new VoiceListener();
        _reader = new Reader(new WindowsVoice());
        _talkKey = new HotKey();
        _typeKey = new HotKey();
        _bar = new BarWindow(_settings);
        _captions = new CaptionWindow(_settings, () => _bar.Covers);
        // Not right away, because the bar can be in the middle of working out its own layout.
        _bar.Reshaped += () => Dispatcher.InvokeAsync(_captions.Reposition);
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
        _monitor.StopRequested += () => Dispatcher.InvokeAsync(_reader.Stop);

        _bar.Submitted += text => { _captions.Clear(); _spoken = false; Submit(text); };
        _bar.StopClicked += _session.Stop;
        _bar.ResumeClicked += Resume;
        _bar.SettingsClicked += OpenSettings;
        _bar.NewTaskClicked += NewTask;
        _bar.HideClicked += Hide;
        _bar.QuitClicked += Shutdown;
        _bar.AnswerWanted += text => ShowAnswer(text, focus: true);
        _bar.ShowMeChanged += on => _options.ShowMe = on;
        _bar.ComposingChanged += _session.SetComposing;
        _bar.VoiceChanged += ToggleVoice;

        _voice.Heard += text => Dispatcher.InvokeAsync(() => { _captions.Echo(text); _spoken = true; Submit(text); });
        _voice.StopHeard += _session.Stop;
        _voice.StopHeard += () => Dispatcher.InvokeAsync(_reader.Stop);
        _voice.Interrupted += () => Dispatcher.InvokeAsync(() => { _reader.Stop(); _captions.Say("Go ahead, I'm listening."); });
        _reader.Changed += () => _voice.Saying = _reader.Saying;
        _reader.Failed += message => _captions.Warn(message);
        _voice.Preparing += message => Dispatcher.InvokeAsync(() => _captions.Hold(message));
        _voice.Noted += message => Dispatcher.InvokeAsync(() => _captions.Say(message));
        _voice.Listening += () => Dispatcher.InvokeAsync(() => { _captions.Release(); _bar.SetReady(); });
        _voice.Level += level => Dispatcher.InvokeAsync(() => _bar.SetLevel(level));
        _voice.SpeakingChanged += on => Dispatcher.InvokeAsync(() => _bar.SetHearing(on));
        _voice.Failed += message => Dispatcher.InvokeAsync(() =>
        {
            _bar.SetVoice(false);
            _bar.SetHearing(false);
            _captions.Warn(message);
        });

        _talkKey.Pressed += () => Toggle(talk: true);
        _typeKey.Pressed += () => Toggle(talk: false);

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
        // Saving happens here, because the rest of the settings belong to this thread.
        _phones = new PhoneLink(_settings.PhoneLink, () => Dispatcher.InvokeAsync(_settings.Save));
        try { _phones.Start(); }
        catch (ProviderException problem) { _captions.Warn(problem.Message); }
        _updates = new UpdateNotice(_settings, _tray, () => _session.Running, () => _settings.Save());
    }

    private void ApplySettings()
    {
        _options.Speed = _settings.Speed;
        _options.Guard = new RiskGuard(_settings.AskBefore.Split(','));
        _options.ResumeAfter = _settings.ResumeAfterSeconds > 0 ? TimeSpan.FromSeconds(_settings.ResumeAfterSeconds) : null;
        // Both go first, in case they're being swapped.
        _talkKey.Clear();
        _typeKey.Clear();
        var taken = new[] { (Key: _talkKey, Text: _settings.Shortcut), (Key: _typeKey, Text: _settings.TypeShortcut) }
            .Where(shortcut => !shortcut.Key.Set(shortcut.Text)).Select(shortcut => shortcut.Text).ToList();
        if (taken.Count > 0)
            _captions.Warn($"Another app is using {string.Join(" and ", taken)}. Choose a different shortcut in Settings.");
    }

    private void Toggle(bool talk)
    {
        _bar.Toggle(talk);
        if (!_bar.Shown) _captions.Clear();
    }

    /// <summary>Hides everything. If a task is running it carries on, and so do its captions.</summary>
    private void Hide()
    {
        _bar.Dismiss();
        _captions.Clear();
    }

    private void Submit(string text)
    {
        if (!_settings.Ready)
        {
            _bar.ShowSetup();
            return;
        }
        _bar.CloseCard();
        // It would be in the way of what's to be done next.
        _answerWindow?.Close();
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
        _bar.Remember("");
        _bar.CloseCard();
        _answerWindow?.Close();
        _captions.Clear();
    }

    /// <param name="focus">Whether the person asked for it. Otherwise it leaves the keyboard to whatever they're using.</param>
    private void ShowAnswer(string text, bool focus = false)
    {
        if (_answerWindow is null)
        {
            _answerWindow = new AnswerWindow(_settings, _reader);
            _answerWindow.Closed += (_, _) => _answerWindow = null;
            _answerWindow.ReplyClicked += _bar.Write;
        }
        _answerWindow.Present(text, focus);
    }

    private async void ToggleVoice(bool on)
    {
        if (!on)
        {
            _voice.Stop();
            _bar.SetVoice(false);
            _bar.SetHearing(false);
            _captions.Release();
            return;
        }
        if (!_settings.Ready)
        {
            // There's nobody to talk to yet, so don't make them wait for a speech model.
            _bar.SetVoice(false);
            _bar.ShowSetup();
            return;
        }
        // They're about to say something.
        _reader.Stop();
        var downloading = !SpeechModel.Installed(_settings.SpeechQuality);
        _bar.SetVoice(true);
        _bar.SetGettingReady();
        // Talking doesn't need the keyboard, so the app being worked on can have it back.
        if (_bar.IsActive) _foreground.Restore();
        await _voice.StartAsync(_settings.SpeechQuality);
        if (_voice.Active && downloading) _captions.Say("Ready. Go ahead and talk.");
    }

    private void OpenSettings()
    {
        if (_settingsWindow is not null)
        {
            if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
            _settingsWindow.Activate();
            return;
        }
        _settingsWindow = new SettingsWindow(_settings, _phones);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Saved += startsOver =>
        {
            // A conversation belongs to the model it started with. Other changes, such as to the look, leave it alone.
            if (startsOver)
            {
                _session.Reset();
                _bar.Remember("");
            }
            _bar.CloseCard();
            Skin.Apply(_settings.Appearance);
            _bar.Place();
            ApplySettings();
        };
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _session?.Reset();
        if (_glow is not null) BlueCursor.Restore();
        _updates?.Dispose();
        _phones?.Dispose();
        _reader?.Stop();
        _voice?.Dispose();
        _monitor?.Dispose();
        _foreground?.Dispose();
        _talkKey?.Dispose();
        _typeKey?.Dispose();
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
    void IAgentUi.Say(string text) => Dispatcher.InvokeAsync(() => { _bar.Remember(text); _captions.Say(text); });
    void IAgentUi.Answer(string text) => Dispatcher.InvokeAsync(() =>
    {
        _bar.Remember(text);
        // The person can get another message in just before this.
        if (_session.Running)
        {
            _captions.Say(text);
            return;
        }
        _captions.Clear();
        ShowAnswer(text);
        if (_settings.ReadAloud == ReadAloud.Always || _settings.ReadAloud == ReadAloud.WhenSpoken && _spoken) _ = _reader.ReadAsync(text);
    });
    void IAgentUi.Fail(string message) => Dispatcher.InvokeAsync(() => _captions.Warn(message));
    Task<bool> IAgentUi.ConfirmAsync(string question, CancellationToken ct) => Dispatcher.InvokeAsync(() => _bar.ConfirmAsync(question, ct)).Task.Unwrap();
    void IAgentUi.Point(Px screenPosition, string label) => Dispatcher.InvokeAsync(() => _pointer.Pin(screenPosition, label));
    void IAgentUi.ClearPointer() => Dispatcher.InvokeAsync(_pointer.Clear);
}
