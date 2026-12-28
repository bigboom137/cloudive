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
using Cloudive.Voice;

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
    private readonly Handler _trust = new(Looper.MainLooper!);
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
    private bool _live, _muted, _spoken, _wantsLive, _asked, _freezing, _summoning, _recap, _pictureForChat, _growing;
    /// <summary>When something was last said, so that an old chat isn't gone on with by accident.</summary>
    private long _usedAt;
    private string _lastAnswer = "";
    private string? _lastLook;
    /// <summary>What it's saying in Live, or was when the microphone last started to listen for something new.</summary>
    private string _saying = "";
    private bool _rebuild;
    /// <summary>When a finger last came down on the island, and when one last got in the way of the agent's own touch.</summary>
    private long _islandTouched = -Together, _interrupted = -Together;
    /// <summary>How far apart two reports of the same touch can be.</summary>
    private const long Together = 400;
    private (UiMode, int, float, Style) _style;

    protected override void OnServiceConnected()
    {
        base.OnServiceConnected();
        // Android can connect it again without having let go of it.
        Current?.TearDown();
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
        _speaker.Changed += () => { _overlay.SetReading(_speaker.Talking && !_live); Progress?.Invoke(); };
        _speaker.Word += end =>
        {
            if (!_live) return;
            _overlay.Follow(end);
            _overlay.SetLevel(0.75);
            _main.PostDelayed(() => { if (_speaker.Talking) _overlay.SetLevel(0.2); }, 130);
        };
        _speaker.Failed += message => Android.Widget.Toast.MakeText(this, message, Android.Widget.ToastLength.Long)!.Show();
        _voice.IsOwnVoice = text => _live && _speaker.Talking && !TalkingOver.IsPerson(text, _saying);
        _voice.Heard += OnHeard;
        _voice.Hearing += text =>
        {
            if (Theirs(text) is { Length: > 0 } theirs) _overlay.Echo(theirs, finished: false);
        };
        _voice.StopHeard += () =>
        {
            _overlay.Sky.ClearCaption();
            if (_live && _speaker.Talking)
            {
                Interrupt();
                return;
            }
            // With nothing to stop, it's the conversation that's over.
            if (_live && !_session.Running) SetLive(false);
            else _session.Stop();
        };
        _voice.Ready += () =>
        {
            // What it hears from here on is after that.
            if (!_speaker.Talking) _saying = "";
            _overlay.SetVoice(true, ready: true);
        };
        // While Cloudive talks, that's what it would mostly be hearing.
        _voice.SpeakingChanged += on => { if (!_live || !_speaker.Talking) _overlay.SetHearing(on); };
        _voice.Level += level => { if (!_live || !_speaker.Talking) _overlay.SetLevel(level); };
        _voice.Failed += message => { SetVoice(false); _overlay.Sky.Warn(message); };
        _voice.Noted += message => _overlay.Sky.Warn(message);

        _style = StyleOf(Resources!.Configuration!);
        ApplySettings();
        AccessibilityButtonController.RegisterAccessibilityButtonCallback(_summoner = new Summoner(this));
        var screen = new IntentFilter(Intent.ActionScreenOff);
        screen.AddAction(Intent.ActionScreenOn);
        screen.AddAction(Intent.ActionUserPresent);
        RegisterReceiver(_watcher = new Watcher(this), screen);
        Current = this;
        // The AI has forgotten a chat that was going on before Android started this again.
        _recap = Chats.Current.Turns.Count > 0;
        Tidy();

        _island.Touched += () => { _islandTouched = SystemClock.UptimeMillis(); CarryOnIfIsland(); };
        _island.StopClicked += () => _overlay.StopOrHush();
        _island.ResumeClicked += () => _session.Resume();
        _island.AskClicked += () => { if (!_overlay.Open && !Locked) Summon(island: true); };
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
        _overlay.UnrestrictedClicked += SwitchUnrestricted;
        _overlay.SetUnrestricted(Unrestricted);
        _overlay.ComposingChanged += on => _session?.SetComposing(on);
        _overlay.VoiceChanged += on => SetVoice(on);
        _overlay.TouchedOutside += TouchedOutside;
        _overlay.QuickClicked += Do;
        _overlay.Asked += AskAboutCircle;
        _overlay.SearchClicked += look => Open(new Intent(Intent.ActionView, Android.Net.Uri.Parse("https://www.google.com/search?q=" + Uri.EscapeDataString(look))));
        _overlay.PictureDropped += () => SetPicture(null);
        _overlay.OrbClicked += () =>
        {
            if (_speaker.Talking) Interrupt();
            else SetMuted(!_muted);
        };
        _overlay.MuteClicked += () => SetMuted(!_muted);
        _overlay.Quieted += () => SetMuted(true);
        _overlay.ReadAloudChanged += on => { if (on) _speaker.Say(Speaker.Words(_lastAnswer)); else _speaker.Hush(); };
        _overlay.Left += () => { if (!_live && !ChatActivity.Visible) _speaker.Hush(); };
        _overlay.Raised += GrowIntoChat;
        _overlay.SetPicture(_picture);
        _overlay.SetInApp(ChatActivity.Visible);
    }

    // ----- not asking first

    private const long TrustedFor = 60 * 60 * 1000;

    /// <summary>Whether it goes ahead without asking first. That's never saved, so it's off again whenever this starts.</summary>
    internal bool Unrestricted => _options.Unrestricted;

    /// <summary>Only for <see cref="ProofActivity"/>, once the person has proven that it's them.</summary>
    internal void TurnUnrestrictedOn()
    {
        if (Locked) return;
        SetUnrestricted(true);
        _trust.PostDelayed(() =>
        {
            TurnUnrestrictedOff();
            Android.Widget.Toast.MakeText(this, "Unrestricted mode is off again. Cloudive asks first.", Android.Widget.ToastLength.Long)!.Show();
        }, TrustedFor);
    }

    /// <summary>The shield in the panel and in Live.</summary>
    private void SwitchUnrestricted()
    {
        if (Unrestricted)
        {
            TurnUnrestrictedOff();
            return;
        }
        if (_session.Running)
        {
            Android.Widget.Toast.MakeText(this, ProofActivity.Later, Android.Widget.ToastLength.Long)!.Show();
            return;
        }
        // In Live, nothing should be said or heard in the meantime, or it would come back over Android's question.
        if (_live)
        {
            if (_speaker.Talking) StopTalking();
            _voice.Stop();
            if (!_muted) _overlay.SetVoice(false, false);
        }
        // That question has to be seen, and it has a keyboard of its own.
        _overlay.Close();
        Open(new Intent(this, typeof(ProofActivity)).PutExtra(ProofActivity.FromPanel, true));
    }

    /// <summary>Called when Android has its answer, or won't get one, if it was asked for with the shield.</summary>
    /// <param name="back">Whether the person is still there to go on with what was open.</param>
    internal void AfterProof(bool back)
    {
        var there = !Locked && GetSystemService(PowerService) is PowerManager { IsInteractive: true };
        if (_live && there) ListenLive();
        else if (_live) SetLive(false);
        else if (back && there) _overlay.Write();
    }

    internal void TurnUnrestrictedOff()
    {
        if (Unrestricted) SetUnrestricted(false);
    }

    private void SetUnrestricted(bool on)
    {
        _trust.RemoveCallbacksAndMessages(null);
        _options.Unrestricted = on;
        _overlay.SetUnrestricted(on);
        Progress?.Invoke();
    }

    // ----- what can be done with a tap

    private const string JustLook = "Answer from what you can see, without doing anything on the phone.";

    private void Do(Quick quick)
    {
        switch (quick)
        {
            case Quick.Circle: StartCircle(); break;
            case Quick.Live: SetLive(true); break;
            case Quick.Picture or Quick.Camera: FetchPicture(quick == Quick.Camera, forChat: false); break;
            case Quick.Chats:
                _overlay.Close();
                Open(new Intent(this, typeof(ChatActivity)));
                break;
            case Quick.Explain: Submit("Explain what's on my screen.", JustLook); break;
            case Quick.Summarize: Submit("Summarize what's on my screen.", JustLook); break;
            case Quick.Translate: Submit($"Translate what's on my screen into {MyLanguage}.", JustLook); break;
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
            var (screen, map) = await _desktop.FreezeAsync(CancellationToken.None);
            if (Current == this) _overlay.BeginCircle(screen, map);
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
        using var cut = Pictures.Cut(copy, part);
        Send(question, $"""
            {question}

            (This is about the part of my screen that I circled. On the left of the picture is the whole screen with that part outlined in red, and on the right is that part close up. Answer from the picture and what you know, or look it up if you have a web search tool. Be brief, and don't do anything on the phone unless I asked for that. The picture isn't laid out like the screen, so take a screenshot first if you do. If it's something I could look up on the web, end with a line that says Search: and what to search for.)
            """, shot, cut);
    }

    private void CopyCircled()
    {
        if (_overlay.Circle.Part is not { } part) return;
        var text = _overlay.Circle.Map?.TextIn(part) ?? "";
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
        // In the app, it's for the chat that's open there.
        if (!_pictureForChat) StartOverIfDue();
        if (picture is not null) SetPicture(picture);
        // The app is still there behind this.
        if (_pictureForChat && text.Length == 0)
        {
            _pictureForChat = false;
            return;
        }
        _pictureForChat = false;
        if (!_settings.Ready) _overlay.ShowSetup();
        else _overlay.Write(text);
    }

    private void SetPicture(Android.Graphics.Bitmap? picture)
    {
        _picture = picture;
        _overlay.SetPicture(picture);
        Progress?.Invoke();
    }

    // ----- the app

    /// <summary>What it's doing, reading or holding for the next message has changed.</summary>
    internal event System.Action? Progress;
    internal bool Working => _session.Running;
    internal string Doing { get; private set; } = "";
    internal bool Reading => _speaker.Talking;
    internal bool Ready => _settings.Ready;
    internal Android.Graphics.Bitmap? Picture => _picture;
    internal void DropPicture() => SetPicture(null);
    internal void StopWork() => _session.Stop();
    /// <param name="goesOn">Whether it's about the chat that's open, in the app.</param>
    internal void GoLive(bool goesOn)
    {
        if (!goesOn) StartOverIfDue();
        SetLive(true);
    }

    internal void ReadAloud(string? text)
    {
        if (text is null) _speaker.Hush();
        else _speaker.Say(text);
    }

    internal void FetchPicture(bool camera, bool forChat)
    {
        _pictureForChat = forChat;
        _overlay.Close();
        Open(new Intent(camera ? HandoffActivity.Take : HandoffActivity.Pick).SetClass(this, typeof(HandoffActivity)));
    }

    internal void OnChat(bool visible)
    {
        _overlay.SetInApp(visible);
        ShowGlow();
        if (!visible && !_live) _speaker.Hush();
    }

    /// <summary>The answer in the panel becomes the page in the app.</summary>
    private void GrowIntoChat()
    {
        if (_growing) return;
        _growing = true;
        _overlay.Grow();
        StartActivity(new Intent(this, typeof(ChatActivity)).AddFlags(ActivityFlags.NewTask | ActivityFlags.NoAnimation), ActivityOptions.MakeCustomAnimation(this, 0, 0)!.ToBundle());
        // Whatever becomes of the app, the panel mustn't stay like that.
        _main.PostDelayed(EndGrowing, 2500);
    }

    /// <summary>Called by the app once there's something to see.</summary>
    internal void OnChatDrawn()
    {
        if (_growing) _main.PostDelayed(EndGrowing, Motion.On ? 260 : 0);
    }

    private void EndGrowing()
    {
        if (!_growing) return;
        _growing = false;
        _overlay.Close();
    }

    /// <summary>Another chat was opened, or a new one started.</summary>
    internal void OnOtherChat()
    {
        _session.Reset();
        _recap = Chats.Current.Turns.Count > 0;
        _usedAt = SystemClock.ElapsedRealtime();
        SetPicture(null);
        var last = Chats.Current.Turns.LastOrDefault(t => t.From == From.Cloudive);
        Remember(last?.Text ?? "", last?.Look);
    }

    internal void SubmitFromChat(string text)
    {
        if (_picture is not null) Submit(text);
        // A picture of the chat itself would be of no use.
        else Send(text, $"{text}\n\n(I'm in Cloudive's own app, so there's no screenshot with this. If you need to see or do something on the phone, open an app or take a screenshot.)", look: false);
    }

    /// <summary>Throws away what's too old, now and then for as long as this runs.</summary>
    private void Tidy()
    {
        if (Current != this) return;
        Chats.Tidy();
        _main.PostDelayed(Tidy, 6 * 60 * 60 * 1000);
    }

    /// <summary>The light around the screen, except in the app, which says itself that it's thinking.</summary>
    private void ShowGlow() => _overlay.Sky.SetGlow(_settings.Glows && !_options.ShowMe && (_phase == AgentPhase.Acting || _phase == AgentPhase.Thinking && !ChatActivity.Visible));
    private AgentPhase _phase = AgentPhase.Idle;

    // ----- a spoken conversation

    private void SetLive(bool on)
    {
        if (_live == on) return;
        if (!on)
        {
            (_live, _muted) = (false, false);
            _speaker.Hush();
            _speaker.PauseOthers(false);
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
            (_live, _muted, _saying) = (true, false, "");
            _speaker.PauseOthers(_settings.LivePausesSounds);
            _overlay.SetLive(true);
            ListenLive();
        }
    }

    private void ListenLive()
    {
        if (!_live) return;
        _overlay.BackToLive();
        // Whoever muted it did so to not be heard, until they say otherwise.
        if (_muted) return;
        _overlay.SetVoice(true, ready: _voice.Active);
        _voice.Start();
    }

    /// <summary>Turns the microphone off without ending what it's on for, or on again.</summary>
    private void SetMuted(bool on)
    {
        if (_muted == on) return;
        _muted = on;
        if (on) _voice.Stop();
        _overlay.SetMuted(on);
        // It would hear itself, so it listens once it has finished.
        if (on || _live && _speaker.Talking && !_settings.LiveInterrupts) return;
        _overlay.SetVoice(true, ready: false, aside: true);
        _voice.Start();
    }

    private void SayLive(string text)
    {
        var (aloud, open) = (_settings.LiveTalks, _settings.LiveInterrupts);
        // Otherwise it would hear itself.
        if (aloud && !open) _voice.Stop();
        _overlay.BackToLive();
        _overlay.LiveSays(text, aloud, open);
        if (!aloud)
        {
            Answered();
            return;
        }
        _saying = text;
        if (open && !_muted) _voice.Start();
        _speaker.Say(text, () => { StopTalking(); Answered(); });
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
        _overlay.LiveSaid();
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
        if (_speaker.Talking)
        {
            // They're still talking, so it goes on listening to the same sentence.
            _speaker.Hush();
            _overlay.LiveSaid();
            _overlay.SetHearing(true);
        }
        return TalkingOver.Without(heard, _saying);
    }

    private void OnHeard(string heard)
    {
        // What's left may only have been meant to have it stop talking, which it has.
        if (Theirs(heard) is not { Length: > 0 } text || text != heard && Spoken.IsStop(text)) return;
        _overlay.Echo(text, finished: true);
        if (!_live && _settings.ListensOnce) SetVoice(false);
        Submit(text);
        _spoken = true;
    }

    /// <param name="aside">What the AI is told as well, but nobody has to read again.</param>
    private void Submit(string text, string aside = "")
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
            Send(text, $"{text}\n\n(The picture is one I'm sending you, not my screen. If this needs something done on the phone, take a screenshot first.)", shot, picture);
            return;
        }
        Send(text, _live ? InLive(text, _settings.LiveTalks) : aside.Length > 0 ? $"{text} {aside}" : text);
    }

    /// <summary>What was said in Live, with how to answer it.</summary>
    /// <param name="aloud">Whether the answer is said, rather than only shown.</param>
    internal static string InLive(string text, bool aloud) =>
        $"{text}\n\n({(aloud ? "We're talking out loud. Say your answer the way you'd say it to someone," : "I'm talking to you, and reading your answers. Answer the way you'd say it to someone,")} in one to three short sentences without any formatting.)";

    /// <param name="said">What the person sees of it in the chat.</param>
    /// <param name="shown">What the picture is of, for the chat.</param>
    private void Send(string said, string text, Shot? picture = null, Android.Graphics.Bitmap? shown = null, bool look = true)
    {
        (_asked, _spoken) = (picture is not null, false);
        if (_recap && Chats.Current.Turns.Count > 0) text = $"(We talked before, but you can't see that any more. This is what was said:)\n\n{Chats.Current.Recap()}\n\n(And now:)\n\n{text}";
        _recap = false;
        _usedAt = SystemClock.ElapsedRealtime();
        Chats.Add(From.Person, said, picture: shown);
        _island.Connect();
        _ = _session.SubmitAsync(text, picture, look);
        Progress?.Invoke();
    }

    private void Remember(string answer, string? look = null) => _overlay.Remember(_lastAnswer = answer, _lastLook = look);

    private void NewTask()
    {
        _session.Reset();
        Remember("");
        _recap = false;
        Chats.Open(new Chat());
        SetPicture(null);
        _overlay.Sky.ClearCaption();
    }

    /// <param name="aside">Whether to listen without opening the panel.</param>
    private void SetVoice(bool on, bool aside = false)
    {
        _muted = false;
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
            // Otherwise it would hear itself.
            _speaker.Hush();
            _overlay.SetMuted(false);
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

    /// <summary>After a while without a word, or each time if that's what the person likes, what comes next is about something else.</summary>
    private void StartOverIfDue()
    {
        if (_session.Running || _overlay.Open || Chats.Current.Turns.Count == 0) return;
        var quiet = _settings.NewChatAfterMinutes;
        if (quiet < 0 || quiet > 0 && SystemClock.ElapsedRealtime() - _usedAt > quiet * 60_000L) NewTask();
    }

    /// <summary>What the accessibility shortcut and holding the power button do: opens the panel, or closes it.</summary>
    /// <param name="circle">Whether it's for Circle to search, rather than what the person has it open with.</param>
    /// <param name="island">Whether it was asked for on the island, which is still large then.</param>
    /// <param name="peek">Whether what's on the screen now is what the person wants to see.</param>
    internal async void Summon(bool circle = false, bool island = false, bool peek = true)
    {
        if (_summoning) return;
        _island.Connect();
        StartOverIfDue();
        var opens = circle ? OpensAs.Circle : _settings.Opens;
        var writes = opens is OpensAs.Typing or OpensAs.Listening;
        (Android.Graphics.Bitmap Screen, Task<ScreenMap> Map)? behind = null;
        if (writes && peek && _settings.Ready && !_session.Running && !_overlay.Open && !Locked)
        {
            // So that it can be circled without the panel having to make way first.
            _summoning = true;
            try { behind = await _desktop.PeekAsync(lift: island || !_overlay.Clear); }
            finally { _summoning = false; }
        }
        if (Current != this || !_overlay.Summon(_settings.Ready, writes) || _session.Running)
        {
            behind?.Screen.Dispose();
            return;
        }
        if (behind is var (screen, map)) _overlay.KeepBehind(screen, map);
        if (opens == OpensAs.Listening) SetVoice(true);
        else if (opens == OpensAs.Circle) StartCircle(fromShade: circle);
        else if (opens == OpensAs.Live) SetLive(true);
    }

    /// <summary>Called when settings have been saved.</summary>
    internal void OnSettingsSaved()
    {
        // A conversation belongs to the model it started with. The next one is told what was said.
        _session.Reset();
        _recap = Chats.Current.Turns.Count > 0;
        if (!_recap) Remember("");
        _overlay.Close();
        ApplySettings();
        Restyle(Resources!.Configuration!);
    }

    private void ApplySettings()
    {
        _options.Speed = _settings.Speed;
        _options.MaxSteps = _settings.MostSteps;
        _speaker.Speed = _settings.TalkingSpeed / 100f;
        _options.Guard = new RiskGuard(_settings.AskBefore.Split(','));
        _options.ResumeAfter = _settings.ResumeAfterSeconds > 0 ? TimeSpan.FromSeconds(_settings.ResumeAfterSeconds) : null;
    }

    public override void OnAccessibilityEvent(AccessibilityEvent? e)
    {
        if (e?.PackageName is not { } app || app == PackageName) return;
        _desktop?.OnChange();
        // The keyboard comes to the front with the panel.
        if (e.EventType == EventTypes.WindowStateChanged && Android.Provider.Settings.Secure.GetString(ContentResolver, Android.Provider.Settings.Secure.DefaultInputMethod)?.StartsWith(app + "/") != true) _overlay?.OnFront(app);
    }

    public override void OnInterrupt() { }

    public override void OnConfigurationChanged(Configuration? newConfig)
    {
        base.OnConfigurationChanged(newConfig!);
        if (Current is null) return;
        _overlay.OnTurned();
        Restyle(newConfig!);
    }

    /// <summary>Every color changes from day to night, and every size with the size of text. During a task that can wait.</summary>
    private void Restyle(Configuration look)
    {
        if (StyleOf(look) is var style && style == _style) return;
        (_style, _rebuild) = (style, true);
        Rebuild();
    }

    private static (UiMode, int, float, Style) StyleOf(Configuration look) => (look.UiMode & UiMode.NightMask, look.DensityDpi, look.FontScale, Style.Now);

    private void Rebuild()
    {
        if (!_rebuild || Current is null) return;
        if (_session.Running || _overlay.Open || _overlay.Sky.Talking)
        {
            _main.PostDelayed(Rebuild, 2000);
            return;
        }
        _rebuild = false;
        _overlay.Remove();
        BuildOverlay();
        _overlay.Remember(_lastAnswer, _lastLook);
        if (_voice.Active) _overlay.SetVoice(true, ready: true, aside: true);
        else _muted = false;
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
        TurnUnrestrictedOff();
        _session.Reset();
        _voice.Stop();
        _speaker.Dispose();
        (_live, _muted) = (false, false);
        _overlay.Remove();
        _island.Dispose();
        if (_watcher is not null) UnregisterReceiver(_watcher);
        _watcher = null;
        if (_summoner is not null) AccessibilityButtonController.UnregisterAccessibilityButtonCallback(_summoner);
    }

    void IAgentUi.Status(AgentStatus status) => _main.Post(() =>
    {
        (_phase, Doing) = (status.Phase, status.Text);
        _overlay.SetStatus(status);
        ShowGlow();
        Progress?.Invoke();
    });
    void IAgentUi.Say(string text) => _main.Post(() => { Remember(text); _overlay.Say(text); });
    void IAgentUi.Answer(string text) => _main.Post(() =>
    {
        string? look = null;
        if (_asked) (text, look) = AnswerText.SplitSearch(text);
        Remember(text, look);
        _usedAt = SystemClock.ElapsedRealtime();
        Chats.Add(From.Cloudive, text, look);
        // The person can get another message in just before this.
        if (_session.Running) _overlay.Sky.Say(text);
        else if (_live && !Locked) SayLive(AnswerText.Plain(text));
        else if (!ChatActivity.Visible || Locked)
        {
            _overlay.ShowAnswer();
            if (_overlay.ShowsAnswer && (_settings.ReadsAloud == ReadsAloud.Always || _settings.ReadsAloud == ReadsAloud.WhenSpokenTo && _spoken)) _speaker.Say(Speaker.Words(text));
        }
    });
    void IAgentUi.Fail(string message)
    {
        Android.Util.Log.Warn("Cloudive", message);
        _main.Post(() =>
        {
            // What it knew may be gone along with the connection.
            _recap = true;
            Chats.Add(From.Trouble, message);
            if (!ChatActivity.Visible || _live) _overlay.Fail(message);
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
            // On a locked phone, that could be anybody, who only gets a few answers. Only holding the power button can ask for it to be unlocked first.
            if (!service.Locked) service.Summon();
            else LockActivity.Open(service);
        }
    }

    /// <summary>Notices the phone being locked and unlocked. Waking the screen is enough on a phone that doesn't lock, or hasn't yet.</summary>
    private sealed class Watcher(CloudiveService service) : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent)
        {
            if (Current != service) return;
            var away = intent?.Action == Intent.ActionScreenOff || service.Locked;
            // Whoever picks it up next may be somebody else.
            if (away) service.TurnUnrestrictedOff();
            service._overlay.SetAway(away);
        }
    }
}
