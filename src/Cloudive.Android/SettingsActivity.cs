using Android.App;
using Android.App.Roles;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Graphics.Drawables;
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

/// <summary>What opens from the app's icon: getting Cloudive turned on, and its settings.</summary>
[Activity(Name = "app.cloudive.android.SettingsActivity", Label = "Cloudive", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTask,
    WindowSoftInputMode = SoftInput.AdjustResize, ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.KeyboardHidden)]
public sealed class SettingsActivity : Activity
{
    internal const string AskForMicrophone = "microphone";
    private const int MicrophoneRequest = 1;

    private readonly PhoneSettings _settings = PhoneSettings.Current;
    // What's been entered for each provider since the last save.
    private readonly Dictionary<string, string> _keys = [];
    private readonly Dictionary<string, ProviderSettings> _entered = [];
    private readonly CancellationTokenSource _closed = new();
    private LinearLayout _setup = null!, _open = null!, _assist = null!, _floating = null!, _connection = null!, _keyPart = null!, _pcPart = null!, _pairing = null!;
    private TextView _state = null!, _assistNote = null!, _keyNote = null!, _modelNote = null!, _pcNote = null!;
    private Button _setAssist = null!, _getKey = null!, _loadModels = null!, _pair = null!, _unpair = null!, _save = null!;
    private Spinner _provider = null!, _coordinates = null!, _speed = null!, _resume = null!, _opens = null!, _keeps = null!, _newChat = null!;
    private EditText _key = null!, _model = null!, _address = null!, _askBefore = null!, _instructions = null!, _pcAddress = null!, _pcCode = null!;
    private ProviderSettings _shown = null!;

    private SkyHeader _sky = null!;
    private SkyIcon _icon = null!;
    private View _strip = null!;
    private bool _filled, _saveThere;

    private static readonly int[] ResumeSeconds = [0, 3, 10];
    private static readonly int[] NewChatMinutes = [5, 15, 30, 60, 180, 480, 0];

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

        var page = new LinearLayout(this) { Orientation = Orientation.Vertical };
        page.SetPadding(this.Dp(16), 0, this.Dp(16), this.Dp(96));

        var title = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        title.SetGravity(GravityFlags.CenterVertical);
        title.AddView(_icon = new SkyIcon(this), new LinearLayout.LayoutParams(this.Dp(72), this.Dp(72)) { RightMargin = this.Dp(14) });
        var name = new LinearLayout(this) { Orientation = Orientation.Vertical };
        name.AddView(this.Words("Cloudive", 32, bold: true));
        name.AddView(_state = this.Words("", 15));
        title.AddView(name, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        page.AddView(title, this.Wide(top: 44, bottom: 26));

        // Android turns Cloudive on along with its shortcut, so choosing one is all there is to do.
        _setup = Card(page, "Turn it on");
        Step(1, "Open Accessibility settings and choose Cloudive. It may be under Downloaded or Installed apps.");
        Step(2, "Tap the words Cloudive shortcut, rather than the switch beside them, and allow it.");
        Step(3, "Tick Volume keys or Accessibility gesture. That's how you'll open Cloudive.");
        _setup.AddView(this.Push("Open Accessibility settings", OpenAccessibility, primary: true), this.Wide(top: 14));
        _setup.AddView(Note("If Android says this setting is restricted, or that the app was denied access: open App info below, tap ⋮ at the top, choose Allow restricted settings, then come back and try again."), this.Wide(top: 12));
        _setup.AddView(this.Push("App info", OpenAppInfo), this.Wide(top: 8));

        _open = Card(page, "Open it from anywhere");
        _open.AddView(this.Words("Cloudive stays off your screen until you use the shortcut you ticked in Accessibility settings, or hold the power button:"), this.Wide());
        Way("Volume keys", "Press and hold both.");
        Way("Accessibility gesture", "Swipe up from the bottom of the screen with two fingers.");
        _assist = Way("Power button", "");
        _assistNote = (TextView)_assist.GetChildAt(1)!;
        _assist.AddView(_setAssist = this.Push("Choose the digital assistant", OpenAssistants), this.Wide(top: 8));
        // The usual color is the one behind it.
        _setAssist.Background = this.Pressable(this.Rounded(Resource.Color.surface, 22), 22);
        _floating = new LinearLayout(this) { Orientation = Orientation.Vertical, Background = this.Rounded(Resource.Color.haze, 16, Resource.Color.sun_deep, 1.5) };
        _floating.SetPadding(this.Dp(14), this.Dp(10), this.Dp(14), this.Dp(12));
        _floating.AddView(this.Words("Want the floating button gone?", 15, bold: true));
        _floating.AddView(Note("Android is keeping a Cloudive button on your screen. Change the shortcut: tick Volume keys or Accessibility gesture first, and then untick Accessibility button."));
        _open.AddView(_floating, this.Wide(top: 10));
        Label(_open, "When it opens");
        _open.AddView(_opens = Choice(["Ready to type", "Listening", "Circle to search", "Live: a spoken conversation"]), this.Wide());
        _open.AddView(Note("Circle to search and Live are also buttons in the panel, and you can circle something as soon as it opens to type or listen. For Circle to search from anywhere, you can add its tile to Quick Settings too."), this.Wide(top: 6));
        _open.AddView(this.Push("Try it now", () => CloudiveService.Current?.Summon(), primary: true), this.Wide(top: 14));
        _open.AddView(this.Push("Change the shortcut", OpenAccessibility), this.Wide(top: 8));

        var ai = Card(page, "Your AI");
        ai.AddView(_provider = Choice(_settings.Providers.Select(p => p.Name)), this.Wide(top: 4));
        ai.AddView(_pcPart = new LinearLayout(this) { Orientation = Orientation.Vertical }, this.Wide());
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
        ai.AddView(_keyPart = new LinearLayout(this) { Orientation = Orientation.Vertical }, this.Wide());
        Label(_keyPart, "API key");
        _keyPart.AddView(_key = Field(InputTypes.ClassText | InputTypes.TextVariationPassword), this.Wide());
        _keyPart.AddView(_keyNote = Note("Encrypted on this phone. The provider bills you for usage, separately from any chat subscription."), this.Wide(top: 6));
        _keyPart.AddView(_getKey = this.Push("Get a key", () => { if (_shown.KeyPage is { } page) Open(new Intent(Intent.ActionView, Android.Net.Uri.Parse(page))); }), this.Wide(top: 8));
        Label(ai, "Model");
        ai.AddView(_model = Field(InputTypes.ClassText | InputTypes.TextVariationVisiblePassword), this.Wide());
        ai.AddView(_modelNote = Note("It has to be able to see images and use tools."), this.Wide(top: 6));
        ai.AddView(_loadModels = this.Push("Check key and list models", LoadModels), this.Wide(top: 8));
        ai.AddView(_connection = new LinearLayout(this) { Orientation = Orientation.Vertical }, this.Wide());
        Label(_connection, "Web address");
        _connection.AddView(_address = Field(InputTypes.ClassText | InputTypes.TextVariationUri), this.Wide());
        Label(_connection, "How the model gives positions");
        _connection.AddView(_coordinates = Choice(["Pixels (Claude, GPT and most others)", "0 to 1000 grid (Gemini, Qwen)"]), this.Wide());
        _connection.AddView(Note("If taps land in the wrong place, try the other one."), this.Wide(top: 6));

        var works = Card(page, "How it works");
        Label(works, "Speed");
        works.AddView(_speed = Choice(["Deliberate: thinks more, easier to follow", "Balanced", "Fast: thinks less, moves quickly"]), this.Wide());
        Label(works, "When you touch the screen");
        works.AddView(_resume = Choice(["Pause until I tap Carry on", "Carry on after 3 seconds", "Carry on after 10 seconds"]), this.Wide());
        Label(works, "Always ask before tapping buttons that say");
        works.AddView(_askBefore = Field(InputTypes.ClassText | InputTypes.TextFlagMultiLine), this.Wide());
        works.AddView(Note("Words or phrases, separated by commas. The AI is also told to ask before anything with lasting effects."), this.Wide(top: 6));
        Label(works, "Standing instructions");
        works.AddView(_instructions = Field(InputTypes.ClassText | InputTypes.TextFlagMultiLine | InputTypes.TextFlagCapSentences), this.Wide());
        works.AddView(Note("For example: use Firefox, not Chrome. Reply to messages in Spanish."), this.Wide(top: 6));

        Label(works, "Save your chats");
        works.AddView(_keeps = Choice(["For 30 days, on this phone", "No, and delete the saved ones"]), this.Wide());
        Label(works, "Start a new chat after");
        works.AddView(_newChat = Choice(["5 quiet minutes", "15 quiet minutes", "30 quiet minutes", "1 quiet hour", "3 quiet hours", "8 quiet hours", "Only when I ask for one"]), this.Wide());
        works.AddView(Note("When you open the panel after that long without a word. The old one stays in your chats, where you can go on with it."), this.Wide(top: 6));
        works.AddView(this.Push("Open your chats", () => StartActivity(new Intent(this, typeof(ChatActivity)))), this.Wide(top: 10));

        page.AddView(this.Words("What gets sent", 14, bold: true), this.Wide(top: 10));
        page.AddView(this.Words("During a task, screenshots of whatever is on your screen go to the AI you chose, along with your messages. Close anything private first, and don't use it for banking. Your voice is turned into text by your phone's own speech recognition, on the phone where that's possible. Otherwise the company that provides it, usually Google, hears it. Chats are saved on this phone only. If you go on with an old one, the AI gets what was said in it again.", 14, Resource.Color.text_quiet), this.Wide(top: 4));
        page.AddView(this.Words($"Version {PackageManager!.GetPackageInfo(PackageName!, (PackageInfoFlags)0)!.VersionName}", 13, Resource.Color.text_quiet), this.Wide(top: 14));

        var whole = new FrameLayout(this);
        whole.AddView(_sky = new SkyHeader(this), new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, this.Dp(230)));
        var scroll = new ScrollView(this) { FillViewport = true, VerticalScrollBarEnabled = false };
        scroll.SetClipToPadding(false);
        scroll.AddView(page);
        whole.AddView(scroll, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        // Behind the clock and the battery, once there's something else scrolling under them.
        _strip = new View(this) { Alpha = 0 };
        _strip.SetBackgroundColor(this.Paint(Resource.Color.haze));
        whole.AddView(_strip, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0));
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
        };
        // From Android 15 on it always is.
        if (!OperatingSystem.IsAndroidVersionAtLeast(35)) Window!.SetDecorFitsSystemWindows(false);
        whole.SetOnApplyWindowInsetsListener(new Insetter(scroll, _sky, _strip, _save));
        SetContentView(whole);
        for (var i = 0; i < page.ChildCount; i++) page.GetChildAt(i)!.Arrive(50 * Math.Min(i, 6), 30);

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
        _speed.SetSelection(before?.Speed ?? (int)_settings.Speed);
        _resume.SetSelection(before?.Resume ?? Math.Max(0, Array.IndexOf(ResumeSeconds, _settings.ResumeAfterSeconds)));
        _askBefore.Text = before?.AskBefore ?? _settings.AskBefore;
        _instructions.Text = before?.Instructions ?? _settings.CustomInstructions;
        _newChat.SetSelection(before?.NewChat ?? NewChatChosen);
        _keeps.SetSelection(before?.Keeps ?? (_settings.KeepsChats ? 0 : 1));
        _opens.SetSelection(before?.Opens ?? (int)_settings.Opens);
        foreach (var field in new[] { _key, _model, _address, _askBefore, _instructions }) field.TextChanged += (_, _) => NoticeChanges();
        foreach (var choice in new[] { _coordinates, _speed, _resume, _opens, _keeps, _newChat }) choice.ItemSelected += (_, _) => NoticeChanges();
        _filled = true;
        NoticeChanges();
        AskIfWanted(Intent);
    }

    /// <summary>What's on the page and hasn't been saved, for the page that replaces this one.</summary>
    private sealed class Unsaved : Java.Lang.Object
    {
        public required Dictionary<string, string> Keys { get; init; }
        public required Dictionary<string, ProviderSettings> Entered { get; init; }
        public required string Shown { get; init; }
        public required string AskBefore { get; init; }
        public required string Instructions { get; init; }
        public required int Speed { get; init; }
        public required int Resume { get; init; }
        public required int Opens { get; init; }
        public required int Keeps { get; init; }
        public required int NewChat { get; init; }
    }

    public override Java.Lang.Object OnRetainNonConfigurationInstance()
    {
        KeepEntered();
        return new Unsaved
        {
            Keys = _keys, Entered = _entered, Shown = _shown.Id, AskBefore = _askBefore.Text ?? "", Instructions = _instructions.Text ?? "",
            Speed = _speed.SelectedItemPosition, Resume = _resume.SelectedItemPosition, Opens = _opens.SelectedItemPosition, Keeps = _keeps.SelectedItemPosition, NewChat = _newChat.SelectedItemPosition,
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
        AskIfWanted(intent);
    }

    protected override void OnResume()
    {
        base.OnResume();
        if (IsFinishing) return;
        var on = CloudiveService.Current is not null;
        ShowSetup(on);
        // Android connects the service a moment after it's turned on.
        if (!on) new Handler(MainLooper!).PostDelayed(() => { if (!IsDestroyed) ShowSetup(CloudiveService.Current is not null); }, 900);
    }

    protected override void OnDestroy()
    {
        _closed.Cancel();
        base.OnDestroy();
    }

    private void ShowSetup(bool on)
    {
        _state.Text = !on ? "Not turned on yet" : _settings.Ready ? "On, and ready when you are" : "On, but it still needs an AI";
        _icon.Show(on && _settings.Ready ? Weather.Sunny : Weather.Calm);
        var was = _open.Visibility == ViewStates.Visible;
        _setup.Show(!on);
        _open.Show(on);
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

    private int NewChatChosen => Array.IndexOf(NewChatMinutes, _settings.NewChatAfterMinutes) is >= 0 and var found ? found : Array.IndexOf(NewChatMinutes, 30);

    private bool Changed()
    {
        return _shown.Id != _settings.Provider.Id
            || _settings.Providers.Any(p => (p == _shown ? Entered() : _entered.GetValueOrDefault(p.Id)) is { } e && (e.Model != p.Model || e.BaseUrl != p.BaseUrl || e.Coordinates != p.Coordinates))
            || _settings.Providers.Any(p => (p == _shown && !ThroughPc(p) ? _key.Text?.Trim() : _keys.GetValueOrDefault(p.Id)) is { } key && key != SavedKey(p))
            || (int)_settings.Speed != _speed.SelectedItemPosition || _settings.ResumeAfterSeconds != ResumeSeconds[_resume.SelectedItemPosition]
            || _settings.AskBefore != (_askBefore.Text?.Trim() ?? "") || _settings.CustomInstructions != (_instructions.Text?.Trim() ?? "")
            || (int)_settings.Opens != _opens.SelectedItemPosition || _settings.KeepsChats != (_keeps.SelectedItemPosition == 0)
            || NewChatChosen != _newChat.SelectedItemPosition;
    }

    /// <summary>The Save button is only there while there's something to save.</summary>
    private void NoticeChanges()
    {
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
        var card = new LinearLayout(this) { Orientation = Orientation.Vertical, Background = this.Rounded(Resource.Color.surface, 26, Resource.Color.line) };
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
        badge.Background = this.Rounded(Resource.Color.sky, 13);
        step.AddView(badge, new LinearLayout.LayoutParams(this.Dp(26), this.Dp(26)) { RightMargin = this.Dp(12) });
        step.AddView(this.Words(what), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { TopMargin = this.Dp(2) });
        _setup.AddView(step, this.Wide(top: 8, bottom: 2));
    }

    /// <summary>One of the ways to open Cloudive.</summary>
    private LinearLayout Way(string name, string how)
    {
        var way = new LinearLayout(this) { Orientation = Orientation.Vertical, Background = this.Rounded(Resource.Color.haze, 16) };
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
        var field = new EditText(this) { InputType = type, Background = this.Rounded(Resource.Color.surface, 14, Resource.Color.field_line) };
        field.SetTextSize(Android.Util.ComplexUnitType.Sp, 15);
        field.SetTextColor(this.Paint(Resource.Color.text));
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
        var arrow = new InsetDrawable(GetDrawable(Resource.Drawable.ic_down), 0, 0, this.Dp(12), 0);
        var back = new LayerDrawable([this.Rounded(Resource.Color.surface, 14, Resource.Color.field_line), arrow]);
        back.SetLayerGravity(1, GravityFlags.End | GravityFlags.CenterVertical);
        spinner.Background = back;
        spinner.SetPadding(0, 0, this.Dp(34), 0);
        spinner.SetPopupBackgroundDrawable(this.Rounded(Resource.Color.surface, 18, Resource.Color.line));
        spinner.DropDownVerticalOffset = this.Dp(50);
        spinner.SetMinimumHeight(this.Dp(48));
        return spinner;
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
        _settings.Speed = (Speed)_speed.SelectedItemPosition;
        _settings.ResumeAfterSeconds = ResumeSeconds[_resume.SelectedItemPosition];
        _settings.AskBefore = _askBefore.Text?.Trim() ?? "";
        _settings.CustomInstructions = _instructions.Text?.Trim() ?? "";
        _settings.Opens = (OpensAs)_opens.SelectedItemPosition;
        if (_settings.KeepsChats && _keeps.SelectedItemPosition == 1) Chats.Clear();
        _settings.KeepsChats = _keeps.SelectedItemPosition == 0;
        _settings.NewChatAfterMinutes = NewChatMinutes[_newChat.SelectedItemPosition];
        _settings.Save();
        CloudiveService.Current?.OnSettingsSaved();
        NoticeChanges();
        ShowSetup(CloudiveService.Current is not null);
        Toast.MakeText(this, _settings.Ready ? "Saved" : ThroughPc(_shown) ? "Saved, but this phone isn't connected to your PC yet" : "Saved, but the AI still needs a key, a model or an address", ToastLength.Long)!.Show();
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
    private sealed class Insetter(View page, View sky, View strip, View save) : Java.Lang.Object, View.IOnApplyWindowInsetsListener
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
            return WindowInsets.Consumed!;
        }
    }
}
