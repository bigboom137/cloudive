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
    private Speaker _speaker = null!;
    private Android.Graphics.Bitmap? _picture;
    private ScreenMap? _map;
    private bool _live, _wantsLive, _asked, _freezing;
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
        _speaker = new Speaker(this);
        _speaker.Changed += () => _overlay.SetReading(_speaker.Talking && !_live);
        _speaker.Word += () =>
        {
            if (!_live) return;
            _overlay.SetLevel(0.75);
            _main.PostDelayed(() => { if (_speaker.Talking) _overlay.SetLevel(0.2); }, 130);
        };
        _speaker.Failed += message => Android.Widget.Toast.MakeText(this, message, Android.Widget.ToastLength.Long)!.Show();
        _voice.Heard += text => { _overlay.Echo(text, finished: true); Submit(text); };
        _voice.Hearing += text => _overlay.Echo(text, finished: false);
        _voice.StopHeard += () =>
        {
            _overlay.Sky.ClearCaption();
            // With nothing to stop, it's the conversation that's over.
            if (_live && !_session.Running) SetLive(false);
            else _session.Stop();
        };
        _voice.Ready += () => _overlay.SetVoice(true, ready: true);
        _voice.SpeakingChanged += on => _overlay.SetHearing(on);
        _voice.Level += level => _overlay.SetLevel(level);
        _voice.Failed += message => { SetVoice(false); _overlay.Sky.Warn(message); };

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
        _island.ListenClicked += () => { if (!_overlay.Open && !_live && !Locked) SetVoice(true, aside: _island.HasRoom); };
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
        _overlay.QuickClicked += Do;
        _overlay.Asked += AskAboutCircle;
        _overlay.SearchClicked += look => Open(new Intent(Intent.ActionView, Android.Net.Uri.Parse("https://www.google.com/search?q=" + Uri.EscapeDataString(look))));
        _overlay.PictureDropped += () => SetPicture(null);
        _overlay.OrbClicked += () => { if (_speaker.Talking) ListenLive(); };
        _overlay.ReadAloudChanged += on => { if (on) _speaker.Say(AnswerText.Plain(_lastAnswer)); else _speaker.Hush(); };
        _overlay.Left += () => { if (!_live) _speaker.Hush(); };
        _overlay.SetPicture(_picture);
    }

    // ----- what can be done with a tap

    private const string JustLook = "Answer from what you can see, without doing anything on the phone.";

    private void Do(Quick quick)
    {
        switch (quick)
        {
            case Quick.Circle: StartCircle(); break;
            case Quick.Live: SetLive(true); break;
            case Quick.Picture or Quick.Camera:
                _overlay.Close();
                Open(new Intent(quick == Quick.Camera ? HandoffActivity.Take : HandoffActivity.Pick).SetClass(this, typeof(HandoffActivity)));
                break;
            case Quick.Explain: Submit($"Explain what's on my screen. {JustLook}"); break;
            case Quick.Summarize: Submit($"Summarize what's on my screen. {JustLook}"); break;
            case Quick.Translate: Submit($"Translate what's on my screen into {MyLanguage}. {JustLook}"); break;
            case Quick.WhatIsIt: AskAboutCircle("What is this?"); break;
            case Quick.TranslateIt: AskAboutCircle($"Translate this into {MyLanguage}."); break;
            case Quick.CopyIt: CopyCircled(); break;
            case Quick.LensIt: SendToLens(); break;
        }
    }

    private static string MyLanguage => Java.Util.Locale.Default!.GetDisplayLanguage(Java.Util.Locale.English!) ?? "English";

    private void Open(Intent intent)
    {
        try { StartActivity(intent.AddFlags(ActivityFlags.NewTask)); }
        catch (ActivityNotFoundException) { _overlay.Sky.Warn("This phone has nothing that can open that."); }
    }

    /// <param name="fromShade">Whether Quick Settings are still over what it's about.</param>
    private async void StartCircle(bool fromShade = false)
    {
        if (_freezing || Locked) return;
        // Its next look at the screen would be at this instead.
        if (_session.Running)
        {
            _overlay.Write();
            return;
        }
        _freezing = true;
        try
        {
            _overlay.Close();
            if (fromShade)
            {
                if (OperatingSystem.IsAndroidVersionAtLeast(31)) PerformGlobalAction(GlobalAction.DismissNotificationShade);
                await Task.Delay(600);
            }
            (var screen, _map) = await _desktop.FreezeAsync(CancellationToken.None);
            if (Current == this) _overlay.BeginCircle(screen, _map);
            else screen.Dispose();
        }
        catch (InvalidOperationException e) { _overlay.Sky.Warn(e.Message); }
        finally { _freezing = false; }
    }

    private async void AskAboutCircle(string question)
    {
        if (!_settings.Ready)
        {
            _overlay.ShowSetup();
            return;
        }
        if (_overlay.Circle is not { Screen: { } screen, Part: { } part }) return;
        // It may be closed while this is still being made.
        using var copy = screen.Copy(screen.GetConfig()!, false)!;
        var most = LargestPicture;
        var shot = await Task.Run(() => Pictures.Marked(copy, part, most));
        if (Current != this || !_overlay.Circling) return;
        Send($"""
            {question}

            (This is about the part of my screen that I circled. On the left of the picture is the whole screen with that part outlined in red, and on the right is that part close up. Answer from the picture and what you know, briefly, and don't do anything on the phone unless I asked for that. The picture isn't laid out like the screen, so take a screenshot first if you do. If it's something I could look up on the web, end with a line that says Search: and what to search for.)
            """, shot);
    }

    private void CopyCircled()
    {
        if (_overlay.Circle.Part is not { } part) return;
        var text = _map?.TextIn(part) ?? "";
        if (text.Length == 0)
        {
            // It's in a picture, so somebody has to read it.
            AskAboutCircle("Write out the text in this, exactly as it is and nothing else.");
            return;
        }
        ((ClipboardManager)GetSystemService(ClipboardService)!).PrimaryClip = ClipData.NewPlainText("Cloudive", text);
        _overlay.Note($"Copied: {text}");
    }

    private void SendToLens()
    {
        if (_overlay.Circle is not { Screen: { } screen, Part: { } part }) return;
        using var cut = Pictures.Cut(screen, part);
        var place = Shelf.Put(this, cut);
        Intent Share() => new Intent(Intent.ActionSend).SetType("image/jpeg").PutExtra(Intent.ExtraStream, place).AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.NewTask);
        var lens = Share();
        lens.ClipData = ClipData.NewRawUri("", place);
        lens.SetClassName("com.google.android.googlequicksearchbox", "com.google.android.apps.search.lens.LensShareEntryPointActivity");
        _overlay.Close();
        try { StartActivity(lens); }
        // Without the Google app, another may still know what to do with it.
        catch (Exception e) when (e is ActivityNotFoundException or Java.Lang.SecurityException)
        {
            var any = Share();
            any.ClipData = ClipData.NewRawUri("", place);
            Open(Intent.CreateChooser(any, "Search with")!.AddFlags(ActivityFlags.GrantReadUriPermission));
        }
    }

    /// <summary>The longest side a picture may have for the AI that's chosen.</summary>
    internal int LargestPicture => _settings.Provider.MaxImageEdge;

    /// <summary>Puts a picture or some words in the panel, for the person to send.</summary>
    internal void Attach(Android.Graphics.Bitmap? picture, string text)
    {
        if (picture is not null) SetPicture(picture);
        if (!_settings.Ready) _overlay.ShowSetup();
        else _overlay.Write(text);
    }

    private void SetPicture(Android.Graphics.Bitmap? picture)
    {
        _picture = picture;
        _overlay.SetPicture(picture);
    }

    // ----- a spoken conversation

    private void SetLive(bool on)
    {
        if (_live == on) return;
        if (!on)
        {
            _live = false;
            _speaker.Hush();
            _voice.Stop();
            _overlay.SetLive(false);
            _overlay.SetVoice(false, false);
            return;
        }
        if (!_settings.Ready) _overlay.ShowSetup();
        else if (!PhoneListener.Allowed(this))
        {
            _wantsLive = true;
            _overlay.Close();
            OpenSettings(askForMicrophone: true);
        }
        else
        {
            _voice.Stop();
            _live = true;
            _overlay.SetLive(true);
            ListenLive();
        }
    }

    private void ListenLive()
    {
        if (!_live) return;
        _speaker.Hush();
        _overlay.SetLevel(0);
        _overlay.BackToLive();
        _overlay.SetVoice(true, ready: false);
        _voice.Start();
    }

    private void SayLive(string text)
    {
        // Otherwise it would hear itself.
        _voice.Stop();
        _overlay.BackToLive();
        _overlay.LiveSays("Tap the light to interrupt", text, theirs: false);
        _speaker.Say(text, ListenLive);
    }

    private void Submit(string text)
    {
        if (!_settings.Ready)
        {
            _overlay.ShowSetup();
            return;
        }
        if (!_live) _overlay.Close();
        if (_picture is { } picture)
        {
            var shot = Pictures.Encode(picture);
            SetPicture(null);
            Send($"{text}\n\n(The picture is one I'm sending you, not my screen. If this needs something done on the phone, take a screenshot first.)", shot);
            return;
        }
        _asked = false;
        Send(_live ? $"{text}\n\n(We're talking out loud. Say your answer the way you'd say it to someone, in one to three short sentences without any formatting.)" : text);
    }

    private void Send(string text, Shot? picture = null)
    {
        _asked = picture is not null;
        _island.Connect();
        _ = _session.SubmitAsync(text, picture);
    }

    private void Remember(string answer, string? look = null) => _overlay.Remember(_lastAnswer = answer, look);

    private void NewTask()
    {
        _session.Reset();
        Remember("");
        SetPicture(null);
        _overlay.Sky.ClearCaption();
    }

    /// <param name="aside">Whether to listen without opening the panel.</param>
    private void SetVoice(bool on, bool aside = false)
    {
        if (!on)
        {
            if (_live)
            {
                SetLive(false);
                return;
            }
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
    internal void StartListening()
    {
        if (_wantsLive) SetLive(true);
        else SetVoice(true);
        _wantsLive = false;
    }

    private bool Locked => GetSystemService(KeyguardService) is KeyguardManager { IsKeyguardLocked: true };

    /// <summary>What the accessibility shortcut and holding the power button do: opens the panel, or closes it.</summary>
    /// <param name="circle">Whether it's for Circle to search, rather than what the person has it open with.</param>
    internal void Summon(bool circle = false)
    {
        _island.Connect();
        var opens = circle ? OpensAs.Circle : _settings.Opens;
        if (!_overlay.Summon(_settings.Ready, write: opens is OpensAs.Typing or OpensAs.Listening) || _session.Running) return;
        if (opens == OpensAs.Listening) SetVoice(true);
        else if (opens == OpensAs.Circle) StartCircle(fromShade: circle);
        else if (opens == OpensAs.Live) SetLive(true);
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
        _overlay.OnTurned();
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
        _speaker.Dispose();
        _live = false;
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
        string? look = null;
        if (_asked) (text, look) = AnswerText.SplitSearch(text);
        Remember(text, look);
        // The person can get another message in just before this.
        if (_session.Running) _overlay.Sky.Say(text);
        else if (_live && !Locked) SayLive(AnswerText.Plain(text));
        else _overlay.ShowAnswer();
    });
    void IAgentUi.Fail(string message)
    {
        Android.Util.Log.Warn("Cloudive", message);
        _main.Post(() =>
        {
            _overlay.Fail(message);
            if (_live) SayLive(message);
        });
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
        public bool Stays => service._overlay.Stays;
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
