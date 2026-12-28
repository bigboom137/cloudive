using Android.App;
using Android.App.Roles;
using Android.Content;
using Android.Content.PM;
using ColorStateList = Android.Content.Res.ColorStateList;
using Android.Graphics;
using Android.Graphics.Drawables;
using AudioDeviceCallback = Android.Media.AudioDeviceCallback;
using AudioDeviceInfo = Android.Media.AudioDeviceInfo;
using AudioManager = Android.Media.AudioManager;
using Android.OS;
using Android.Text;
using Android.Views;
using Android.Widget;
using Cloudive.Agent;
using Cloudive.Link;
using Cloudive.Phone;
using Cloudive.Providers;
using Cloudive.UI;

namespace Cloudive;

/// <summary>What opens from the app's icon: getting Cloudive turned on, and its settings, in tabs.</summary>
[Activity(Name = "app.cloudive.android.SettingsActivity", Label = "Cloudive", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTask,
    WindowSoftInputMode = SoftInput.AdjustResize, ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.KeyboardHidden)]
public sealed class SettingsActivity : DressedActivity
{
    internal const string AskForMicrophone = "microphone";
    private const int MicrophoneRequest = 1;

    private readonly PhoneSettings _settings = PhoneSettings.Current;
    // What's been entered for each provider since the last save.
    private readonly Dictionary<string, string> _keys = [];
    private readonly Dictionary<string, ProviderSettings> _entered = [];
    private readonly CancellationTokenSource _closed = new();
    private LinearLayout _setup = null!, _open = null!, _assist = null!, _floating = null!, _connection = null!, _next = null!, _keyPart = null!, _pcPart = null!, _pairing = null!;
    private TextView _state = null!, _assistNote = null!, _keyNote = null!, _modelNote = null!, _pcNote = null!;
    private Button _allowDisplay = null!, _allowQuiet = null!, _unrestricted = null!;
    private Button _setAssist = null!, _getKey = null!, _loadModels = null!, _pair = null!, _unpair = null!, _save = null!;
    private Spinner _provider = null!, _coordinates = null!;
    private EditText _key = null!, _model = null!, _address = null!, _askBefore = null!, _instructions = null!, _pcAddress = null!, _pcCode = null!;
    private ProviderSettings _shown = null!;

    private SkyHeader _sky = null!;
    private SkyIcon _icon = null!;
    private View _strip = null!;
    private bool _filled, _saveThere;

    private enum Tab { General, Look, AI, Voice, Tasks, Chats }

    private readonly LinearLayout[] _pages = new LinearLayout[Enum.GetValues<Tab>().Length];
    private readonly Button[] _tabs = new Button[Enum.GetValues<Tab>().Length];
    private ScrollView _scroll = null!;
    private FrameLayout _bar = null!;
    private View _barBack = null!, _barPlace = null!;
    private Tab _tab;
    private Speaker? _sample;
    private Spinner _microphone = null!;
    private List<(string Key, string Title)> _microphones = [];
    private Plugs? _plugs;
    private FrameLayout _likeThis = null!, _ballLikeThis = null!;
    private Func<Style> _chosen = null!;
    private Style? _liked;

    /// <summary>A setting that's chosen from a list or switched on and off, by its place in the list.</summary>
    private sealed record Setting(Func<int> Shown, Action<int> Show, Func<int> Saved, Action<int> Save);
    private readonly List<Setting> _choices = [];

    /// <summary>Whether Cloudive is turned on, though Android may still be about to start it.</summary>
    private bool TurnedOn() => CloudiveService.Current is not null
        || Android.Provider.Settings.Secure.GetString(ContentResolver, Android.Provider.Settings.Secure.EnabledAccessibilityServices)?.Contains(PackageName!) == true;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        // The app's icon opens this until everything is set up, and the chats from then on. The icon can't lead there
        // directly, or the one people have put on their home screen would be gone.
        if (savedInstanceState is null && Intent?.HasCategory(Intent.CategoryLauncher) == true && _settings.Ready && TurnedOn())
        {
            StartActivity(new Intent(this, typeof(ChatActivity)));
            Finish();
            return;
        }
        // Keeps the API key out of screenshots, the agent's included.
#if DEBUG
        if (Intent?.GetBooleanExtra("allow_screenshots", false) != true)
#endif
        Window!.AddFlags(WindowManagerFlags.Secure);

        Window!.SetBackgroundDrawable(new ColorDrawable(this.Paint(Resource.Color.haze)));
        var page = new LinearLayout(this) { Orientation = Orientation.Vertical };
        page.SetPadding(this.Dp(16), 0, this.Dp(16), this.Dp(96));

        var title = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        title.SetGravity(GravityFlags.CenterVertical);
        title.AddView(_icon = new SkyIcon(this), new LinearLayout.LayoutParams(this.Dp(72), this.Dp(72)) { RightMargin = this.Dp(14) });
        var name = new LinearLayout(this) { Orientation = Orientation.Vertical };
        name.AddView(this.Words("Cloudive", 32, bold: true));
        name.AddView(_state = this.Words("", 15));
        title.AddView(name, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        page.AddView(title, this.Wide(top: 44, bottom: 18));

        // Its place in the page. The tabs themselves lie over that, so that they can stay when the rest is scrolled away.
        page.AddView(_barPlace = new View(this), new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, this.Dp(BarHeight)) { BottomMargin = this.Dp(10) });
        foreach (var tab in Enum.GetValues<Tab>())
        {
            _pages[(int)tab] = new LinearLayout(this) { Orientation = Orientation.Vertical };
            page.AddView(_pages[(int)tab], this.Wide());
        }
        var (general, look, ai, voice, tasks, chats) = (_pages[0], _pages[1], _pages[2], _pages[3], _pages[4], _pages[5]);

        // Android turns Cloudive on along with its shortcut, so choosing one is all there is to do.
        _setup = Card(general, "Turn it on");
        Step(1, "Open Accessibility settings and choose Cloudive. It may be under Downloaded or Installed apps.");
        Step(2, "Tap the words Cloudive shortcut, rather than the switch beside them, and allow it.");
        Step(3, "Tick Volume keys or Accessibility gesture. That's how you'll open Cloudive.");
        _setup.AddView(this.Push("Open Accessibility settings", OpenAccessibility, primary: true), this.Wide(top: 14));
        _setup.AddView(Note("If Android says this setting is restricted, or that the app was denied access: open App info below, tap ⋮ at the top, choose Allow restricted settings, then come back and try again."), this.Wide(top: 12));
        _setup.AddView(this.Push("App info", OpenAppInfo), this.Wide(top: 8));

        _next = Card(general, "Next, choose your AI");
        _next.AddView(this.Words("Cloudive is on, but it has no AI to do the work yet."), this.Wide());
        _next.AddView(this.Push("Choose an AI", () => Select(Tab.AI), primary: true), this.Wide(top: 14));

        _open = Card(general, "Open it from anywhere");
        _open.AddView(this.Words("Cloudive stays off your screen until you use the shortcut you ticked in Accessibility settings, or hold the power button:"), this.Wide());
        Way("Volume keys", "Press and hold both.");
        Way("Accessibility gesture", "Swipe up from the bottom of the screen with two fingers.");
        _assist = Way("Power button", "");
        _assistNote = (TextView)_assist.GetChildAt(1)!;
        _assist.AddView(_setAssist = this.Push("Choose the digital assistant", OpenAssistants), this.Wide(top: 8));
        // The usual color is the one behind it.
        _setAssist.Background = this.Pressable(this.Rounded(Resource.Color.surface, 26), 26);
        _floating = new LinearLayout(this) { Orientation = Orientation.Vertical, Background = this.Rounded(Resource.Color.haze, 20, Resource.Color.sun_deep, 1.5) };
        _floating.SetPadding(this.Dp(14), this.Dp(10), this.Dp(14), this.Dp(12));
        _floating.AddView(this.Words("Want the floating button gone?", 15, bold: true));
        _floating.AddView(Note("Android is keeping a Cloudive button on your screen. Change the shortcut: tick Volume keys or Accessibility gesture first, and then untick Accessibility button."));
        _open.AddView(_floating, this.Wide(top: 10));
        Pick(_open, "When it opens", ["Ready to type", "Listening", "Circle to search", "Live: a spoken conversation"], () => (int)_settings.Opens, at => _settings.Opens = (OpensAs)at);
        _open.AddView(Note("Circle to search and Live are also buttons in the panel, and you can circle something as soon as it opens to type or listen. For Circle to search from anywhere, you can add its tile to Quick Settings too."), this.Wide(top: 6));
        _open.AddView(this.Push("Try it now", () => CloudiveService.Current?.Summon(), primary: true), this.Wide(top: 14));
        _open.AddView(this.Push("Change the shortcut", OpenAccessibility), this.Wide(top: 8));

        var locked = Card(general, "On the lock screen");
        Toggle(locked, "Answer without unlocking", "Questions, web searches, timers, alarms, volume, the flashlight and music. It can't see or touch the screen, or get at your chats and apps. Anyone holding your phone can use it.", () => _settings.AnswersWhenLocked, on => _settings.AnswersWhenLocked = on);
        locked.AddView(Note("Only Claude through your PC can search the web here. The others answer from what they know."), this.Wide(top: 6));

        var updates = Card(general, "Updates");
        Toggle(updates, "Tell me about new versions", "When you open the app, it asks GitHub at most once a day. It never downloads or installs anything by itself.", () => _settings.CheckForUpdates, on => _settings.CheckForUpdates = on);
        general.AddView(this.Words($"Version {PackageManager!.GetPackageInfo(PackageName!, (PackageInfoFlags)0)!.VersionName}", 13, Resource.Color.text_quiet), this.Wide(top: 4));

        look.AddView(_likeThis = new Untouched(this) { ImportantForAccessibility = ImportantForAccessibility.NoHideDescendants }, this.Wide(bottom: 14));
        var colors = Card(look, "Colors");
        var shades = Pick(colors, "Light or dark", ["Same as the phone", "Light", "Dark", "Black"], () => (int)_settings.Shades, at => _settings.Shades = (Shades)at);
        var accent = Swatches(colors);
        var shapes = Card(look, "Shape and size");
        (int Value, string Name)[] corners = [(40, "A little round"), (100, "Round"), (140, "As round as possible")], sizes = [(88, "Small"), (100, "Usual"), (118, "Large"), (140, "Extra large")], balls = [(65, "Small"), (100, "Usual"), (130, "Large")];
        var corner = Pick(shapes, "Corners", corners, () => _settings.Corners, value => _settings.Corners = value);
        var size = Pick(shapes, "Text size", sizes, () => _settings.TextSize, value => _settings.TextSize = value);
        shapes.AddView(Note("For what you write and what it answers. Everything else follows the text size in your phone's settings."), this.Wide(top: 6));
        var light = Card(look, "Ball of light in Live");
        light.AddView(_ballLikeThis = new Untouched(this) { ImportantForAccessibility = ImportantForAccessibility.NoHideDescendants }, this.Wide(top: 6));
        (int Value, string Name)[] strengths = [(55, "Gently"), (100, "Usual"), (230, "Strongly, also to a quiet voice")], turns = [(45, "Slow"), (100, "Usual"), (190, "Fast")];
        var shape = Pick(light, "While you talk", ["Veils of light open around it", "Rings go out from it", "It swells", "It stays still"], () => (int)_settings.BallShape, at => _settings.BallShape = (BallShape)at);
        var strength = Pick(light, "How strongly it reacts", strengths, () => _settings.BallStrength, value => _settings.BallStrength = value);
        var turning = Pick(light, "How fast it moves", turns, () => _settings.BallSpeed, value => _settings.BallSpeed = value);
        var ball = Pick(light, "Size", balls, () => _settings.BallSize, value => _settings.BallSize = value);
        _chosen = () => Style.Of((Shades)shades.SelectedItemPosition, accent(), corners[corner.SelectedItemPosition].Value, sizes[size.SelectedItemPosition].Value, balls[ball.SelectedItemPosition].Value,
            new BallMoves((BallShape)shape.SelectedItemPosition, strengths[strength.SelectedItemPosition].Value, turns[turning.SelectedItemPosition].Value));
        shape.ItemSelected += (_, _) =>
        {
            // There's nothing to choose about how it moves if it doesn't.
            foreach (var part in new[] { strength, turning }) (part.Enabled, part.Alpha) = (shape.SelectedItemPosition != (int)BallShape.Still, shape.SelectedItemPosition != (int)BallShape.Still ? 1 : 0.4f);
        };
        var effects = Card(look, "Effects");
        Toggle(effects, "Light around the screen", "While it works. Without it, the strip at the top still shows that it's working.", () => _settings.Glows, on => _settings.Glows = on);
        Toggle(effects, "Vibration", "A small one, such as when the panel opens.", () => _settings.Vibrates, on => _settings.Vibrates = on);

        var your = Card(ai, "Your AI");
        your.AddView(_provider = Choice(_settings.Providers.Select(p => p.Name)), this.Wide(top: 4));
        your.AddView(_pcPart = new LinearLayout(this) { Orientation = Orientation.Vertical }, this.Wide());
        _pcPart.AddView(_pcNote = this.Words(""), this.Wide(top: 10));
        _pcPart.AddView(_pairing = new LinearLayout(this) { Orientation = Orientation.Vertical }, this.Wide());
        Label(_pairing, "Address");
        _pairing.AddView(_pcAddress = Field(InputTypes.ClassText | InputTypes.TextVariationUri), this.Wide());
        _pcAddress.Hint = "192.168.1.20";
        Label(_pairing, "Code");
        _pairing.AddView(_pcCode = Field(InputTypes.ClassText | InputTypes.TextFlagCapCharacters | InputTypes.TextFlagNoSuggestions), this.Wide());
        _pcCode.Hint = "K7QM-2XPA";
        _pairing.AddView(_pair = this.Push("Connect", Pair, primary: true), this.Wide(top: 12));
        _pcPart.AddView(_unpair = this.Push("Disconnect", Unpair), this.Wide(top: 10));
        your.AddView(_keyPart = new LinearLayout(this) { Orientation = Orientation.Vertical }, this.Wide());
        Label(_keyPart, "API key");
        _keyPart.AddView(_key = Field(InputTypes.ClassText | InputTypes.TextVariationPassword), this.Wide());
        _keyPart.AddView(_keyNote = Note("Encrypted on this phone. The provider bills you for usage, separately from any chat subscription."), this.Wide(top: 6));
        _keyPart.AddView(_getKey = this.Push("Get a key", () => { if (_shown.KeyPage is { } page) Open(new Intent(Intent.ActionView, Android.Net.Uri.Parse(page))); }), this.Wide(top: 8));
        Label(your, "Model");
        your.AddView(_model = Field(InputTypes.ClassText | InputTypes.TextVariationVisiblePassword), this.Wide());
        your.AddView(_modelNote = Note("It has to be able to see images and use tools."), this.Wide(top: 6));
        your.AddView(_loadModels = this.Push("Check key and list models", LoadModels), this.Wide(top: 8));
        your.AddView(_connection = new LinearLayout(this) { Orientation = Orientation.Vertical }, this.Wide());
        Label(_connection, "Web address");
        _connection.AddView(_address = Field(InputTypes.ClassText | InputTypes.TextVariationUri), this.Wide());
        Label(_connection, "How the model gives positions");
        _connection.AddView(_coordinates = Choice(["Pixels (Claude, GPT and most others)", "0 to 1000 grid (Gemini, Qwen)"]), this.Wide());
        _connection.AddView(Note("If taps land in the wrong place, try the other one."), this.Wide(top: 6));

        ai.AddView(this.Words("What gets sent", 14, bold: true), this.Wide(top: 10));
        ai.AddView(this.Words("During a task, screenshots of whatever is on your screen go to the AI you chose, along with your messages. Close anything private first, and don't use it for banking. Your voice is turned into text by your phone's own speech recognition, on the phone where that's possible. Otherwise the company that provides it, usually Google, hears it. Chats are saved on this phone only. If you go on with an old one, the AI gets what was said in it again.", 14, Resource.Color.text_quiet), this.Wide(top: 4));

        // Before that, there's no way to have speech recognition listen to another one.
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            var hears = Card(voice, "Microphone");
            _microphone = Pick(hears, "Listen with", Array.Empty<string>(), () => _microphones.FindIndex(m => m.Key == _settings.Microphone), at => _settings.Microphone = _microphones[at].Key);
            ListMicrophones(_settings.Microphone);
            hears.AddView(Note("For Live and for giving it a task by voice. If the one you choose isn't connected, the phone chooses. A Bluetooth one takes a second to start listening, and music on it sounds like a phone call until it stops."), this.Wide(top: 6));
            _plugs = new Plugs(() => ListMicrophones(_microphones[Math.Max(0, _microphone.SelectedItemPosition)].Key));
            ((AudioManager)GetSystemService(AudioService)!).RegisterAudioDeviceCallback(_plugs, null);
        }

        var live = Card(voice, "Live");
        live.AddView(Note("A conversation that goes on until you end it. Tap the microphone, or the light, so that it can't hear you, and again to talk. It stays muted until you do. To end it, go back, pull the pill down, or say \u201cstop\u201d."), this.Wide());
        Toggle(live, "Say answers out loud", "You also get captions as it talks. When this is off, you only read them, and it goes on listening.", () => _settings.LiveTalks, on => _settings.LiveTalks = on);
        Toggle(live, "Show what you say", "Your words appear as you say them, and stay until it answers.", () => _settings.LiveShowsWords, on => _settings.LiveShowsWords = on);
        Toggle(live, "Interrupt it by talking", "The microphone then stays on while it talks. This works best with headphones. On the loudspeaker, it may now and then hear itself and stop. When this is off, tap the light to interrupt.", () => _settings.LiveInterrupts, on => _settings.LiveInterrupts = on);
        Toggle(live, "Auto-mute after each answer", "It only listens again once you unmute it.", () => _settings.LiveMutesAfterAnswer, on => _settings.LiveMutesAfterAnswer = on);
        Pick(live, "Auto-mute when nobody talks", [(0, "Never"), (5, "After 5 seconds"), (10, "After 10 seconds"), (20, "After 20 seconds"), (30, "After 30 seconds")], () => _settings.LiveMuteSeconds, value => _settings.LiveMuteSeconds = value);
        Pick(live, "End Live", [(1, "After 1 quiet minute"), (3, "After 3 quiet minutes"), (10, "After 10 quiet minutes"), (0, "Only when I end it")], () => _settings.LiveEndsAfterMinutes, value => _settings.LiveEndsAfterMinutes = value);
        live.AddView(Note("Your screen stays on until then, also while it's muted."), this.Wide(top: 6));
        Toggle(live, "Pause music and videos", "For as long as Live is open.", () => _settings.LivePausesSounds, on => _settings.LivePausesSounds = on);

        var aloud = Card(voice, "Reading out loud");
        Pick(aloud, "Read answers in the panel", ["When I tap Listen", "When I asked by talking", "Always"], () => (int)_settings.ReadsAloud, at => _settings.ReadsAloud = (ReadsAloud)at);
        aloud.AddView(Note("This is outside of Live, which has its own switch above."), this.Wide(top: 6));
        (int Value, string Name)[] speeds = [(75, "Slower"), (100, "Usual"), (125, "Faster"), (150, "A lot faster")];
        var speed = Pick(aloud, "Talking speed", speeds, () => _settings.TalkingSpeed, value => _settings.TalkingSpeed = value);
        aloud.AddView(this.Push("Hear it", () =>
        {
            if (_sample is null)
            {
                _sample = new Speaker(this);
                _sample.Failed += Tell;
            }
            _sample.Speed = speeds[speed.SelectedItemPosition].Value / 100f;
            _sample.Say("This is how fast I'll talk to you.");
        }), this.Wide(top: 8));

        var microphone = Card(voice, "Listening");
        microphone.AddView(Note("For giving it a task by voice, outside of Live. While the microphone is on, it's shown in red, in the panel and in the strip at the top. Tap it there to mute it."), this.Wide());
        Toggle(microphone, "Stop after one task", "The microphone turns off as soon as you've said what to do. When this is off, it stays on during the task, so that you can add something or say stop.", () => _settings.ListensOnce, on => _settings.ListensOnce = on);
        Pick(microphone, "Turn the microphone off", [(10, "After 10 quiet seconds"), (20, "After 20 quiet seconds"), (40, "After 40 quiet seconds"), (60, "After 1 quiet minute")], () => _settings.MicrophoneSeconds, value => _settings.MicrophoneSeconds = value);

        var works = Card(tasks, "How it works");
        Pick(works, "Speed", ["Deliberate: thinks more, easier to follow", "Balanced", "Fast: thinks less, moves quickly"], () => (int)_settings.Speed, at => _settings.Speed = (Speed)at);
        Pick(works, "When you touch the screen", [(0, "Pause until I tap Carry on"), (3, "Carry on after 3 seconds"), (10, "Carry on after 10 seconds")], () => _settings.ResumeAfterSeconds, value => _settings.ResumeAfterSeconds = value);
        Pick(works, "Stop and check with me", [(25, "After 25 steps"), (50, "After 50 steps"), (100, "After 100 steps"), (200, "After 200 steps")], () => _settings.MostSteps, value => _settings.MostSteps = value);
        works.AddView(Note("In a step, it looks at the screen and does the next thing. Fewer steps cost less if it gets stuck."), this.Wide(top: 6));
        var controls = Card(tasks, "Phone controls");
        controls.AddView(Note("Cloudive sets timers, alarms, volume, the flashlight and music directly, without tapping through menus. Android wants you to allow these two yourself. Without them, it uses the screen."), this.Wide());
        controls.AddView(_allowDisplay = this.Push("", () => Open(new Intent(Android.Provider.Settings.ActionManageWriteSettings, Android.Net.Uri.FromParts("package", PackageName, null)))), this.Wide(top: 10));
        controls.AddView(_allowQuiet = this.Push("", () => Open(new Intent(Android.Provider.Settings.ActionNotificationPolicyAccessSettings))), this.Wide(top: 8));
        var asks = Card(tasks, "Ask first");
        Label(asks, "Always ask before tapping buttons that say");
        asks.AddView(_askBefore = Field(InputTypes.ClassText | InputTypes.TextFlagMultiLine), this.Wide());
        asks.AddView(Note("Words or phrases, separated by commas. The AI is also told to ask before anything with lasting effects."), this.Wide(top: 6));
        var free = Card(tasks, "Unrestricted mode");
        free.AddView(Note("Cloudive then does what you ask without checking first, also when that sends, buys or deletes something. You can still stop it, or touch the screen to take over. Turning it on takes your fingerprint, or your phone's PIN, pattern or password. It turns itself off when your phone locks, and after an hour."), this.Wide());
        free.AddView(_unrestricted = this.Push("", () =>
        {
            if (CloudiveService.Current is { Unrestricted: true } service) service.TurnUnrestrictedOff();
            else Open(new Intent(this, typeof(ProofActivity)));
            ShowUnrestricted();
        }), this.Wide(top: 10));
        free.AddView(Note("It can get things wrong, and what it reads on a page or in a message can mislead it. Nobody checks its steps while this is on."), this.Wide(top: 8));
        var standing = Card(tasks, "Standing instructions");
        standing.AddView(_instructions = Field(InputTypes.ClassText | InputTypes.TextFlagMultiLine | InputTypes.TextFlagCapSentences), this.Wide(top: 6));
        _instructions.ContentDescription = "Standing instructions";
        standing.AddView(Note("For example: use Firefox, not Chrome. Reply to messages in Spanish."), this.Wide(top: 6));

        var kept = Card(chats, "Your chats");
        int[] days = [7, 30, 90, 0];
        Pick(kept, "Save them on this phone", ["For 7 days", "For 30 days", "For 90 days", "Until I delete them", "No, and delete all saved ones"],
            () => _settings.KeepsChats ? Closest(days, _settings.KeepChatsDays) : days.Length,
            at =>
            {
                _settings.KeepsChats = at < days.Length;
                if (!_settings.KeepsChats)
                {
                    Chats.Clear();
                    return;
                }
                _settings.KeepChatsDays = days[at];
                Chats.Tidy();
            });
        kept.AddView(Note("Each message is deleted that long after it was sent, except in chats you pin. If you choose fewer days, older ones are deleted as soon as you save."), this.Wide(top: 6));
        Pick(kept, "Start a new chat", [(-1, "Every time I open the panel"), (5, "After 5 quiet minutes"), (15, "After 15 quiet minutes"), (30, "After 30 quiet minutes"), (60, "After 1 quiet hour"), (180, "After 3 quiet hours"), (480, "After 8 quiet hours"), (0, "Only when I ask for one")], () => _settings.NewChatAfterMinutes, value => _settings.NewChatAfterMinutes = value);
        kept.AddView(Note("The next time you open the panel. The old one stays in your chats, where you can go on with it."), this.Wide(top: 6));
        kept.AddView(this.Push("Open your chats", () => StartActivity(new Intent(this, typeof(ChatActivity)))), this.Wide(top: 10));

        var whole = new FrameLayout(this);
        whole.AddView(_sky = new SkyHeader(this), new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, this.Dp(230)));
        var scroll = _scroll = new ScrollView(this) { FillViewport = true, VerticalScrollBarEnabled = false };
        scroll.SetClipToPadding(false);
        scroll.AddView(page);
        whole.AddView(scroll, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        // Behind the clock and the battery, once there's something else scrolling under them.
        _strip = new View(this) { Alpha = 0 };
        _strip.SetBackgroundColor(this.Paint(Resource.Color.haze));
        whole.AddView(_strip, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0));
        whole.AddView(_bar = TabBar(), new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, this.Dp(BarHeight)));
        _save = this.Push("Save changes", Save, primary: true);
        _save.Elevation = this.Dp(8);
        _save.OutlineProvider = ViewOutlineProvider.Background;
        _save.Visibility = ViewStates.Invisible;
        whole.AddView(_save, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, this.Dp(54), GravityFlags.Bottom));
        scroll.ScrollChange += (_, e) =>
        {
            _sky.TranslationY = -e.ScrollY;
            _sky.SetScrolled(e.ScrollY);
            _strip.Alpha = Math.Clamp((e.ScrollY - this.Dp(20)) / (float)this.Dp(50), 0, 1);
            PlaceBar();
        };
        page.LayoutChange += (_, _) => PlaceBar();
        // From Android 15 on it always is.
        if (!OperatingSystem.IsAndroidVersionAtLeast(35)) Window!.SetDecorFitsSystemWindows(false);
        whole.SetOnApplyWindowInsetsListener(new Insetter(scroll, _sky, _strip, _save, _bar, PlaceBar));
        SetContentView(whole);
        title.Arrive(0, 30);

        // The page starts over when the phone goes from day to night, and what's been entered shouldn't be lost.
        var before = LastNonConfigurationInstance as Unsaved;
        foreach (var (id, key) in before?.Keys ?? []) _keys[id] = key;
        foreach (var (id, entered) in before?.Entered ?? []) _entered[id] = entered;
        var first = _settings.Providers.FirstOrDefault(p => p.Id == before?.Shown) ?? _settings.Provider;
        _provider.SetSelection(_settings.Providers.IndexOf(first), false);
        ShowProvider(first);
        _provider.ItemSelected += (_, e) =>
        {
            if (_settings.Providers[e.Position] == _shown) return;
            KeepEntered();
            ShowProvider(_settings.Providers[e.Position]);
            NoticeChanges();
        };
        _askBefore.Text = before?.AskBefore ?? _settings.AskBefore;
        _instructions.Text = before?.Instructions ?? _settings.CustomInstructions;
        for (var i = 0; i < _choices.Count; i++) _choices[i].Show(before?.Choices[i] ?? _choices[i].Saved());
        foreach (var field in new[] { _key, _model, _address, _askBefore, _instructions }) field.TextChanged += (_, _) => NoticeChanges();
        _coordinates.ItemSelected += (_, _) => NoticeChanges();
        _filled = true;
        NoticeChanges();
        Select(before?.Tab ?? FirstTab);
        if (before is not null) scroll.Post(() => scroll.ScrollTo(0, before.Scrolled));
        AskIfWanted(Intent);
    }

    /// <summary>What there is to do, if it isn't all set up yet.</summary>
    private Tab FirstTab => TurnedOn() && !_settings.Ready ? Tab.AI : Tab.General;

    // ----- the tabs

    private const int BarHeight = 56;

    private FrameLayout TabBar()
    {
        var bar = new FrameLayout(this);
        // Once it's at the top, the page scrolls away under it.
        bar.AddView(_barBack = new View(this) { Alpha = 0 }, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _barBack.SetBackgroundColor(this.Paint(Resource.Color.haze));
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        row.SetPadding(this.Dp(13), 0, this.Dp(13), 0);
        foreach (var tab in Enum.GetValues<Tab>())
        {
            var button = _tabs[(int)tab] = this.Push(tab.ToString(), () => Select(tab));
            button.SetTextSize(Android.Util.ComplexUnitType.Sp, 14);
            button.SetPadding(this.Dp(10), 0, this.Dp(10), 0);
            button.SetMinWidth(0);
            button.SetMinimumWidth(0);
            button.SetSingleLine(true);
            // They share what's left of the width. With large text there may be none, and then they scroll.
            row.AddView(button, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, this.Dp(44), 1) { LeftMargin = this.Dp(3), RightMargin = this.Dp(3) });
        }
        var slide = new HorizontalScrollView(this) { HorizontalScrollBarEnabled = false, FillViewport = true };
        slide.AddView(row, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.MatchParent));
        bar.AddView(slide, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        return bar;
    }

    private void Select(Tab tab)
    {
        _tab = tab;
        if (CurrentFocus is EditText field)
        {
            ((Android.Views.InputMethods.InputMethodManager)GetSystemService(InputMethodService)!).HideSoftInputFromWindow(field.WindowToken, Android.Views.InputMethods.HideSoftInputFlags.None);
            field.ClearFocus();
        }
        foreach (var each in Enum.GetValues<Tab>())
        {
            var (button, chosen) = (_tabs[(int)each], each == tab);
            button.Selected = chosen;
            button.SetTextColor(this.Paint(chosen ? Resource.Color.on_sky : Resource.Color.text));
            button.Background = this.Pressable(this.Rounded(chosen ? Resource.Color.sky : Resource.Color.surface, 26), 26);
            _pages[(int)each].Show(chosen);
        }
        var page = _pages[(int)tab];
        for (var i = 0; i < page.ChildCount; i++) page.GetChildAt(i)!.Arrive(40 * Math.Min(i, 5), 24);
        // From the top of it, without the tabs going anywhere if there's enough below them.
        if (_scroll.ScrollY > _barPlace.Top) _scroll.ScrollTo(0, _barPlace.Top);
        _tabs[(int)tab].Post(() => _tabs[(int)tab].RequestRectangleOnScreen(new Rect(0, 0, _tabs[(int)tab].Width, 1)));
    }

    /// <summary>Has the tabs go along with the page, but no further than the top of the screen.</summary>
    private void PlaceBar()
    {
        var place = _scroll.PaddingTop + _barPlace.Top - _scroll.ScrollY;
        _bar.TranslationY = Math.Max(_scroll.PaddingTop, place);
        _barBack.Alpha = Math.Clamp((_scroll.PaddingTop + this.Dp(20) - place) / (float)this.Dp(20), 0, 1);
    }

    /// <summary>What's on the page and hasn't been saved, for the page that replaces this one.</summary>
    private sealed class Unsaved : Java.Lang.Object
    {
        public required Dictionary<string, string> Keys { get; init; }
        public required Dictionary<string, ProviderSettings> Entered { get; init; }
        public required string Shown { get; init; }
        public required string AskBefore { get; init; }
        public required string Instructions { get; init; }
        public required int[] Choices { get; init; }
        public required Tab Tab { get; init; }
        public required int Scrolled { get; init; }
    }

    public override Java.Lang.Object OnRetainNonConfigurationInstance()
    {
        KeepEntered();
        return new Unsaved
        {
            Keys = _keys, Entered = _entered, Shown = _shown.Id, AskBefore = _askBefore.Text ?? "", Instructions = _instructions.Text ?? "",
            Choices = [.. _choices.Select(c => c.Shown())], Tab = _tab, Scrolled = _scroll.ScrollY,
        };
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        if (intent?.HasCategory(Intent.CategoryLauncher) == true && _settings.Ready && TurnedOn() && !Changed())
        {
            StartActivity(new Intent(this, typeof(ChatActivity)));
            Finish();
            return;
        }
        // Such as from the panel, when it has no AI yet.
        if (TurnedOn() && !_settings.Ready) Select(Tab.AI);
        AskIfWanted(intent);
    }

    protected override void OnPause()
    {
        _sample?.Hush();
        base.OnPause();
    }

    protected override void OnResume()
    {
        base.OnResume();
        if (IsFinishing) return;
        _allowDisplay.Text = PhoneSystem.ChangesDisplay(this) ? "Brightness and auto-rotate: allowed" : "Allow brightness and auto-rotate";
        _allowQuiet.Text = PhoneSystem.ChangesQuiet(this) ? "Do Not Disturb and silent: allowed" : "Allow Do Not Disturb and silent";
        ShowUnrestricted();
        var on = CloudiveService.Current is not null;
        ShowSetup(on);
        // Android connects the service a moment after it's turned on.
        if (!on) new Handler(MainLooper!).PostDelayed(() => { if (!IsDestroyed) ShowSetup(CloudiveService.Current is not null); }, 900);
    }

    protected override void OnDestroy()
    {
        _closed.Cancel();
        _sample?.Dispose();
        if (_plugs is not null) ((AudioManager)GetSystemService(AudioService)!).UnregisterAudioDeviceCallback(_plugs);
        base.OnDestroy();
    }

    /// <summary>Shows the microphones there are now.</summary>
    /// <param name="chosen">Which one is chosen here, saved or not.</param>
    private void ListMicrophones(string chosen)
    {
        var now = Mic.Choices(ChosenMicrophone.There(this), chosen, _settings.Microphone);
        if (now.SequenceEqual(_microphones)) return;
        _microphones = now;
        _microphone.Adapter = new Options(this, _microphone, [.. now.Select(m => m.Title)]);
        _microphone.SetSelection(now.FindIndex(m => m.Key == chosen));
    }

    /// <summary>Says when something with a microphone is connected or taken away.</summary>
    private sealed class Plugs(Action changed) : AudioDeviceCallback
    {
        public override void OnAudioDevicesAdded(AudioDeviceInfo[]? addedDevices) => changed();
        public override void OnAudioDevicesRemoved(AudioDeviceInfo[]? removedDevices) => changed();
    }

    private void ShowUnrestricted()
    {
        var on = CloudiveService.Current?.Unrestricted == true;
        _unrestricted.Text = on ? "On. Tap to turn it off" : "Turn it on";
        _unrestricted.SetTextColor(this.Paint(on ? Resource.Color.on_sky : Resource.Color.text));
        _unrestricted.Background = this.Pressable(this.Rounded(on ? Resource.Color.coral : Resource.Color.haze, 26), 26);
    }

    private void ShowSetup(bool on)
    {
        _state.Text = !on ? "Not turned on yet" : _settings.Ready ? "On, and ready when you are" : "On, but it still needs an AI";
        _icon.Show(on && _settings.Ready ? Weather.Sunny : Weather.Calm);
        var was = _open.Visibility == ViewStates.Visible;
        _setup.Show(!on);
        _open.Show(on);
        _next.Show(on && !_settings.Ready);
        _floating.Show(FloatingButton());
        var assistant = GetSystemService(RoleService) is RoleManager roles && roles.IsRoleAvailable(RoleManager.RoleAssistant) && roles.IsRoleHeld(RoleManager.RoleAssistant);
        _assistNote.Text = assistant
            ? "Hold it down. If that does something else, look for the power or side button in your phone's settings, and have holding it open the digital assistant."
            : "Hold it down, once you've made Cloudive your phone's digital assistant app. It takes the place of the one you have now, such as Gemini.";
        _setAssist.Show(!assistant);
        if (on && !was) _open.Arrive(80, 30);
    }

    /// <summary>Whether Android's own floating button is what opens Cloudive.</summary>
    private bool FloatingButton()
    {
        try
        {
            // Before Android 15, this also held what the two-finger swipe opens.
            return OperatingSystem.IsAndroidVersionAtLeast(35) && Android.Provider.Settings.Secure.GetString(ContentResolver, "accessibility_button_targets")?.Contains(PackageName!) == true;
        }
        // Not every phone lets an app read this.
        catch (Java.Lang.SecurityException) { return false; }
    }

    private bool Changed()
    {
        return _shown.Id != _settings.Provider.Id
            || _settings.Providers.Any(p => (p == _shown ? Entered() : _entered.GetValueOrDefault(p.Id)) is { } e && (e.Model != p.Model || e.BaseUrl != p.BaseUrl || e.Coordinates != p.Coordinates))
            || _settings.Providers.Any(p => (p == _shown && !ThroughPc(p) ? _key.Text?.Trim() : _keys.GetValueOrDefault(p.Id)) is { } key && key != SavedKey(p))
            || _settings.AskBefore != (_askBefore.Text?.Trim() ?? "") || _settings.CustomInstructions != (_instructions.Text?.Trim() ?? "")
            || _choices.Any(c => c.Shown() != c.Saved());
    }

    /// <summary>The Save button is only there while there's something to save.</summary>
    private void NoticeChanges()
    {
        if (_filled) ShowLook();
        if (!_filled || Changed() == _saveThere) return;
        _saveThere = !_saveThere;
        _save.Animate()!.Cancel();
        if (_saveThere)
        {
            if (_save.Visibility != ViewStates.Visible) (_save.TranslationY, _save.Alpha) = (this.Dp(90), 0);
            _save.Visibility = ViewStates.Visible;
            _save.Animate()!.TranslationY(0)!.Alpha(1)!.SetDuration(Motion.In)!.SetInterpolator(Motion.Spring)!.Start();
        }
        else _save.Animate()!.TranslationY(this.Dp(90))!.Alpha(0)!.SetDuration(Motion.Out)!.SetInterpolator(Motion.Leave)!
            .WithEndAction(new Java.Lang.Runnable(() => _save.Visibility = ViewStates.Invisible))!.Start();
    }

    // ----- pieces of the page

    private LinearLayout Card(LinearLayout page, string heading)
    {
        var card = new LinearLayout(this) { Orientation = Orientation.Vertical, Background = this.Rounded(Resource.Color.surface, 32, Resource.Color.line) };
        card.SetPadding(this.Dp(18), this.Dp(16), this.Dp(18), this.Dp(18));
        card.AddView(this.Words(heading, 18, bold: true), this.Wide(bottom: 6));
        page.AddView(card, this.Wide(bottom: 14));
        return card;
    }

    private void Step(int number, string what)
    {
        var step = new LinearLayout(this) { Orientation = Orientation.Horizontal, BaselineAligned = false };
        var badge = this.Words(number.ToString(), 14, Resource.Color.on_sky, bold: true);
        badge.Gravity = GravityFlags.Center;
        badge.Background = this.Rounded(Resource.Color.sky, UI.Look.Circle);
        step.AddView(badge, new LinearLayout.LayoutParams(this.Dp(26), this.Dp(26)) { RightMargin = this.Dp(12) });
        step.AddView(this.Words(what), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { TopMargin = this.Dp(2) });
        _setup.AddView(step, this.Wide(top: 8, bottom: 2));
    }

    /// <summary>One of the ways to open Cloudive.</summary>
    private LinearLayout Way(string name, string how)
    {
        var way = new LinearLayout(this) { Orientation = Orientation.Vertical, Background = this.Rounded(Resource.Color.haze, 20) };
        way.SetPadding(this.Dp(14), this.Dp(10), this.Dp(14), this.Dp(11));
        way.AddView(this.Words(name, 15, bold: true));
        way.AddView(Note(how));
        _open.AddView(way, this.Wide(top: 8));
        return way;
    }

    private void Label(LinearLayout card, string text) => card.AddView(this.Words(text, 14, bold: true), this.Wide(top: 16, bottom: 6));

    private TextView Note(string text) => this.Words(text, 13, Resource.Color.text_quiet);

    private EditText Field(InputTypes type)
    {
        var field = new EditText(this) { InputType = type, Background = this.Rounded(Resource.Color.surface, 18, Resource.Color.field_line) };
        field.SetTextSize(Android.Util.ComplexUnitType.Sp, 15);
        field.SetTextColor(this.Paint(Resource.Color.text));
        field.Matching();
        field.SetPadding(this.Dp(12), this.Dp(11), this.Dp(12), this.Dp(11));
        if ((type & InputTypes.TextFlagMultiLine) != 0)
        {
            field.SetMinLines(2);
            field.SetMaxLines(8);
            field.Gravity = GravityFlags.Top;
        }
        // Password fields otherwise switch to a typewriter font.
        field.SetTypeface(Typeface.Default, TypefaceStyle.Normal);
        return field;
    }

    private Spinner Choice(IEnumerable<string> options)
    {
        var spinner = new Spinner(this);
        spinner.Adapter = new Options(this, spinner, options.ToArray());
        spinner.LayoutChange += (_, e) => { if (spinner.DropDownWidth != e.Right - e.Left) spinner.DropDownWidth = e.Right - e.Left; };
        var down = GetDrawable(Resource.Drawable.ic_down)!.Mutate();
        down.SetTint(this.Paint(Resource.Color.text_quiet));
        var arrow = new InsetDrawable(down, 0, 0, this.Dp(12), 0);
        var back = new LayerDrawable([this.Rounded(Resource.Color.surface, 18, Resource.Color.field_line), arrow]);
        back.SetLayerGravity(1, GravityFlags.End | GravityFlags.CenterVertical);
        spinner.Background = back;
        spinner.SetPadding(0, 0, this.Dp(34), 0);
        spinner.SetPopupBackgroundDrawable(this.Rounded(Resource.Color.surface, 22, Resource.Color.line));
        spinner.DropDownVerticalOffset = this.Dp(50);
        spinner.SetMinimumHeight(this.Dp(48));
        return spinner;
    }

    /// <summary>A setting with a few options, with what it's about above it.</summary>
    /// <param name="saved">The place of the one that's saved.</param>
    private Spinner Pick(LinearLayout card, string label, string[] options, Func<int> saved, Action<int> save)
    {
        Label(card, label);
        var spinner = Choice(options);
        spinner.ContentDescription = label;
        card.AddView(spinner, this.Wide());
        spinner.ItemSelected += (_, _) => NoticeChanges();
        _choices.Add(new Setting(() => spinner.SelectedItemPosition, at => spinner.SetSelection(Math.Min(at, spinner.Count - 1)), saved, save));
        return spinner;
    }

    /// <summary>The same for a number, such as of seconds.</summary>
    private Spinner Pick(LinearLayout card, string label, (int Value, string Name)[] options, Func<int> saved, Action<int> save)
    {
        int[] values = [.. options.Select(o => o.Value)];
        return Pick(card, label, [.. options.Select(o => o.Name)], () => Closest(values, saved()), at => save(values[at]));
    }

    /// <summary>The place of a number, or of the nearest there is. 0 stands for never, so nothing is near that.</summary>
    private static int Closest(int[] values, int value) =>
        Array.IndexOf(values, value) is >= 0 and var found ? found : Array.IndexOf(values, values.Where(v => v != 0).MinBy(v => Math.Abs(v - value)));

    /// <summary>A setting that's on or off. All of it can be tapped.</summary>
    private void Toggle(LinearLayout card, string title, string note, Func<bool> saved, Action<bool> save)
    {
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        row.SetMinimumHeight(this.Dp(48));
        var words = new LinearLayout(this) { Orientation = Orientation.Vertical };
        words.AddView(this.Words(title, 14, bold: true));
        words.AddView(Note(note), this.Wide(top: 2));
        row.AddView(words, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { RightMargin = this.Dp(12) });
        // Its state shouldn't be put back by Android, which tells views apart by an ID that these don't have.
        var toggle = new Switch(this) { ContentDescription = title, SaveEnabled = false };
        ColorStateList Either(int on, int off) => new([[Android.Resource.Attribute.StateChecked], []], [this.Paint(on), this.Paint(off)]);
        (toggle.TrackTintList, toggle.ThumbTintList) = (Either(Resource.Color.sky, Resource.Color.text_quiet), Either(Resource.Color.sky, Resource.Color.field_line));
        row.AddView(toggle);
        row.Click += (_, _) => toggle.Toggle();
        // Screen readers get to the switch itself.
        row.ImportantForAccessibility = ImportantForAccessibility.No;
        toggle.CheckedChange += (_, _) => NoticeChanges();
        card.AddView(row, this.Wide(top: 14));
        _choices.Add(new Setting(() => toggle.Checked ? 1 : 0, at => toggle.Checked = at == 1, () => saved() ? 1 : 0, at => save(at == 1)));
    }

    /// <summary>The colors to choose from, as a row of dots.</summary>
    /// <returns>Which one is chosen now.</returns>
    private Func<Accent> Swatches(LinearLayout card)
    {
        (Accent Accent, string Name)[] all = [.. Style.Accents.Select(a => (a.Accent, a.Name))];
        if (Style.HasWallpaper) all = [.. all, (Accent.Wallpaper, "From your wallpaper")];
        Label(card, "Color");
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        var chosen = -1;
        var dots = new View[all.Length];
        var name = Note("");
        void Choose(int at)
        {
            if (chosen == at) return;
            chosen = at;
            name.Text = all[at].Name;
            for (var i = 0; i < dots.Length; i++)
            {
                var color = Style.Of(Shades.Phone, all[i].Accent, 100, 100, 100, BallMoves.Usual).Paint(this, Resource.Color.sky);
                var dot = this.Rounded(Resource.Color.surface, UI.Look.Circle);
                dot.SetColor(color);
                // The chosen one has a ring around it.
                var ring = this.Rounded(Resource.Color.surface, UI.Look.Circle);
                if (i == at) ring.SetStroke(this.Dp(2.5), color);
                var both = new LayerDrawable([ring, dot]);
                var inside = this.Dp(i == at ? 6 : 4);
                both.SetLayerInset(1, inside, inside, inside, inside);
                dots[i].Background = new InsetDrawable(both, this.Dp(1), this.Dp(3.5), this.Dp(1), this.Dp(3.5));
                // A background brings its own.
                dots[i].SetPadding(this.Dp(12.5), this.Dp(15), this.Dp(12.5), this.Dp(15));
                dots[i].Selected = i == at;
            }
            NoticeChanges();
        }
        for (var i = 0; i < all.Length; i++)
        {
            var at = i;
            var dot = new ImageButton(this) { ContentDescription = all[i].Name, TooltipText = all[i].Name };
            if (all[i].Accent == Accent.Wallpaper) dot.SetImageResource(Resource.Drawable.ic_picture);
            dot.ImageTintList = ColorStateList.ValueOf(this.Paint(Resource.Color.on_sky));
            dot.SetScaleType(ImageView.ScaleType.FitCenter);
            dot.Click += (_, _) => Choose(at);
            row.AddView(dots[i] = dot.Yields(0.88f), new LinearLayout.LayoutParams(this.Dp(43), this.Dp(48)));
        }
        var slide = new HorizontalScrollView(this) { HorizontalScrollBarEnabled = false };
        slide.AddView(row);
        card.AddView(slide, this.Wide());
        card.AddView(name, this.Wide(top: 2));
        int Place(Accent accent) => Math.Max(0, Array.FindIndex(all, a => a.Accent == accent));
        _choices.Add(new Setting(() => chosen, Choose, () => Place(_settings.Accent), at => _settings.Accent = all[at].Accent));
        return () => all[Math.Max(0, chosen)].Accent;
    }

    /// <summary>Shows what Cloudive would look like with what's chosen, before it's saved.</summary>
    private void ShowLook()
    {
        if (_chosen() is var style && style == _liked) return;
        _liked = style;
        var look = style.On(this);
        _likeThis.RemoveAllViews();
        var all = new LinearLayout(look) { Orientation = Orientation.Vertical, Background = look.Rounded(Resource.Color.haze, 32, Resource.Color.line) };
        all.SetPadding(look.Dp(14), look.Dp(8), look.Dp(14), look.Dp(14));
        LinearLayout Panel(double top)
        {
            var panel = new LinearLayout(look) { Orientation = Orientation.Vertical, Background = look.Rounded(Resource.Color.surface, UI.Look.PanelCorner, Resource.Color.line) };
            panel.SetPadding(look.Dp(18), look.Dp(12), look.Dp(12), look.Dp(12));
            all.AddView(panel, look.Wide(top: top));
            return panel;
        }
        var live = new FrameLayout(look);
        var across = look.Ball() * 9 / 20;
        live.AddView(new Orb(look) { Pretends = true }, new FrameLayout.LayoutParams(across, across, GravityFlags.Center));
        all.AddView(live, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, look.Dp(126)));
        var bar = new LiveBar(look, shield: true) { Background = look.Rounded(Resource.Color.surface, UI.Look.PanelCorner, Resource.Color.line) };
        bar.SetPadding(look.Dp(5), look.Dp(3), look.Dp(5), look.Dp(3));
        bar.Show(on: true, muted: false);
        all.AddView(bar, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { Gravity = GravityFlags.CenterHorizontal });
        var answer = Panel(14);
        answer.AddView(look.Words("Answer", 17, bold: true));
        answer.AddView(look.Words("Dry until six, with a light breeze.", look.Reads(16)), look.Wide(top: 6, bottom: 12));
        answer.AddView(look.Push("Reply", () => { }, primary: true), look.Wide());
        var prompt = Panel(10);
        prompt.Orientation = Orientation.Horizontal;
        prompt.SetGravity(GravityFlags.CenterVertical);
        prompt.AddView(look.Words("Will it rain today?", look.Reads(17)), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        prompt.AddView(look.Round(Resource.Drawable.ic_send, "Send", () => { }, Resource.Color.on_sky, Resource.Color.sky));
        _likeThis.AddView(all);
        // The same again where that's chosen, because the one at the top has been scrolled away by then.
        _ballLikeThis.RemoveAllViews();
        _ballLikeThis.Background = look.Rounded(Resource.Color.haze, 24);
        var wide = look.Ball() * 7 / 10;
        _ballLikeThis.AddView(new Orb(look) { Pretends = true }, new FrameLayout.LayoutParams(wide, wide, GravityFlags.Center));
        _ballLikeThis.LayoutParameters!.Height = look.Dp(196);
    }

    /// <summary>Something to look at, with nothing in it to press.</summary>
    private sealed class Untouched(Context context) : FrameLayout(context)
    {
        public override bool OnInterceptTouchEvent(MotionEvent? e) => true;
    }

    /// <summary>What a dropdown shows. The chosen one is marked in the list.</summary>
    private sealed class Options(Context context, Spinner spinner, string[] options) : ArrayAdapter<string>(context, 0, options)
    {
        private TextView Row(int position, View? old)
        {
            var row = old as TextView ?? Context.Words("");
            row.Text = GetItem(position);
            row.SetMinHeight(Context.Dp(48));
            row.Gravity = GravityFlags.CenterVertical;
            row.SetPadding(Context.Dp(14), Context.Dp(10), Context.Dp(14), Context.Dp(10));
            return row;
        }

        public override View GetView(int position, View? convertView, ViewGroup parent) => Row(position, convertView);

        public override View GetDropDownView(int position, View? convertView, ViewGroup? parent)
        {
            var row = Row(position, convertView);
            var chosen = spinner.SelectedItemPosition == position;
            row.SetTextColor(Context.Paint(chosen ? Resource.Color.sky : Resource.Color.text));
            return row;
        }
    }

    // ----- the AI

    private void KeepEntered()
    {
        _entered[_shown.Id] = Entered();
        // The PC's is kept as soon as it's paired, and there's nothing to type.
        if (!ThroughPc(_shown)) _keys[_shown.Id] = _key.Text?.Trim() ?? "";
    }

    private readonly Dictionary<string, string> _saved = [];

    /// <summary>Reading a key takes the phone a moment, so each is only read once.</summary>
    private string SavedKey(ProviderSettings provider) => _saved.TryGetValue(provider.Id, out var key) ? key : _saved[provider.Id] = PhoneSettings.GetKey(provider);

    private static bool ThroughPc(ProviderSettings provider) => provider.Protocol == Protocol.ClaudeCode;

    private void ShowPc()
    {
        var pc = PcLink.Read(PhoneSettings.GetKey(_shown));
        _pcNote.Text = pc is null
            ? "Uses the Claude Code on your PC, however it's signed in there, so this phone doesn't need a key. On the PC, open Cloudive's settings, find Your phone and choose Connect a phone. Then enter what it shows."
            : $"Connected to {pc.Name}. That PC has to be on, with Cloudive open. Away from home, it also takes a VPN such as Tailscale on both.";
        _pairing.Show(pc is null);
        _unpair.Show(pc is not null);
        _loadModels.Show(pc is not null);
    }

    private async void Pair()
    {
        var (provider, address, code) = (_shown, _pcAddress.Text ?? "", _pcCode.Text ?? "");
        _pair.Enabled = false;
        _pair.Text = "Connecting…";
        try
        {
            var name = Android.Provider.Settings.Global.GetString(ContentResolver, Android.Provider.Settings.Global.DeviceName) ?? Build.Model ?? "Phone";
            var pc = await Task.Run(() => PcLink.PairAsync(address, code, name, _closed.Token));
            _settings.ActiveProvider = provider.Id;
            _settings.Keep(provider, pc);
            CloudiveService.Current?.OnSettingsSaved();
            if (IsDestroyed) return;
            _pcCode.Text = "";
            if (_shown == provider) ShowPc();
            NoticeChanges();
            ShowSetup(CloudiveService.Current is not null);
            Toast.MakeText(this, $"Connected to {pc.Name}", ToastLength.Long)!.Show();
        }
        catch (ProviderException e) { if (!IsDestroyed) Tell(e.Message); }
        catch (System.OperationCanceledException) { }
        catch (Exception e) { if (!IsDestroyed) Tell($"Something went wrong: {e.Message}"); }
        finally
        {
            _pair.Enabled = true;
            _pair.Text = "Connect";
        }
    }

    private void Unpair()
    {
        _settings.Keep(_shown, null);
        CloudiveService.Current?.OnSettingsSaved();
        ShowPc();
        ShowSetup(CloudiveService.Current is not null);
        Tell("This phone has forgotten your PC. To stop it getting back in for good, also remove it on the PC, in Cloudive's settings.");
    }

    private void ShowProvider(ProviderSettings provider)
    {
        _shown = provider;
        _key.Text = _keys.TryGetValue(provider.Id, out var entered) ? entered : SavedKey(provider);
        _pcPart.Show(ThroughPc(provider));
        _keyPart.Show(!ThroughPc(provider));
        _loadModels.Show(true);
        if (ThroughPc(provider)) ShowPc();
        _key.Hint = provider.NeedsKey ? "" : "Only if it needs one";
        _keyNote.Show(provider.NeedsKey);
        _getKey.Show(provider.KeyPage is not null);
        _loadModels.Text = ThroughPc(provider) ? "Check connection and list models" : provider.NeedsKey ? "Check key and list models" : "Connect and list models";
        var filled = _entered.GetValueOrDefault(provider.Id) ?? provider;
        _model.Text = filled.Model;
        _address.Text = filled.BaseUrl;
        _address.Hint = provider.IsOllama ? "http://192.168.1.20:11434/v1" : "https://";
        _coordinates.SetSelection((int)filled.Coordinates);
        _connection.Show(provider.Id is "ollama" or "custom" or "openrouter");
        _modelNote.Text = provider.IsOllama
            ? "Ollama runs on your computer, and only answers other devices if you turn on Expose Ollama to the network in its settings. Use the computer's own address below, on the same Wi-Fi."
            : ThroughPc(provider) ? "Sonnet is quick and costs less to use. Opus is more capable and costs more."
            : "It has to be able to see images and use tools.";
    }

    /// <summary>What's on the page for this provider, without saving it.</summary>
    private ProviderSettings Entered() => new()
    {
        Id = _shown.Id, Name = _shown.Name, Protocol = _shown.Protocol, MaxImageEdge = _shown.MaxImageEdge,
        BaseUrl = _address.Text?.Trim() ?? "", Model = _model.Text?.Trim() ?? "", Coordinates = (CoordinateStyle)_coordinates.SelectedItemPosition,
    };

    private async void LoadModels()
    {
        var (provider, key) = (Entered(), ThroughPc(_shown) ? PhoneSettings.GetKey(_shown) : _key.Text?.Trim() ?? "");
        if (provider.NeedsKey && key.Length == 0)
        {
            Tell("Enter your API key first.");
            return;
        }
        _loadModels.Enabled = false;
        try
        {
            IReadOnlyList<string> models = await Task.Run(async () => provider.IsOllama
                ? (await ModelCatalog.ScanOllamaAsync(provider, key, _closed.Token)).Usable
                : await ModelCatalog.ListAsync(provider, key, _closed.Token));
            if (IsDestroyed || provider.Id != _shown.Id) return;
            if (models.Count == 0) Tell(provider.IsOllama ? "Ollama has no models that can see images and use tools. qwen3-vl is one that can." : "That worked, but it lists no models.");
            else new AlertDialog.Builder(this).SetTitle("Choose a model")!.SetItems(models.ToArray(), (_, e) => _model.Text = models[e.Which])!.Show();
        }
        catch (ProviderException e) { if (!IsDestroyed) Tell(e.Message); }
        catch (System.OperationCanceledException) { }
        catch (Exception e) { if (!IsDestroyed) Tell($"Something went wrong: {e.Message}"); }
        finally { _loadModels.Enabled = true; }
    }

    private void Tell(string message) => new AlertDialog.Builder(this).SetMessage(message)!.SetPositiveButton("OK", (_, _) => { })!.Show();

    private void Save()
    {
        KeepEntered();
        foreach (var provider in _settings.Providers)
            if (_entered.TryGetValue(provider.Id, out var entered)) (provider.BaseUrl, provider.Model, provider.Coordinates) = (entered.BaseUrl, entered.Model, entered.Coordinates);
        foreach (var provider in _settings.Providers)
            if (_keys.TryGetValue(provider.Id, out var key) && key != SavedKey(provider))
            {
                PhoneSettings.SetKey(provider, key);
                _saved[provider.Id] = key;
            }
        _settings.ActiveProvider = _shown.Id;
        _settings.AskBefore = _askBefore.Text?.Trim() ?? "";
        _settings.CustomInstructions = _instructions.Text?.Trim() ?? "";
        foreach (var choice in _choices)
            if (choice.Shown() != choice.Saved()) choice.Save(choice.Shown());
        var kept = _settings.Save();
        CloudiveService.Current?.OnSettingsSaved();
        NoticeChanges();
        ShowSetup(CloudiveService.Current is not null);
        Toast.MakeText(this, !kept ? "This counts for now, but it couldn't be saved. Check that your phone isn't full." : _settings.Ready ? "Saved" : ThroughPc(_shown) ? "Saved, but this phone isn't connected to your PC yet" : "Saved, but the AI still needs a key, a model or an address", ToastLength.Long)!.Show();
        Restyle();
    }

    // ----- permissions

    private void OpenAccessibility()
    {
        // Most phones then scroll to Cloudive in the list, and the rest take no notice.
        const string Key = ":settings:fragment_args_key";
        var service = new ComponentName(this, "app.cloudive.android.CloudiveService").FlattenToString();
        var which = new Bundle();
        which.PutString(Key, service);
        Open(new Intent(Android.Provider.Settings.ActionAccessibilitySettings).PutExtra(Key, service).PutExtra(":settings:show_fragment_args", which));
    }

    /// <summary>Android doesn't let an app ask to be the assistant, only point to where it's chosen.</summary>
    private void OpenAssistants() => Open(new Intent(Android.Provider.Settings.ActionVoiceInputSettings));

    private void OpenAppInfo() => Open(new Intent(Android.Provider.Settings.ActionApplicationDetailsSettings, Android.Net.Uri.FromParts("package", PackageName, null)));

    private void Open(Intent intent)
    {
        try { StartActivity(intent); }
        catch (ActivityNotFoundException) { Tell("This phone has nothing that can open that."); }
    }

    private void AskIfWanted(Intent? intent)
    {
        if (intent?.GetBooleanExtra(AskForMicrophone, false) != true) return;
        intent.RemoveExtra(AskForMicrophone);
        RequestPermissions([Android.Manifest.Permission.RecordAudio], MicrophoneRequest);
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode != MicrophoneRequest) return;
        if (PhoneListener.Allowed(this)) CloudiveService.Current?.StartListening();
        else if (!ShouldShowRequestPermissionRationale(Android.Manifest.Permission.RecordAudio)) Tell("To talk to Cloudive, allow the microphone in App info, under Permissions.");
    }

    /// <summary>Keeps the page clear of the status bar, the navigation bar and the on-screen keyboard.</summary>
    private sealed class Insetter(View page, View sky, View strip, View save, View bar, Action placed) : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        private static void Set(View view, Action<FrameLayout.LayoutParams> change)
        {
            var place = (FrameLayout.LayoutParams)view.LayoutParameters!;
            change(place);
            view.LayoutParameters = place;
        }

        public WindowInsets OnApplyWindowInsets(View v, WindowInsets insets)
        {
            var kept = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout() | WindowInsets.Type.Ime());
            // The bottom as a margin, so that a field being typed in is scrolled to above the keyboard.
            page.SetPadding(kept.Left, kept.Top, kept.Right, 0);
            Set(page, place => place.BottomMargin = kept.Bottom);
            Set(sky, place => place.Height = kept.Top + v.Context!.Dp(200));
            Set(strip, place => place.Height = kept.Top);
            var gap = v.Context!.Dp(16);
            Set(save, place => (place.LeftMargin, place.RightMargin, place.BottomMargin) = (kept.Left + gap, kept.Right + gap, kept.Bottom + v.Context!.Dp(12)));
            bar.SetPadding(kept.Left, 0, kept.Right, 0);
            placed();
            return WindowInsets.Consumed!;
        }
    }
}
