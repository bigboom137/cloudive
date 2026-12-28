using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Cloudive.Agent;
using Cloudive.Link;
using Cloudive.Native;
using Cloudive.Providers;
using Cloudive.UI;
using Cloudive.Voice;
using Microsoft.Win32;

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
    private HistoryWindow? _historyWindow;
    private History _history = null!;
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
    private bool _paused, _forgets;
    /// <summary>Cloudive's own windows that the person is writing in.</summary>
    private readonly HashSet<Window> _writingIn = [];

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
        _history = new History(Path.Combine(AppSettings.Folder, "history"), () => _settings.KeepHistoryDays);
        _foreground = new ForegroundTracker();
        _monitor = new UserInputMonitor();
        _voice = new VoiceListener { NewMicrophone = () => new Microphone(_settings.Microphone) };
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

        _bar.Submitted += (text, picture) => { _captions.Clear(); Submit(text, picture); };
        _bar.SavedTaskChosen += text => { _captions.Clear(); Submit(text); };
        _bar.Troubled += _captions.Warn;
        _bar.HistoryClicked += () => OpenHistory(saved: false);
        _bar.SavedTasksClicked += () => OpenHistory(saved: true);
        _history.Deleted += OnDeleted;
        _bar.StopClicked += _session.Stop;
        _bar.ResumeClicked += Resume;
        _bar.SettingsClicked += OpenSettings;
        _bar.NewTaskClicked += NewTask;
        _bar.HideClicked += Hide;
        _bar.QuitClicked += Shutdown;
        _bar.AnswerWanted += text => ShowAnswer(text, focus: true);
        _bar.ShowMeChanged += on => _options.ShowMe = on;
        _bar.ComposingChanged += on => HoldFor(_bar, on);
        _bar.VoiceChanged += ToggleVoice;

        _voice.Heard += text => Dispatcher.InvokeAsync(() => { _captions.Echo(text); Submit(text, _bar.TakePicture(), spoken: true); });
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
        _tray.ContextMenuStrip.Items.Add("Open", null, (_, _) => Summon());
        _tray.ContextMenuStrip.Items.Add("History", null, (_, _) => OpenHistory(saved: false));
        _tray.ContextMenuStrip.Items.Add("Settings", null, (_, _) => OpenSettings());
        _tray.ContextMenuStrip.Items.Add("Quit", null, (_, _) => Shutdown());
        _tray.MouseClick += (_, args) => { if (args.Button == System.Windows.Forms.MouseButtons.Left) Summon(); };

        _bar.Summon();
        ThreadPool.RegisterWaitForSingleObject(_summon, (_, _) => Dispatcher.InvokeAsync(Summon), null, Timeout.Infinite, executeOnlyOnce: false);
        ApplySettings();
        // A monitor that was unplugged, turned or rescaled, or a taskbar that moved, could otherwise leave the bar out of sight.
        SystemEvents.DisplaySettingsChanged += (_, _) => PlaceAgain();
        SystemEvents.UserPreferenceChanged += (_, args) => { if (args.Category == UserPreferenceCategory.Desktop) PlaceAgain(); };
        // Nobody can see that the microphone is on once the screen is locked, or the lid is shut.
        SystemEvents.SessionSwitch += (_, args) => { if (args.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect) Dispatcher.InvokeAsync(_bar.StopListening); };
        SystemEvents.PowerModeChanged += (_, args) => { if (args.Mode == PowerModes.Suspend) Dispatcher.InvokeAsync(_bar.StopListening); };
        if (!_settings.Ready) _bar.ShowSetup();
        // Saving happens here, because the rest of the settings belong to this thread.
        _phones = new PhoneLink(_settings.PhoneLink, () => Dispatcher.InvokeAsync(_settings.Save));
        try { _phones.Start(); }
        catch (ProviderException problem) { _captions.Warn(problem.Message); }
        _updates = new UpdateNotice(_settings, _tray, () => _session.Running, () => _settings.Save());
    }

    // Later, because WPF has to notice the change first.
    private void PlaceAgain() => Dispatcher.InvokeAsync(() => { _bar.Place(); _captions.Reposition(); }, System.Windows.Threading.DispatcherPriority.Background);

    /// <summary>Lets the Up key bring back messages from before Cloudive was opened.</summary>
    private async Task RecallAsync() => _bar.SaidBefore((await _history.AllAsync()).SelectMany(chat => chat.Turns).Where(turn => turn.From == From.Person).OrderBy(turn => turn.At).Select(turn => turn.Text));

    private void ApplySettings()
    {
        // Only what's still kept.
        _bar.Forget();
        if (_history.Keeps) _ = RecallAsync();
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

    /// <summary>If that's what the person likes, coming back to the bar is about something else.</summary>
    private void StartOverIfDue()
    {
        if (_settings.NewTaskEachTime && !_bar.Shown && !_session.Running && _history.Current.Turns.Count > 0) NewTask();
    }

    private void Summon()
    {
        StartOverIfDue();
        _bar.Summon();
    }

    private void Toggle(bool talk)
    {
        StartOverIfDue();
        _bar.Toggle(talk);
        if (_bar.Shown) return;
        _captions.Clear();
        TellIfPaused();
    }

    /// <summary>Without the bar, nothing would show that it's waiting for the person to hand back control.</summary>
    private void TellIfPaused()
    {
        if (_paused && !_bar.Shown && _options.ResumeAfter is null) _captions.Say($"Paused, because you're using your PC. Press {_settings.TypeShortcut}, then choose Hand back.");
    }

    /// <summary>Hides everything. If a task is running it carries on, and so do its captions.</summary>
    private void Hide()
    {
        _bar.Dismiss();
        _captions.Clear();
        TellIfPaused();
    }

    /// <param name="picture">What it's about, if the person sent one along.</param>
    private void Submit(string text, BitmapSource? picture = null, bool spoken = false)
    {
        _spoken = spoken;
        if (!_settings.Ready)
        {
            _bar.ShowSetup();
            return;
        }
        _bar.CloseCard();
        // They would be in the way of what's to be done next.
        _answerWindow?.Close();
        if (_historyWindow is not null) _historyWindow.WindowState = WindowState.Minimized;
        // The app being worked on needs the keyboard back before the first screenshot.
        _foreground.Restore();
        var message = _history.Frame(picture is null ? text : $"{text}\n\n(The picture is one I'm sending you, not my screen. If this needs something done on the PC, take a screenshot first.)");
        _history.Add(From.Person, text, picture is not null);
        _bar.Said(text);
        _bar.GoOnAbout("");
        _ = _session.SubmitAsync(message, picture is null ? null : Pictures.Encode(picture, _settings.Provider.MaxImageEdge));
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
        _history.Begin();
        _bar.GoOnAbout("");
        _bar.Remember("");
        _bar.CloseCard();
        _answerWindow?.Close();
        _captions.Clear();
    }

    /// <summary>What was deleted mustn't still be there to read, or be known to the AI.</summary>
    private void OnDeleted(Chat? chat, bool current)
    {
        _bar.Forget(chat?.Turns.Select(turn => turn.Text));
        if (!current) return;
        _bar.GoOnAbout("");
        _bar.Remember("");
        _answerWindow?.Close();
        _forgets = true;
        ForgetIfDone();
    }

    /// <summary>Has the AI forget what was deleted, once it's done with what it's doing.</summary>
    private void ForgetIfDone()
    {
        if (!_forgets || _session.Running) return;
        _forgets = false;
        _session.Reset();
        _history.Begin();
    }

    /// <summary>Holds the agent still while the person is writing in one of Cloudive's windows. It would take the keyboard from under their hands.</summary>
    private void HoldFor(Window window, bool on)
    {
        var held = _writingIn.Count > 0;
        if (on) _writingIn.Add(window);
        else _writingIn.Remove(window);
        _session.SetComposing(_writingIn.Count > 0);
        // The bar shows by itself that it's being written in.
        if (on && !held && window != _bar && _session.Running) _captions.Say("I'll carry on once you're done writing.");
    }

    private void HoldWhileWriting(Window window)
    {
        void Check() => HoldFor(window, window.IsActive && Keyboard.FocusedElement is TextBoxBase { IsReadOnly: false } or PasswordBox);
        window.GotKeyboardFocus += (_, _) => Check();
        window.LostKeyboardFocus += (_, _) => Check();
        window.Activated += (_, _) => Check();
        window.Deactivated += (_, _) => HoldFor(window, false);
        window.Closed += (_, _) => HoldFor(window, false);
    }

    private void OpenHistory(bool saved)
    {
        if (_historyWindow is null)
        {
            _historyWindow = new HistoryWindow(_settings, _history);
            _historyWindow.Closed += (_, _) => _historyWindow = null;
            HoldWhileWriting(_historyWindow);
            _historyWindow.SettingsClicked += OpenSettings;
            _historyWindow.WriteClicked += _bar.Write;
            // With something to do, there has to be a way to stop it.
            _historyWindow.RunClicked += text => { _bar.Appear(); _captions.Clear(); Submit(text); };
            _historyWindow.AskClicked += text => { _bar.Appear(); NewTask(); Submit(text); };
            _historyWindow.GoOnClicked += chat =>
            {
                // The AI still knows all of it, and may even be working on it.
                if (chat.Id == _history.Current.Id)
                {
                    _bar.Write();
                    return;
                }
                NewTask();
                _history.GoOn(chat);
                _bar.GoOnAbout(chat.Title);
                _bar.Write();
            };
        }
        if (saved) _historyWindow.ShowSaved();
        else _historyWindow.ShowAsked();
        _historyWindow.Show();
        if (_historyWindow.WindowState == WindowState.Minimized) _historyWindow.WindowState = WindowState.Normal;
        _historyWindow.Activate();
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
        HoldWhileWriting(_settingsWindow);
        var microphone = _settings.Microphone;
        _settingsWindow.Saved += startsOver =>
        {
            // A conversation belongs to the model it started with. Other changes, such as to the look, leave it alone.
            if (startsOver)
            {
                _session.Reset();
                _history.Begin();
                _bar.GoOnAbout("");
                _bar.Remember("");
            }
            // In case it's to be kept for a shorter time now, or not at all.
            else _history.Tidy();
            _bar.CloseCard();
            Skin.Apply(_settings.Appearance);
            _bar.Place();
            ApplySettings();
            if (microphone != (microphone = _settings.Microphone)) _voice.SwitchMicrophone();
        };
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _session?.Reset();
        _historyWindow?.Close();
        _history?.Finish();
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
        if (status.Phase == AgentPhase.Idle)
        {
            _bar.SetHearing(false);
            ForgetIfDone();
        }
        _paused = status.Phase == AgentPhase.TakenOver;
        TellIfPaused();
    });
    void IAgentUi.Say(string text) => Dispatcher.InvokeAsync(() => { _bar.Remember(text); _captions.Say(text); });
    void IAgentUi.Answer(string text) => Dispatcher.InvokeAsync(() =>
    {
        _bar.Remember(text);
        _history.Add(From.Cloudive, text);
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
    void IAgentUi.Fail(string message) => Dispatcher.InvokeAsync(() => { _history.Add(From.Trouble, message); _captions.Warn(message); });
    Task<bool> IAgentUi.ConfirmAsync(string question, CancellationToken ct) => Dispatcher.InvokeAsync(() => _bar.ConfirmAsync(question, ct)).Task.Unwrap();
    void IAgentUi.Point(Px screenPosition, string label) => Dispatcher.InvokeAsync(() => _pointer.Pin(screenPosition, label));
    void IAgentUi.ClearPointer() => Dispatcher.InvokeAsync(_pointer.Clear);
}
