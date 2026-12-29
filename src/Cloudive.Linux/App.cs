using System.Drawing;
using Cloudive.Agent;
using Cloudive.Link;
using Cloudive.Native;
using Cloudive.Providers;
using Cloudive.UI;
using Cloudive.Voice;

namespace Cloudive;

/// <summary>Ties everything together. All of it runs on the main thread, except where it says so.</summary>
internal sealed class App : IAgentUi, IOverlays, IDisposable
{
    private const string TalkName = "talk", TypeName = "type", EscName = "escape";

    private readonly Gtk.Application _application;
    private readonly AppSettings _settings;
    private readonly AgentOptions _options = new();
    private readonly Hyprland _hyprland;
    private readonly Wayland _wayland;
    private readonly Shortcuts _shortcuts;
    private readonly UserInputMonitor _monitor;
    private readonly LinuxDesktop _desktop;
    private readonly AgentSession _session;
    private readonly BarWindow _bar;
    private readonly CaptionWindow _captions;
    private readonly PointerWindow _pointer;
    private readonly EdgeGlow _glow = new();
    private readonly History _history;
    private readonly VoiceListener _voice;
    private readonly Reader _reader = new(new LinuxVoice());
    private readonly PhoneLink _phones;
    private readonly UpdateNotice _updates;
    private SettingsWindow? _settingsWindow;
    private AnswerWindow? _answerWindow;
    private HistoryWindow? _historyWindow;
    /// <summary>Whether the person said what's being worked on, rather than typing it.</summary>
    private bool _spoken;
    private bool _paused, _forgets;
    /// <summary>Asked for early on, because it takes another program to find out.</summary>
    private readonly Task<bool> _startupWorks = Task.Run(() => Startup.Works);
    /// <summary>Cloudive's own windows that the person is writing in.</summary>
    private readonly HashSet<object> _writingIn = [];
    /// <summary>Whether the person has the mouse or keyboard in one of Cloudive's windows. Read from other threads.</summary>
    private volatile bool _inside;

    /// <exception cref="WaylandException">The compositor lacks something this needs.</exception>
    public App(Gtk.Application application, string hyprland)
    {
        _application = application;
        AppSettings.ProtectFolder();
        SpeechModel.FindLibraries();
        _settings = AppSettings.Load();
        _hyprland = new Hyprland(hyprland);
        _wayland = new Wayland();
        var input = new InputSender(_wayland, _hyprland);
        _shortcuts = new Shortcuts(_wayland, _hyprland);
        _monitor = new UserInputMonitor(_wayland, _hyprland, input, () => _inside);

        Skin.Apply(_settings.Appearance, _settings.BarSize);
        _history = new History(Path.Combine(AppSettings.Folder, "history"), () => _settings.KeepHistoryDays);
        _voice = new VoiceListener { NewMicrophone = () => new Microphone(_settings.Microphone) };
        _bar = new BarWindow(_settings, _hyprland);
        _captions = new CaptionWindow(_settings, _hyprland, () => _bar.Covers);
        _pointer = new PointerWindow(_hyprland);
        _bar.Reshaped += _captions.Reposition;

        var probe = new TargetProbe(_hyprland);
        probe.Start();
        _desktop = new LinuxDesktop(_hyprland, new Screen(_wayland), input, probe, this, () => _settings.Provider.MaxImageEdge);
        _desktop.ActingAt += at => Ui.Post(() => _pointer.Flash(at));
        _desktop.Moved += () => Ui.Post(() => ShowControl(agent: true));
        _session = new AgentSession(_desktop, this, _options, () => _settings.Provider.NewConversation(AppSettings.GetKey(_settings.Provider), _settings.CustomInstructions, _settings.Speed));

        _monitor.Activity += _session.OnUserActivity;
        _monitor.StopRequested += _session.Stop;
        _monitor.StopRequested += () => Ui.Post(_reader.Stop);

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
        _bar.QuitClicked += _application.Quit;
        _bar.AnswerWanted += text => ShowAnswer(text, focus: true);
        _bar.ShowMeChanged += on => _options.ShowMe = on;
        _bar.ComposingChanged += on => HoldFor(_bar, on);
        _bar.InsideChanged += NoteInside;
        _bar.VoiceChanged += on => _ = SetVoiceAsync(on);

        _voice.Heard += text => Ui.Post(() => { _captions.Echo(text); Submit(text, _bar.TakePicture(), spoken: true); });
        _voice.StopHeard += _session.Stop;
        _voice.StopHeard += () => Ui.Post(_reader.Stop);
        _voice.Interrupted += () => Ui.Post(() => { _reader.Stop(); _captions.Say("Go ahead, I'm listening."); });
        _reader.Changed += () => _voice.Saying = _reader.Saying;
        _reader.Failed += message => _captions.Warn(message);
        _voice.Preparing += message => Ui.Post(() => _captions.Hold(message));
        _voice.Noted += message => Ui.Post(() => _captions.Say(message));
        _voice.Listening += () => Ui.Post(() => { _captions.Release(); _bar.SetReady(); });
        _voice.Level += level => Ui.Post(() => _bar.SetLevel(level));
        _voice.SpeakingChanged += on => Ui.Post(() => _bar.SetHearing(on));
        _voice.Failed += message => Ui.Post(() =>
        {
            _bar.SetVoice(false);
            _bar.SetHearing(false);
            _captions.Warn(message);
        });

        _shortcuts.Add(TalkName, "Talk to Cloudive", () => { _monitor.OnOwn(); Ui.Post(() => Toggle(talk: true)); });
        _shortcuts.Add(TypeName, "Type to Cloudive", () => { _monitor.OnOwn(); Ui.Post(() => Toggle(talk: false)); });
        // Twice in a row stops a task. The app that has the keyboard still gets it.
        _shortcuts.Add(EscName, "Stop what Cloudive is doing (twice)", _monitor.OnEsc);

        ApplySettings();
        // A monitor that was unplugged, turned or rescaled could otherwise leave the bar out of sight.
        _wayland.GlobalsChanged += () => Ui.Post(() => { _bar.Place(); _captions.Reposition(); });
        _wayland.Lost += () => Ui.Post(() => { _session.Stop(); _captions.Warn("Lost contact with Hyprland. Quit Cloudive and open it again."); });
        WatchLock();
        // Saving happens here, because the rest of the settings belong to this thread.
        _phones = new PhoneLink(_settings.PhoneLink, () => Ui.Post(() => _settings.Save()));
        try { _phones.Start(); }
        catch (Exception problem) when (problem is ProviderException or IOException or UnauthorizedAccessException) { _captions.Warn(problem.Message); }
        OwnWindow.Room = () =>
        {
            try { return _hyprland.Monitors().FirstOrDefault(monitor => monitor.Focused)?.Usable.Size; }
            catch (InvalidOperationException) { return null; }
        };
        _updates = new UpdateNotice(_settings, _application, () => _session.Running);
        _bar.News = () => _updates.Found is { } update ? ($"Version {update.Version} is out", _updates.Open) : null;
    }

    /// <summary>Does what was asked for on the command line, by this copy or another one that was started later.</summary>
    /// <returns>Whether there's such a thing.</returns>
    public bool Do(string command)
    {
        switch (command)
        {
            case "" or "open": Summon(); break;
            case "background": break;
            case "talk": _monitor.OnOwn(); Toggle(talk: true); break;
            case "type": _monitor.OnOwn(); Toggle(talk: false); break;
            case "stop": _session.Stop(); _reader.Stop(); break;
            case "new": NewTask(); break;
            case "settings": OpenSettings(); break;
            case "history": OpenHistory(saved: false); break;
            case "quit": _application.Quit(); break;
            default: return false;
        }
        if (command is "" or "open" && !_settings.Ready) _bar.ShowSetup();
        return true;
    }

    /// <summary>Nobody can see that the microphone is on once the screen is locked, or the lid is shut.</summary>
    private void WatchLock()
    {
        if (_wayland.Has("hyprland_lock_notifier_v1"))
        {
            var notifier = _wayland.Bind("hyprland_lock_notifier_v1", 1);
            _wayland.Create(notifier, 1, (request, id) => request.Add(id), (code, _) => { if (code == 0) Ui.Post(_bar.StopListening); });
        }
        try
        {
            Bus.System.Listen("org.freedesktop.login1", "org.freedesktop.login1.Manager", "PrepareForSleep", "/org/freedesktop/login1", null, (_, _, about) => { if (about.At(0).GetBoolean()) _bar.StopListening(); });
        }
        catch (GLib.GException) { }
    }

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
        try
        {
            // Both go first, in case they're being swapped.
            _shortcuts.Clear(TalkName);
            _shortcuts.Clear(TypeName);
            var taken = new[] { (Name: TalkName, Text: _settings.Shortcut), (Name: TypeName, Text: _settings.TypeShortcut) }.Where(shortcut => shortcut.Text.Length > 0 && !SetShortcut(shortcut.Name, shortcut.Text)).Select(shortcut => shortcut.Text).ToList();
            if (taken.Count > 0) _captions.Warn($"{string.Join(" and ", taken)} already {(taken.Count == 1 ? "does" : "do")} something else in your Hyprland settings. Choose a different shortcut in Settings.");
            if (!_shortcuts.Set(EscName, 0, 0x1B, shares: true) && taken.Count == 0) _captions.Warn("Esc already does something else in your Hyprland settings, so pressing it twice won't stop a task. The stop button, saying \"stop\" and “cloudive stop” do.");
        }
        catch (InvalidOperationException e) { _captions.Warn(e.Message); }
    }

    private bool SetShortcut(string name, string text)
    {
        if (!HotKey.TryParse(text, out var modifiers, out var key)) return false;
        var held = ((modifiers & 1) != 0 ? LinuxKeys.Alt : 0) | ((modifiers & 2) != 0 ? LinuxKeys.Control : 0) | ((modifiers & 4) != 0 ? LinuxKeys.Shift : 0) | ((modifiers & 8) != 0 ? LinuxKeys.Super : 0);
        return _shortcuts.Set(name, held, (ushort)key);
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
        if (_paused && !_bar.Shown && _options.ResumeAfter is null) _captions.Say($"Paused, because you're using your PC. {(_settings.TypeShortcut.Length > 0 ? $"Press {_settings.TypeShortcut}" : "Open Cloudive")}, then choose Hand back.");
    }

    /// <summary>Hides everything. If a task is running it carries on, and so do its captions.</summary>
    private void Hide()
    {
        _bar.Dismiss();
        _captions.Clear();
        TellIfPaused();
    }

    /// <param name="picture">What it's about, if the person sent one along.</param>
    private void Submit(string text, Shot? picture = null, bool spoken = false)
    {
        _spoken = spoken;
        if (!_settings.Ready)
        {
            _bar.ShowSetup();
            return;
        }
        _bar.CloseCard();
        // They would be in the way of what's to be done next.
        _answerWindow?.Window.Close();
        _historyWindow?.Window.Close();
        var message = _history.Frame(picture is null ? text : $"{text}\n\n(The picture is one I'm sending you, not my screen. If this needs something done on the PC, take a screenshot first.)");
        _history.Add(From.Person, text, picture is not null);
        _bar.Said(text);
        _bar.GoOnAbout("");
        _monitor.OnOwn();
        _ = _session.SubmitAsync(message, picture is null ? null : Pictures.Fit(picture, _settings.Provider.MaxImageEdge));
    }

    private void Resume()
    {
        _bar.SetStatus(new AgentStatus(AgentPhase.Thinking, "Carrying on"));
        _monitor.OnOwn();
        _session.Resume();
    }

    /// <summary>Shows whose hands are on the mouse, with a glowing screen for the agent.</summary>
    private void ShowControl(bool agent)
    {
        _monitor.Watching = agent || _session.Running;
        if (agent && _desktop.View.Monitor.Length > 0) _glow.Show(_desktop.View.Monitor, _desktop.View.Bounds);
        else if (!agent) _glow.Hide();
    }

    private void NewTask()
    {
        _session.Reset();
        _history.Begin();
        _bar.GoOnAbout("");
        _bar.Remember("");
        _bar.CloseCard();
        _answerWindow?.Window.Close();
        _captions.Clear();
    }

    /// <summary>What was deleted mustn't still be there to read, or be known to the AI.</summary>
    private void OnDeleted(Chat? chat, bool current)
    {
        _bar.Forget(chat?.Turns.Select(turn => turn.Text));
        if (!current) return;
        _bar.GoOnAbout("");
        _bar.Remember("");
        _answerWindow?.Window.Close();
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

    // ----- Cloudive's own windows

    /// <summary>Holds the agent still while the person is writing in one of Cloudive's windows. It would take the keyboard from under their hands.</summary>
    private void HoldFor(object window, bool on)
    {
        var held = _writingIn.Count > 0;
        if (on) _writingIn.Add(window);
        else _writingIn.Remove(window);
        _session.SetComposing(_writingIn.Count > 0);
        // The bar shows by itself that it's being written in.
        if (on && !held && window != _bar && _session.Running) _captions.Say("I'll carry on once you're done writing.");
    }

    /// <summary>Opens one of Cloudive's ordinary windows, and keeps track of whether the person is in it.</summary>
    private void Open(Gtk.Window window, Action closed)
    {
        _application.AddWindow(window);
        window.OnNotify += (_, about) =>
        {
            if (about.Pspec.GetName() is not ("is-active" or "focus-widget")) return;
            // The part of a field that has the words in it is what gets the keyboard.
            HoldFor(window, window.IsActive && window.GetFocus() is Gtk.Text or Gtk.TextView { Editable: true });
            NoteInside();
        };
        window.OnCloseRequest += (_, _) =>
        {
            HoldFor(window, false);
            closed();
            Ui.Post(NoteInside);
            return false;
        };
        window.Present();
    }

    private IEnumerable<Gtk.Window> Windows => new[] { _settingsWindow?.Window, _answerWindow?.Window, _historyWindow?.Window }.OfType<Gtk.Window>();

    private void NoteInside()
    {
        var before = _inside;
        _inside = _bar.Shown && (_bar.Active || _bar.Hovered) || Windows.Any(window => window.IsActive);
        // The key or button that did it still has to be let go of.
        if (before && !_inside) _monitor.OnOwn();
    }

    private void OpenHistory(bool saved)
    {
        if (_historyWindow is null)
        {
            var window = _historyWindow = new HistoryWindow(_settings, _history);
            window.SettingsClicked += OpenSettings;
            window.WriteClicked += _bar.Write;
            // With something to do, there has to be a way to stop it.
            window.RunClicked += text => { _bar.Appear(); _captions.Clear(); Submit(text); };
            window.AskClicked += text => { _bar.Appear(); NewTask(); Submit(text); };
            window.GoOnClicked += chat =>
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
            Open(window.Window, () => _historyWindow = null);
        }
        _historyWindow.ShowTab(saved);
        _historyWindow.Window.Present();
    }

    /// <param name="focus">Whether the person asked for it. Otherwise it leaves the keyboard to whatever they're using.</param>
    private void ShowAnswer(string text, bool focus = false)
    {
        if (_answerWindow is not null)
        {
            _answerWindow.SetAnswer(text);
            if (focus) _answerWindow.Window.Present();
            return;
        }
        var tall = 1080;
        try { tall = _hyprland.Monitors().FirstOrDefault(m => m.Focused)?.Bounds.Height ?? tall; }
        catch (InvalidOperationException) { }
        _answerWindow = new AnswerWindow(_settings, _reader, text, tall);
        _answerWindow.ReplyClicked += _bar.Write;
        // Hyprland gives a new window the keyboard, whether or not it wants that.
        if (!focus) _answerWindow.Window.OnMap += (_, _) => new UI.Timer(() => Task.Run(() => { try { _hyprland.Restore(); } catch (InvalidOperationException) { } })).Start(60);
        Open(_answerWindow.Window, () => _answerWindow = null);
    }

    private void OpenSettings()
    {
        if (_settingsWindow is not null)
        {
            _settingsWindow.Window.Present();
            return;
        }
        _settingsWindow = new SettingsWindow(_settings, _phones, Startup.OfDesktop, _startupWorks.IsCompletedSuccessfully && _startupWorks.Result);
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
            Skin.Apply(_settings.Appearance, _settings.BarSize);
            _bar.Place();
            ApplySettings();
            if (microphone != (microphone = _settings.Microphone)) _voice.SwitchMicrophone();
        };
        Open(_settingsWindow.Window, () => _settingsWindow = null);
    }

    private async Task SetVoiceAsync(bool on)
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
        await _voice.StartAsync(_settings.SpeechQuality);
        if (_voice.Active && downloading) _captions.Say("Ready. Go ahead and talk.");
    }

    // ----- keeping out of the pictures, and out of the way. These are called from other threads.

    /// <summary>Everything of Cloudive's that can be seen now, with an open menu of the bar's as one of its own.</summary>
    private IEnumerable<Gtk.Widget> OnScreen =>
        new Gtk.Widget[] { _bar.Window, _bar.Menu, _captions.Window, _pointer.Window }.Concat(_glow.Windows).Concat(Windows).Where(window => window.GetMapped());

    Task<IReadOnlyList<Rectangle>> IOverlays.CoveredAsync() => Ui.AskAsync<IReadOnlyList<Rectangle>>(() => [_bar.Covers, _captions.Covers]);

    private sealed class Hidden(Action show) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            // Nothing has to wait for them to be back.
            Ui.Post(show);
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>As good as gone. With nothing at all to draw, GTK would leave the last picture where it is.</summary>
    private const double Unseen = 0.004;

    /// <summary>What's animated by itself goes in a box that isn't. An ordinary window has a background of its own.</summary>
    private static void SetSeen(Gtk.Widget window, bool seen) => ((window.HasCssClass("clear") ? window.GetFirstChild() : null) ?? window).SetOpacity(seen ? 1 : Unseen);

    async Task<IAsyncDisposable> IOverlays.HideAsync()
    {
        var windows = await Ui.AskAsync(() => OnScreen.ToList());
        await ChangeAsync(windows, window => SetSeen(window, seen: false));
        return new Hidden(() => { foreach (var window in windows) SetSeen(window, seen: true); });
    }

    /// <summary>Changes some windows, and waits until the compositor has them like that.</summary>
    private static async Task ChangeAsync(IReadOnlyList<Gtk.Widget> windows, Action<Gtk.Widget> change)
    {
        if (windows.Count == 0) return;
        var drawn = await Ui.AskAsync(() => windows.Select(window =>
        {
            change(window);
            return (Over: window is not Gtk.Window || window.HasCssClass("clear"), Done: Frames.ShownAsync(window));
        }).ToList());
        // A PC that's busy can take a while. An ordinary window may be on a workspace nobody sees, and then it isn't drawn at all.
        var (over, ordinary) = (drawn.Where(window => window.Over).Select(window => window.Done), drawn.Where(window => !window.Over).Select(window => window.Done));
        await Task.WhenAll(Task.WhenAny(Task.WhenAll(over), Task.Delay(1500)), Task.WhenAny(Task.WhenAll(ordinary), Task.Delay(250)));
    }

    async Task IOverlays.StepAsideAsync()
    {
        // Hidden, there's nothing to wait for.
        var changed = await Ui.AskAsync(() => _bar.StepAside(true) && _bar.Window.GetMapped());
        if (changed) await ChangeAsync([_bar.Window], _ => { });
    }

    void IOverlays.Return() => Ui.Post(() => _bar.StepAside(false));

    // ----- what the agent has to say. This comes from other threads too.

    void IAgentUi.Status(AgentStatus status) => Ui.Post(() =>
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
    void IAgentUi.Say(string text) => Ui.Post(() => { _bar.Remember(text); _captions.Say(text); });
    void IAgentUi.Answer(string text) => Ui.Post(() =>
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
    void IAgentUi.Fail(string message) => Ui.Post(() => { _history.Add(From.Trouble, message); _captions.Warn(message); });
    Task<bool> IAgentUi.ConfirmAsync(string question, CancellationToken ct) => Ui.AskAsync(() => _bar.ConfirmAsync(question, ct)).Unwrap();
    void IAgentUi.Point(Px position, string label) => Ui.Post(() => _pointer.Pin(position, label));
    void IAgentUi.ClearPointer() => Ui.Post(_pointer.Clear);

    public void Dispose()
    {
        _session.Reset();
        _historyWindow?.Window.Close();
        _history.Finish();
        _phones.Dispose();
        _reader.Stop();
        _voice.Dispose();
        _monitor.Dispose();
        _shortcuts.Dispose();
        _hyprland.Dispose();
        _wayland.Dispose();
    }
}
