using Cloudive.Agent;
using Cloudive.Link;
using Cloudive.Native;
using Cloudive.Providers;
using Cloudive.Voice;

namespace Cloudive.UI;

public partial class SettingsWindow
{
    /// <summary>Edits to one provider, held until Save so that switching between providers doesn't lose them.</summary>
    private sealed class Draft(ProviderSettings provider)
    {
        public ProviderSettings Provider { get; } = provider;
        public string Name => Provider.Name;
        public string Key { get; set; } = AppSettings.GetKey(provider);
        public string Model { get; set; } = provider.Model;
        public string BaseUrl { get; set; } = provider.BaseUrl;
        public CoordinateStyle Coordinates { get; set; } = provider.Coordinates;
        public IReadOnlyList<string> Models { get; set; } = [];
    }

    private static readonly int[] Resumes = [0, 3, 10], Keeps = [0, 7, 30, 90, 365], Sizes = [80, 100, 125, 150];

    private readonly AppSettings _settings;
    private readonly PhoneLink _phones;
    private readonly Startup _startup;
    private readonly List<Draft> _drafts;
    private Draft? _shown;
    /// <summary>What's being asked of a provider for the one shown. Switching to another ends it, and so does asking again.</summary>
    private CancellationTokenSource _lookup = new();
    private readonly Timer _codeEnds;
    private List<(string Name, string Shown)> _microphones = [];

    private readonly Gtk.Stack _pages = Gtk.Stack.New();
    private readonly List<(string Name, Gtk.Button Tab)> _tabs = [];
    private readonly Gtk.DropDown _providers, _coordinates, _speed, _resume, _keep, _appearance, _place, _size, _microphone = Gtk.DropDown.NewFromStrings([]), _speech, _aloud;
    private readonly Gtk.PasswordEntry _key = Gtk.PasswordEntry.New();
    private readonly Gtk.Entry _model = Gtk.Entry.New(), _address = Gtk.Entry.New(), _talk = Gtk.Entry.New(), _type = Gtk.Entry.New();
    private readonly Gtk.TextView _askBefore, _instructions;
    private readonly Gtk.Switch _start = Gtk.Switch.New(), _newTask = Gtk.Switch.New(), _updates = Gtk.Switch.New();
    private readonly Gtk.Label _planNote = Ui.Words("Checking…"), _keyLabel = Ui.Words("API key", "label"), _modelNote = Ui.Words("", "quiet"), _problem = Ui.Words("", "quiet", "bad"), _phoneNote = Ui.Words("", "quiet"),
        _pairAddress = Ui.Words("", "heading"), _pairCode = Ui.Words("", "heading"), _startNote = Ui.Words("", "quiet");
    private readonly Gtk.Box _planPanel, _keyPanel, _connectionPanel, _pairPanel, _phoneList = Ui.Column(0);
    private readonly Gtk.Button _load, _choose, _getKey, _pair;
    private readonly Gtk.Popover _models = Gtk.Popover.New();
    private readonly uint _placeBefore;

    internal Gtk.Window Window { get; }

    /// <summary>Raised after saving, with whether a conversation would have to start over for it.</summary>
    public event Action<bool>? Saved;

    internal SettingsWindow(AppSettings settings, PhoneLink phones, Startup startup, bool startupWorks)
    {
        (_settings, _phones, _startup) = (settings, phones, startup);
        _drafts = settings.Providers.Select(provider => new Draft(provider)).ToList();
        _codeEnds = new Timer(() => EndPairing("That code has run out. Get another when you're ready."));

        // ----- AI
        _providers = Choice("AI", [.. _drafts.Select(draft => draft.Name)]);
        _planPanel = Ui.Column(0, Ui.Words("Sign-in", "label"), _planNote,
            Ui.Words("This runs the Claude Code app on this PC, signed in however you've set it up there: a Claude plan, an API key or a cloud provider. Cloudive never sees your login.", "quiet").Place(top: 6));
        _getKey = Ui.Button("Get a key", OnGetKey, "link");
        _key.SetShowPeekIcon(true);
        _keyPanel = Ui.Column(0, _keyLabel, _key.Named("API key"), Ui.Row(4, Ui.Words("Encrypted on this PC. The provider bills you for usage.", "quiet"), _getKey).Place(top: 6));
        _load = Ui.Button("Check key and list models", () => _ = LoadModelsAsync());
        _choose = Ui.Button("Choose", () => _models.Popup());
        _models.SetParent(_choose);
        _models.Class("sky");
        _coordinates = Choice("How the model gives positions", "Pixels (Claude, GPT and most others)", "0 to 1000 grid (Gemini, Qwen)");
        _connectionPanel = Ui.Column(0, Ui.Words("Web address", "label"), _address.Named("Web address"), Ui.Words("How the model gives positions", "label"), _coordinates,
            Ui.Words("If clicks land in the wrong place, try the other one.", "quiet").Place(top: 6));
        AddPage("AI", Card("Your AI", _providers.Place(top: 10), _planPanel, _keyPanel, Ui.Words("Model", "label"), Ui.Row(8, _model.Named("Model").Place(wide: true), _choose, _load), _modelNote.Place(top: 6), _connectionPanel),
            Ui.Words("What gets sent. During a task, screenshots of the monitor you're working on go to the AI you chose, along with your messages. Close anything private first. Your voice is turned into text on this PC.", "quiet").Place(start: 22, end: 22, bottom: 14));

        // ----- how it works
        _speed = Choice("Speed", "Deliberate: thinks more, easier to follow", "Balanced", "Fast: thinks less, moves instantly");
        _resume = Choice("When you use the mouse or keyboard", "Pause until I hand back control", "Carry on once I've stopped for 3 seconds", "Carry on once I've stopped for 10 seconds");
        (var askFrame, _askBefore) = OwnWindow.Field("Always ask before", 78, 140);
        (var instructionsFrame, _instructions) = OwnWindow.Field("Standing instructions", 78, 180);
        AddPage("How it works", Card("During a task", Ui.Words("Speed", "label"), _speed, Ui.Words("When you use the mouse or keyboard", "label"), _resume,
            Ui.Words("Always ask before clicking buttons that say", "label"), askFrame,
            Ui.Words("Words or phrases, separated by commas. While terminal is here, it also asks before each command it runs in one. The AI is also told to ask before anything with lasting effects.", "quiet").Place(top: 6),
            Ui.Words("Standing instructions", "label"), instructionsFrame, Ui.Words("For example: use Firefox, not Chrome. My work files are in ~/Projects.", "quiet").Place(top: 6)));

        // ----- general
        _keep = Choice("Keep my questions and the answers for", "Don't keep them", "7 days", "30 days", "90 days", "A year");
        _startNote.SetText("The shortcuts only work while Cloudive is running.");
        var openingCard = Card("Opening Cloudive", Ui.Words("Shortcut to talk", "label"), _talk.Named("Shortcut to talk"), Ui.Words("Shortcut to type", "label"), _type.Named("Shortcut to type"),
            Ui.Words("Each one opens Cloudive that way, and hides it if pressed again. Hiding it turns the microphone off. You can also bind keys to “cloudive talk” and “cloudive type” in your Hyprland settings, and leave these empty.", "quiet").Place(top: 6));
        if (startupWorks) openingCard.Append(Switch("Start Cloudive when I sign in", _start));
        else
        {
            // Turning it on would do nothing.
            openingCard.Append(Ui.Words("Start Cloudive when I sign in", "label"));
            openingCard.Append(Ui.Words("Add this line to your Hyprland settings:", "quiet"));
            openingCard.Append(CopyLine(Startup.Line, "hyprland.conf"));
            openingCard.Append(CopyLine(Startup.LuaLine, "hyprland.lua"));
        }
        openingCard.Append(_startNote.Place(top: 4));
        AddPage("General", openingCard, Card("History and updates", Ui.Words("Keep my questions and the answers for", "label"), _keep, Ui.Words("They stay on this PC. After that, they're deleted.", "quiet").Place(top: 6),
            Switch("Start a new task every time I open the bar", _newTask), Ui.Words("Otherwise it still knows what you said before, until you choose New task.", "quiet").Place(top: 4),
            Switch("Tell me about new versions", _updates), Ui.Words("It asks GitHub once a day, and never downloads or installs anything by itself.", "quiet").Place(top: 4)));

        // ----- look
        _appearance = Choice("Appearance", "Match the system", "Light: a daytime sky", "Dark: a night sky");
        List<string> places = ["Top, in the middle", "Top left", "Top right", "Bottom, in the middle", "Bottom left", "Bottom right"];
        if (settings.BarX is not null) places.Add("Where I dragged it");
        _place = Choice("Position of the bar", [.. places]);
        _size = Choice("Size of the bar and captions", "Small", "Medium", "Large", "Extra large");
        AddPage("Look", Card("Cloudive on your screen", Ui.Words("Appearance", "label"), _appearance, Ui.Words("Position of the bar", "label"), _place,
            Ui.Words("You can also drag the bar anywhere by its icon, including to another monitor.", "quiet").Place(top: 6), Ui.Words("Size of the bar and captions", "label"), _size));

        // ----- voice
        _speech = Choice("Speech recognition", "Standard: works on any PC (190 MB download)", "Best: needs a good graphics card (574 MB download)");
        _aloud = Choice("Read answers out loud", "Only when I choose Listen", "When I asked by talking", "Always");
        AddPage("Voice", Card("Listening", Ui.Words("Microphone", "label"), _microphone.Named("Microphone"), Ui.Words("If the one you choose isn't connected, Cloudive uses the same one as other apps.", "quiet").Place(top: 6),
            Ui.Words("Speech recognition", "label"), _speech, Ui.Words("Downloaded once, the next time you turn on the microphone.", "quiet").Place(top: 6)),
            Card("Answers", Ui.Words("Read answers out loud", "label"), _aloud, Ui.Words("It uses the voice chosen in Speech Dispatcher, which is the one screen readers use. While it reads, start talking or say \"stop\" to quiet it.", "quiet").Place(top: 6)));

        // ----- phone
        _pair = Ui.Button("Connect a phone", () => _ = PairAsync()).Place(Gtk.Align.Start, top: 12);
        _pairPanel = Ui.Column(4, Ui.Words("On your phone", "label"), Ui.Words("In Cloudive's settings, choose Claude (through your PC). Then enter:"),
            Ui.Row(18, Ui.Words("Address"), _pairAddress), Ui.Row(18, Ui.Words("Code"), _pairCode),
            Ui.Words("The code works once, for five minutes. Both have to be on the same Wi-Fi or a VPN such as Tailscale. If you use a firewall, it has to let port " + settings.PhoneLink.Port + " through.", "quiet").Place(top: 4));
        AddPage("Phone", Card("Your phone", Ui.Words("Cloudive for Android can use the Claude Code on this PC, however it's signed in, so your phone doesn't need an API key. This PC has to be on, with Cloudive open.", "quiet").Place(top: 6),
            _phoneList, _pairPanel, _phoneNote.Place(top: 10), _pair));

        var save = Ui.Button("Save", Save, "primary");
        save.SetSizeRequest(88, -1);
        var foot = Ui.Row(8, Ui.Words($"Cloudive {typeof(SettingsWindow).Assembly.GetName().Version!.ToString(3)}", "quiet"), _problem.Place(wide: true, down: Gtk.Align.Center), Ui.Button("Cancel", () => Window!.Close()), save).Class("foot");
        var tabs = Ui.Row(4).Place(start: 18, end: 18, top: 12, bottom: 2);
        foreach (var (_, tab) in _tabs) tabs.Append(tab);
        Window = OwnWindow.New("Cloudive settings", "Settings", 620, 740, 96, Ui.Column(0, tabs, _pages.Place(wide: true, tall: true), foot));
        Window.Class("hazy");
        Window.OnCloseRequest += (_, _) =>
        {
            _lookup.Cancel();
            _phones.Changed -= OnPaired;
            _codeEnds.Stop();
            _phones.CancelInvitation();
            _models.Unparent();
            return false;
        };

        _speed.SetSelected((uint)settings.Speed);
        _resume.SetSelected(settings.ResumeAfterSeconds switch { 0 => 0u, <= 3 => 1u, _ => 2u });
        _askBefore.Write(settings.AskBefore);
        _instructions.Write(settings.CustomInstructions);
        _talk.SetText(settings.Shortcut);
        _type.SetText(settings.TypeShortcut);
        _speech.SetSelected((uint)settings.SpeechQuality);
        _appearance.SetSelected((uint)settings.Appearance);
        _placeBefore = settings.BarX is not null ? (uint)places.Count - 1 : (uint)settings.BarPlace;
        _place.SetSelected(_placeBefore);
        _size.SetSelected(Closest(Sizes, settings.BarSize));
        _keep.SetSelected(Closest(Keeps, settings.KeepHistoryDays));
        _aloud.SetSelected((uint)settings.ReadAloud);
        _newTask.SetActive(settings.NewTaskEachTime);
        _updates.SetActive(settings.CheckForUpdates);
        _start.SetActive(_startup.On);
        _ = ListMicrophonesAsync(settings.Microphone);

        _providers.SetSelected((uint)_drafts.FindIndex(draft => draft.Provider == settings.Provider));
        _providers.OnNotify += (_, about) => { if (about.Pspec.GetName() == "selected") OnProvider(); };
        OnProvider();
        ListPhones();
        _pairPanel.SetVisible(false);
        _phoneNote.SetVisible(false);
        _phones.Changed += OnPaired;
        ShowPage("AI");
    }

    // ----- building it

    private static Gtk.DropDown Choice(string name, params string[] choices) => Gtk.DropDown.NewFromStrings(choices).Named(name);

    private static Gtk.Box Card(string heading, params Gtk.Widget[] content) => Ui.Column(0, [Ui.Words(heading, "heading"), .. content]).Class("card").Place(bottom: 14);

    private static Gtk.Box Switch(string words, Gtk.Switch with) => Ui.Row(16, Ui.Words(words).Place(wide: true), with.Named(words).Place(down: Gtk.Align.Center)).Place(top: 16);

    private static Gtk.Box CopyLine(string line, string file)
    {
        var words = Ui.Words("");
        words.SetMarkup($"<tt>{WrittenAnswer.Escape(line)}</tt>");
        words.SetSelectable(true);
        var button = Ui.Button(Icon.Copy, 15, $"Copy the line for {file}", () => { });
        button.OnClicked += (_, _) => Ui.Copy(button, line);
        return Ui.Row(6, Ui.Column(0, Ui.Words($"In {file}", "quiet"), words).Place(wide: true), button.Place(down: Gtk.Align.Center)).Place(top: 6);
    }

    private void AddPage(string name, params Gtk.Widget[] cards)
    {
        // Each page scrolls by itself, so it's still where it was left when coming back to it.
        _pages.AddNamed(OwnWindow.Scroll(Ui.Column(0, cards).Place(start: 18, end: 18, top: 10, bottom: 6)), name);
        _tabs.Add((name, Ui.Button(name, () => ShowPage(name), "tab")));
    }

    private void ShowPage(string name)
    {
        _pages.SetVisibleChildName(name);
        // One may have been plugged in since the window opened.
        if (name == "Voice" && _microphones.Count > 0) _ = ListMicrophonesAsync(_microphones[(int)_microphone.GetSelected()].Name);
        foreach (var (each, tab) in _tabs) tab.SetCssClasses(each == name ? ["tab", "chosen"] : ["tab"]);
    }

    private static uint Closest(int[] all, int value) => (uint)Array.IndexOf(all, all.MinBy(one => Math.Abs(one - value)));

    private async Task ListMicrophonesAsync(string chosen)
    {
        _microphones = Microphone.Choices(await Task.Run(Microphone.Connected), chosen);
        _microphone.SetModel(Gtk.StringList.New([.. _microphones.Select(one => one.Shown)]));
        _microphone.SetSelected((uint)Math.Max(0, _microphones.FindIndex(one => one.Name == chosen)));
    }

    // ----- phones. These take effect right away, without Save.

    private void OnPaired() => Ui.Post(() =>
    {
        var before = _phoneList.ObserveChildren().GetNItems();
        ListPhones();
        if (_settings.PhoneLink.Phones.Count > before) EndPairing($"{_settings.PhoneLink.Phones[^1].Name} is connected.");
    });

    private void ListPhones()
    {
        _phoneList.Clear();
        foreach (var phone in _settings.PhoneLink.Phones)
            _phoneList.Append(Ui.Row(8, Ui.Words(phone.Name).Place(wide: true), Ui.Button("Remove", () => _phones.Remove(phone)).Named($"Remove {phone.Name}")).Place(top: 8));
    }

    private async Task PairAsync()
    {
        _pair.SetSensitive(false);
        _phoneNote.SetVisible(false);
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            // Better to hear about it here than on the phone.
            await ClaudeCode.CheckAsync(limit.Token);
            if (!Window.GetVisible()) return;
            _pairCode.SetText(_phones.Invite());
            _pairAddress.SetText(_phones.Address);
            _pairPanel.SetVisible(true);
            _pair.SetLabel("Get another code");
            _codeEnds.Start(PhoneLink.CodeLasts);
        }
        catch (Exception error) { TellAboutPhones(error is ProviderException ? error.Message : "Couldn't check whether Claude Code is signed in.", isError: true); }
        finally { _pair.SetSensitive(true); }
    }

    private void EndPairing(string note)
    {
        _codeEnds.Stop();
        _pairPanel.SetVisible(false);
        _pair.SetLabel("Connect a phone");
        TellAboutPhones(note);
    }

    private void TellAboutPhones(string text, bool isError = false)
    {
        Say(_phoneNote, text, isError);
        _phoneNote.SetVisible(true);
    }

    private static void Say(Gtk.Label label, string text, bool isError = false)
    {
        label.SetText(text);
        if (isError) label.AddCssClass("bad");
        else label.RemoveCssClass("bad");
        if (label.GetMapped()) label.Tell(text);
    }

    // ----- the AI

    private void Stash()
    {
        if (_shown is not { } draft) return;
        draft.Key = _key.GetText().Trim();
        draft.Model = _model.GetText().Trim();
        draft.BaseUrl = _address.GetText().Trim();
        draft.Coordinates = (CoordinateStyle)_coordinates.GetSelected();
    }

    private void OnProvider()
    {
        Stash();
        _lookup.Cancel();
        var draft = _shown = _drafts[(int)_providers.GetSelected()];
        var provider = draft.Provider;
        _key.SetText(draft.Key);
        _keyLabel.SetText(provider.NeedsKey ? "API key" : "API key, if it needs one");
        _getKey.SetVisible(provider.KeyPage is not null);
        _model.SetText(draft.Model);
        _address.SetText(draft.BaseUrl);
        _coordinates.SetSelected((uint)draft.Coordinates);
        // Claude and OpenAI each have one address and one position style, so there's nothing to choose.
        _connectionPanel.SetVisible(provider.Protocol == Protocol.ChatCompletions);

        // Whatever was being looked up belonged to the one shown before.
        _load.SetSensitive(true);
        var plan = provider.Protocol == Protocol.ClaudeCode;
        _planPanel.SetVisible(plan);
        _keyPanel.SetVisible(!plan);
        _load.SetVisible(!plan);
        ListModels(plan ? ClaudeCode.Models : draft.Models);
        if (plan)
        {
            Say(_modelNote, "Sonnet is quick and costs less to use. Opus is more capable and costs more.");
            _ = CheckPlanAsync();
        }
        else if (provider.IsOllama)
        {
            // Ollama has no key. One saved by an earlier version still shows, so that it can be taken out.
            if (draft.Key.Length == 0) _keyPanel.SetVisible(false);
            _ = ScanOllamaAsync(draft);
        }
        else Say(_modelNote, "It has to be able to see images and use tools.");
        _load.SetLabel(provider.IsOllama ? "Look again" : "Check key and list models");
    }

    private void ListModels(IReadOnlyList<string> models)
    {
        _choose.SetVisible(models.Count > 0);
        var list = Ui.Column(0);
        foreach (var model in models)
        {
            var label = Gtk.Label.New(model);
            label.SetXalign(0);
            var button = Gtk.Button.New();
            button.SetChild(label);
            button.OnClicked += (_, _) => { _model.SetText(model); _models.Popdown(); };
            list.Append(button);
        }
        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetPropagateNaturalHeight(true);
        scroll.SetPropagateNaturalWidth(true);
        scroll.SetMaxContentHeight(320);
        scroll.SetChild(list);
        _models.SetChild(scroll);
    }

    /// <summary>Fills the list with the models Ollama has on this PC.</summary>
    private async Task ScanOllamaAsync(Draft draft)
    {
        var lookup = LookUp();
        _load.SetSensitive(false);
        Say(_modelNote, "Looking for models on this PC…");
        try
        {
            var found = await ModelCatalog.ScanOllamaAsync(Probe(draft), draft.Key, lookup.Token);
            if (_lookup != lookup) return;
            draft.Models = found.Usable;
            ListModels(draft.Models);
            var typed = _model.GetText().Trim();
            // A model that isn't there can't be what they want, and the built-in suggestion often isn't.
            _model.SetText(found.Usable.FirstOrDefault(name => OllamaModels.Same(name, typed)) ?? (found.Usable.Count > 0 && !found.Has(typed) ? found.Usable[0] : typed));
            Say(_modelNote, Describe(found));
        }
        catch (Exception error)
        {
            if (_lookup == lookup) Say(_modelNote, error is ProviderException ? $"{error.Message} Open Ollama, then choose Look again." : "Ollama took too long to answer. Choose Look again to retry.", isError: true);
        }
        finally { if (_lookup == lookup) _load.SetSensitive(true); }
    }

    /// <summary>Starts asking a provider something, for up to half a minute, and drops whatever was being asked before.</summary>
    private CancellationTokenSource LookUp()
    {
        _lookup.Cancel();
        return _lookup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    }

    /// <summary>The provider with the edits that haven't been saved yet.</summary>
    private static ProviderSettings Probe(Draft draft) => new() { Id = draft.Provider.Id, Name = draft.Name, Protocol = draft.Provider.Protocol, BaseUrl = draft.BaseUrl };

    private async Task CheckPlanAsync()
    {
        var lookup = LookUp();
        Say(_planNote, "Checking…");
        try
        {
            var answer = await ClaudeCode.CheckAsync(lookup.Token);
            if (_lookup == lookup) Say(_planNote, answer);
        }
        catch (Exception error)
        {
            if (_lookup == lookup) Say(_planNote, error is ProviderException ? error.Message : "Couldn't check whether Claude Code is signed in.", isError: true);
        }
    }

    private void OnGetKey()
    {
        if (_shown?.Provider.KeyPage is { } page && !Browser.Open(new Uri(page))) Say(_modelNote, $"Couldn't open your browser. The page is {page}", isError: true);
    }

    private async Task LoadModelsAsync()
    {
        Stash();
        var draft = _shown!;
        if (draft.Provider.IsOllama)
        {
            await ScanOllamaAsync(draft);
            return;
        }
        if (draft.Provider.NeedsKey && draft.Key.Length == 0)
        {
            Say(_modelNote, "Enter an API key first.", isError: true);
            return;
        }
        var lookup = LookUp();
        _load.SetSensitive(false);
        Say(_modelNote, "Checking…");
        try
        {
            var models = await ModelCatalog.ListAsync(Probe(draft), draft.Key, lookup.Token);
            if (_lookup != lookup) return;
            draft.Models = models;
            ListModels(models);
            var typed = _model.GetText();
            Say(_modelNote, models.Count == 0 ? "Connected, but it didn't list any models. Type the name yourself."
                : models.Contains(typed) || typed.Length == 0 ? "Connected. Choose any model from the list."
                : $"Connected, but {typed} isn't in the list. Choose another.");
        }
        catch (Exception error)
        {
            if (_lookup == lookup) Say(_modelNote, error is ProviderException ? error.Message : error is OperationCanceledException ? $"{draft.Name} took too long to answer. Try again." : "That didn't work. Check the key and web address.", isError: true);
        }
        finally { if (_lookup == lookup) _load.SetSensitive(true); }
    }

    // ----- saving

    /// <summary>Says what's wrong, and goes to where it can be put right.</summary>
    private void Tell(string problem, string? page = null, Gtk.Widget? field = null)
    {
        Say(_problem, problem, isError: true);
        if (page is null) return;
        ShowPage(page);
        field?.GrabFocus();
    }

    private void Save()
    {
        _problem.SetText("");
        Stash();
        var chosen = _shown!;
        if (chosen.Provider.NeedsKey && chosen.Key.Length == 0) { Tell("Enter an API key.", "AI", _key); return; }
        if (chosen.Model.Length == 0) { Tell("Choose a model.", "AI", _model); return; }
        var plan = chosen.Provider.Protocol == Protocol.ClaudeCode;
        if (plan && ClaudeCode.Find() is null) { Tell("Install Claude Code and sign in first.", "AI", _providers); return; }
        Uri? uri = null;
        if (!plan && (!Uri.TryCreate(chosen.BaseUrl, UriKind.Absolute, out uri) || uri.Scheme is not ("http" or "https"))) { Tell("Enter a full web address, starting with https://.", "AI", _address); return; }
        if (uri is { Scheme: "http", IsLoopback: false } && chosen.Key.Length > 0) { Tell("Use https://, or your key could be read by others on the network.", "AI", _address); return; }
        // Empty for somebody who binds keys in Hyprland's own settings.
        var (talk, type) = (_talk.GetText().Trim(), _type.GetText().Trim());
        var (talks, types) = (HotKey.TryParse(talk, out var talkModifiers, out var talkKey), HotKey.TryParse(type, out var typeModifiers, out var typeKey));
        if (talk.Length > 0 && !talks) { Tell("The shortcut to talk won't work. Try something like Ctrl+Space.", "General", _talk); return; }
        if (type.Length > 0 && !types) { Tell("The shortcut to type won't work. Try something like Ctrl+Shift+Space.", "General", _type); return; }
        if (talks && types && (talkModifiers, talkKey) == (typeModifiers, typeKey)) { Tell("Talking and typing need different shortcuts.", "General", _type); return; }

        var starts = _startup.On;
        var changesStartup = _start.GetActive() != starts;
        try { if (changesStartup) _startup.Set(!starts); }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException)
        {
            Tell("Couldn't change whether Cloudive starts when you sign in.", "General", _start);
            return;
        }

        // On a copy first, so that either all of it is saved or nothing changes.
        var trial = _settings.Copy();
        bool saved;
        try
        {
            Apply(trial);
            saved = trial.Save();
        }
        // The key that protects the API keys couldn't be made.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { saved = false; }
        if (!saved)
        {
            try { if (changesStartup) _startup.Set(starts); }
            catch (Exception error) when (error is UnauthorizedAccessException or IOException) { }
            Tell("Couldn't save your settings. Check that this PC isn't out of space, then try again.");
            return;
        }
        var before = Conversation();
        Apply(_settings);
        Saved?.Invoke(before != Conversation());
        Window.Close();
    }

    /// <summary>What a conversation starts out with, and can't change partway.</summary>
    private (string, string, string, CoordinateStyle, string, string, Speed) Conversation() =>
        (_settings.Provider.Id, _settings.Provider.Model, _settings.Provider.BaseUrl, _settings.Provider.Coordinates, AppSettings.GetKey(_settings.Provider), _settings.CustomInstructions, _settings.Speed);

    private void Apply(AppSettings settings)
    {
        foreach (var draft in _drafts)
        {
            var provider = settings.Providers.First(p => p.Id == draft.Provider.Id);
            AppSettings.SetKey(provider, draft.Key);
            provider.Model = draft.Model;
            provider.BaseUrl = draft.BaseUrl;
            provider.Coordinates = draft.Coordinates;
        }
        settings.ActiveProvider = _shown!.Provider.Id;
        settings.Speed = (Speed)_speed.GetSelected();
        settings.ResumeAfterSeconds = Resumes[_resume.GetSelected()];
        settings.AskBefore = _askBefore.Text().Trim();
        settings.CustomInstructions = _instructions.Text().Trim();
        settings.Shortcut = _talk.GetText().Trim();
        settings.TypeShortcut = _type.GetText().Trim();
        settings.KeepHistoryDays = Keeps[_keep.GetSelected()];
        settings.NewTaskEachTime = _newTask.GetActive();
        settings.CheckForUpdates = _updates.GetActive();
        if (_microphones.Count > 0) settings.Microphone = _microphones[(int)_microphone.GetSelected()].Name;
        settings.SpeechQuality = (SpeechQuality)_speech.GetSelected();
        settings.ReadAloud = (ReadAloud)_aloud.GetSelected();
        settings.Appearance = (Appearance)_appearance.GetSelected();
        settings.BarSize = Sizes[_size.GetSelected()];
        // Left alone if it wasn't changed here, because the bar may have been dragged since this opened.
        if (_place.GetSelected() == _placeBefore) return;
        settings.BarPlace = (BarPlace)_place.GetSelected();
        settings.BarX = settings.BarY = null;
    }
}
