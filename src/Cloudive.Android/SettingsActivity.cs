using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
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
    private readonly CancellationTokenSource _closed = new();
    private LinearLayout _setup = null!, _connection = null!, _keyPart = null!, _pcPart = null!, _pairing = null!;
    private TextView _setupText = null!, _setupHelp = null!, _keyNote = null!, _modelNote = null!, _pcNote = null!;
    private Button _turnOn = null!, _appInfo = null!, _getKey = null!, _loadModels = null!, _pair = null!, _unpair = null!;
    private Spinner _provider = null!, _coordinates = null!, _speed = null!, _resume = null!;
    private EditText _key = null!, _model = null!, _address = null!, _askBefore = null!, _instructions = null!, _pcAddress = null!, _pcCode = null!;
    private ProviderSettings _shown = null!;

    private static readonly int[] ResumeSeconds = [0, 3, 10];

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        // Keeps the API key out of screenshots, the agent's included.
#if DEBUG
        if (Intent?.GetBooleanExtra("allow_screenshots", false) != true)
#endif
        Window!.AddFlags(WindowManagerFlags.Secure);

        var page = new LinearLayout(this) { Orientation = Orientation.Vertical };
        page.SetPadding(this.Dp(16), this.Dp(14), this.Dp(16), this.Dp(20));
        page.AddView(this.Words("Cloudive", 28, bold: true), this.Wide(bottom: 12));

        _setup = Card(page, "Turn it on");
        _setup.AddView(_setupText = this.Words(""), this.Wide());
        _setup.AddView(_turnOn = this.Push("Open Accessibility settings", OpenAccessibility, primary: true), this.Wide(top: 12));
        _setup.AddView(_setupHelp = this.Words("If Android says this setting is restricted: open App info below, tap ⋮ at the top, choose Allow restricted settings, then come back and try again.", 13, Resource.Color.text_quiet), this.Wide(top: 12));
        _setup.AddView(_appInfo = this.Push("App info", OpenAppInfo), this.Wide(top: 8));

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

        page.AddView(this.Push("Save", Save, primary: true), this.Wide(top: 4));

        page.AddView(this.Words("What gets sent", 14, bold: true), this.Wide(top: 22));
        page.AddView(this.Words("During a task, screenshots of whatever is on your screen go to the AI you chose, along with your messages. Close anything private first, and don't use it for banking. Your voice is turned into text by your phone's own speech recognition, on the phone where that's possible. Otherwise the company that provides it, usually Google, hears it.", 14, Resource.Color.text_quiet), this.Wide(top: 4));
        page.AddView(this.Words($"Version {PackageManager!.GetPackageInfo(PackageName!, (PackageInfoFlags)0)!.VersionName}", 13, Resource.Color.text_quiet), this.Wide(top: 14));

        var scroll = new ScrollView(this) { FillViewport = true };
        scroll.AddView(page);
        scroll.SetOnApplyWindowInsetsListener(new Insetter());
        SetContentView(scroll);

        _provider.SetSelection(_settings.Providers.IndexOf(_settings.Provider), false);
        ShowProvider(_settings.Provider);
        _provider.ItemSelected += (_, e) =>
        {
            if (_settings.Providers[e.Position] == _shown) return;
            KeepKey();
            ShowProvider(_settings.Providers[e.Position]);
        };
        _speed.SetSelection((int)_settings.Speed);
        _resume.SetSelection(Math.Max(0, Array.IndexOf(ResumeSeconds, _settings.ResumeAfterSeconds)));
        _askBefore.Text = _settings.AskBefore;
        _instructions.Text = _settings.CustomInstructions;
        AskIfWanted(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        AskIfWanted(intent);
    }

    protected override void OnResume()
    {
        base.OnResume();
        var on = CloudiveService.Current is not null;
        CloudiveService.Current?.ShowBar();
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
        _setupText.Text = on
            ? "Cloudive is on. Tap the cloud at the side of the screen to type, or hold it to talk. Drag it to move it."
            : "Cloudive needs Android's accessibility permission to see and touch the screen for you. In the next screen, choose Cloudive (it may be under Downloaded or Installed apps) and turn it on.";
        _turnOn.Show(!on);
        _setupHelp.Show(!on);
        _appInfo.Show(!on);
    }

    // ----- pieces of the page

    private LinearLayout Card(LinearLayout page, string heading)
    {
        var card = new LinearLayout(this) { Orientation = Orientation.Vertical, Background = this.Rounded(Resource.Color.surface, 20) };
        card.SetPadding(this.Dp(18), this.Dp(16), this.Dp(18), this.Dp(18));
        card.AddView(this.Words(heading, 18, bold: true), this.Wide(bottom: 6));
        page.AddView(card, this.Wide(bottom: 14));
        return card;
    }

    private void Label(LinearLayout card, string text) => card.AddView(this.Words(text, 14, bold: true), this.Wide(top: 16, bottom: 6));

    private TextView Note(string text) => this.Words(text, 13, Resource.Color.text_quiet);

    private EditText Field(InputTypes type)
    {
        var field = new EditText(this) { InputType = type, Background = this.Rounded(Resource.Color.surface, 10, Resource.Color.field_line) };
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
        var adapter = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleSpinnerItem, options.ToArray());
        adapter.SetDropDownViewResource(Android.Resource.Layout.SimpleSpinnerDropDownItem);
        var spinner = new Spinner(this) { Adapter = adapter };
        spinner.SetMinimumHeight(this.Dp(46));
        return spinner;
    }

    // ----- the AI

    private void KeepKey()
    {
        // The PC's is kept as soon as it's paired, and there's nothing to type.
        if (!ThroughPc(_shown)) _keys[_shown.Id] = _key.Text?.Trim() ?? "";
    }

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
        Tell("This phone has forgotten your PC. To stop it getting back in for good, also remove it on the PC, in Cloudive's settings.");
    }

    private void ShowProvider(ProviderSettings provider)
    {
        _shown = provider;
        _key.Text = _keys.TryGetValue(provider.Id, out var entered) ? entered : PhoneSettings.GetKey(provider);
        _pcPart.Show(ThroughPc(provider));
        _keyPart.Show(!ThroughPc(provider));
        _loadModels.Show(true);
        if (ThroughPc(provider)) ShowPc();
        _key.Hint = provider.NeedsKey ? "" : "Only if it needs one";
        _keyNote.Show(provider.NeedsKey);
        _getKey.Show(provider.KeyPage is not null);
        _loadModels.Text = ThroughPc(provider) ? "Check connection and list models" : provider.NeedsKey ? "Check key and list models" : "Connect and list models";
        _model.Text = provider.Model;
        _address.Text = provider.BaseUrl;
        _address.Hint = provider.IsOllama ? "http://192.168.1.20:11434/v1" : "https://";
        _coordinates.SetSelection((int)provider.Coordinates);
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
        KeepKey();
        var entered = Entered();
        (_shown.BaseUrl, _shown.Model, _shown.Coordinates) = (entered.BaseUrl, entered.Model, entered.Coordinates);
        foreach (var provider in _settings.Providers)
            if (_keys.TryGetValue(provider.Id, out var key) && key != PhoneSettings.GetKey(provider)) PhoneSettings.SetKey(provider, key);
        _settings.ActiveProvider = _shown.Id;
        _settings.Speed = (Speed)_speed.SelectedItemPosition;
        _settings.ResumeAfterSeconds = ResumeSeconds[_resume.SelectedItemPosition];
        _settings.AskBefore = _askBefore.Text?.Trim() ?? "";
        _settings.CustomInstructions = _instructions.Text?.Trim() ?? "";
        _settings.Save();
        CloudiveService.Current?.OnSettingsSaved();
        Toast.MakeText(this, _settings.Ready ? "Saved" : ThroughPc(_shown) ? "Saved, but this phone isn't connected to your PC yet" : "Saved, but the AI still needs a key, a model or an address", ToastLength.Long)!.Show();
    }

    // ----- permissions

    private void OpenAccessibility() => Open(new Intent(Android.Provider.Settings.ActionAccessibilitySettings));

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
    private sealed class Insetter : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        public WindowInsets OnApplyWindowInsets(View v, WindowInsets insets)
        {
            var kept = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout() | WindowInsets.Type.Ime());
            v.SetPadding(kept.Left, kept.Top, kept.Right, kept.Bottom);
            return WindowInsets.Consumed!;
        }
    }
}
