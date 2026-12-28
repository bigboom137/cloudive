using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Cloudive.Agent;
using Cloudive.Link;
using Cloudive.Native;
using Cloudive.Providers;
using Cloudive.Voice;

namespace Cloudive.UI;

public partial class SettingsWindow : Window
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
        public override string ToString() => Name;
    }

    private readonly AppSettings _settings;
    /// <summary>Tests swap this, so that nothing is written.</summary>
    internal Func<AppSettings, bool> Store { get; init; } = settings => settings.Save();
    private Draft? _shown;
    private readonly int _place;
    private readonly PhoneLink? _phones;
    private readonly Startup _startup;
    /// <summary>What's being asked of a provider for the one shown. Switching to another ends it, and so does asking again.</summary>
    private CancellationTokenSource _lookup = new();
    private readonly System.Windows.Threading.DispatcherTimer _codeEnds = new() { Interval = PhoneLink.CodeLasts };

    internal SettingsWindow(AppSettings settings, PhoneLink? phones = null, Startup? startup = null)
    {
        (_settings, _phones, _startup) = (settings, phones, startup ?? Startup.OfWindows);
        InitializeComponent();
        Tabs.SelectedItem = AiTab;
        // The key field shouldn't end up in a screenshot if a task is running.
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            Win32.SetWindowDisplayAffinity(handle, Win32.WDA_EXCLUDEFROMCAPTURE);
            ColorTitleBar();
            KeepOnScreen(handle);
        };
        Closed += (_, _) => _lookup.Cancel();

        Skin.Changed += ColorTitleBar;
        Closed += (_, _) => Skin.Changed -= ColorTitleBar;

        Loaded += (_, _) =>
        {
            var rise = new System.Windows.Media.TranslateTransform(0, 18);
            Tabs.RenderTransform = rise;
            Tabs.Opacity = 0;
            Motion.To(Tabs, OpacityProperty, 1, 260);
            Motion.To(rise, System.Windows.Media.TranslateTransform.YProperty, 0, 340);
            foreach (var (cloud, distance, time) in new[] { (FarCloud, 34, 9000), (MiddleCloud, -26, 12000), (NearCloud, 16, 15000) })
                Motion.Loop(cloud, System.Windows.Media.TranslateTransform.XProperty, 0, distance, time);
            // The arrow keys then go through the tabs right away.
            AiTab.Focus();
        };

        VersionText.Text = $"Cloudive {typeof(SettingsWindow).Assembly.GetName().Version!.ToString(3)}";
        SpeedBox.SelectedIndex = (int)settings.Speed;
        ResumeBox.SelectedIndex = settings.ResumeAfterSeconds switch { 0 => 0, <= 3 => 1, _ => 2 };
        AskBefore.Text = settings.AskBefore;
        Instructions.Text = settings.CustomInstructions;
        Shortcut.Text = settings.Shortcut;
        TypeShortcut.Text = settings.TypeShortcut;
        ListMicrophones(settings.Microphone);
        SpeechBox.SelectedIndex = (int)settings.SpeechQuality;
        AppearanceBox.SelectedIndex = (int)settings.Appearance;
        if (settings.BarX is not null) PlaceBox.Items.Add(new ComboBoxItem { Content = "Where I dragged it" });
        PlaceBox.SelectedIndex = _place = settings.BarX is not null ? PlaceBox.Items.Count - 1 : (int)settings.BarPlace;
        SizeBox.SelectedItem = SizeBox.Items.Cast<ComboBoxItem>().MinBy(item => Math.Abs(Number(item) - settings.BarSize));
        HistoryBox.SelectedItem = HistoryBox.Items.Cast<ComboBoxItem>().MinBy(item => Math.Abs(Number(item) - settings.KeepHistoryDays));
        AloudBox.SelectedIndex = (int)settings.ReadAloud;
        NewTaskBox.IsChecked = settings.NewTaskEachTime;
        UpdatesBox.IsChecked = settings.CheckForUpdates;
        StartupBox.IsChecked = _startup.On;

        var drafts = settings.Providers.Select(p => new Draft(p)).ToList();
        Providers.ItemsSource = drafts;
        Providers.SelectedItem = drafts.First(d => d.Provider == settings.Provider);

        ListPhones();
        _codeEnds.Tick += (_, _) => EndPairing("That code has run out. Get another when you're ready.");
        if (phones is null) return;
        void Paired() => Dispatcher.InvokeAsync(() =>
        {
            var added = _settings.PhoneLink.Phones.Count > Phones.Children.Count;
            ListPhones();
            if (added) EndPairing($"{_settings.PhoneLink.Phones[^1].Name} is connected.");
        });
        phones.Changed += Paired;
        Closed += (_, _) =>
        {
            phones.Changed -= Paired;
            _codeEnds.Stop();
            phones.CancelInvitation();
        };
    }

    // ----- phones. These take effect right away, without Save.

    private void ListPhones()
    {
        Phones.Children.Clear();
        foreach (var phone in _settings.PhoneLink.Phones)
        {
            var remove = new Button { Content = "Remove", Height = 32, Margin = new Thickness(8, 0, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetName(remove, $"Remove {phone.Name}");
            remove.Click += (_, _) => _phones?.Remove(phone);
            DockPanel.SetDock(remove, Dock.Right);
            var name = new TextBlock { Text = phone.Name, Style = (Style)FindResource("Body"), VerticalAlignment = VerticalAlignment.Center };
            Phones.Children.Add(new DockPanel { Margin = new Thickness(0, 8, 0, 0), Children = { remove, name } });
        }
    }

    private async void OnPair(object sender, RoutedEventArgs e)
    {
        if (_phones is null) return;
        PairButton.IsEnabled = false;
        PhoneNote.Visibility = Visibility.Collapsed;
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            // Better to hear about it here than on the phone.
            await ClaudeCode.CheckAsync(limit.Token);
            if (!IsLoaded) return;
            ShowPairing(_phones.Invite(), _phones.Address);
        }
        catch (Exception error)
        {
            TellAboutPhones(error is ProviderException ? error.Message : "Couldn't check whether Claude Code is signed in.", isError: true);
        }
        finally { PairButton.IsEnabled = true; }
    }

    internal void ShowPairing(string code, string address)
    {
        (PairCode.Text, PairAddress.Text) = (code, address);
        PairPanel.Visibility = Visibility.Visible;
        PairButton.Content = "Get another code";
        _codeEnds.Stop();
        _codeEnds.Start();
    }

    private void EndPairing(string note)
    {
        _codeEnds.Stop();
        PairPanel.Visibility = Visibility.Collapsed;
        PairButton.Content = "Connect a phone";
        TellAboutPhones(note);
    }

    private void TellAboutPhones(string text, bool isError = false)
    {
        PhoneNote.Text = text;
        PhoneNote.SetResourceReference(TextBlock.ForegroundProperty, isError ? "Coral" : "TextQuiet");
        PhoneNote.Visibility = Visibility.Visible;
        PhoneNote.Announce(text);
    }

    /// <summary>Makes it fit on a small screen, or one where everything is enlarged, so that Save is always in reach.</summary>
    private void KeepOnScreen(nint handle)
    {
        var screen = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
        var area = new Rect(screen.X / dpi, screen.Y / dpi, screen.Width / dpi, screen.Height / dpi);
        if (Height <= area.Height && Width <= area.Width) return;
        (MinWidth, MinHeight) = (Math.Min(MinWidth, area.Width), Math.Min(MinHeight, area.Height));
        (Width, Height) = (Math.Min(Width, area.Width), Math.Min(Height, area.Height));
        Win32.SetWindowPos(handle, 0, (int)(screen.X + (screen.Width - Width * dpi) / 2), (int)(screen.Y + (screen.Height - Height * dpi) / 2), 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
    }

    private static int Number(object item) => int.Parse((string)((ComboBoxItem)item).Tag);

    private void ColorTitleBar() =>
        Win32.SetTitleBarColor(new WindowInteropHelper(this).Handle, ((System.Windows.Media.SolidColorBrush)FindResource("SkyTop")).Color);

    private void Stash()
    {
        if (_shown is not { } draft) return;
        draft.Key = Key.Password.Trim();
        draft.Model = Model.Text.Trim();
        draft.BaseUrl = BaseUrl.Text.Trim();
        draft.Coordinates = (CoordinateStyle)Coordinates.SelectedIndex;
    }

    private void OnProvider(object sender, SelectionChangedEventArgs e)
    {
        Stash();
        _lookup.Cancel();
        var draft = _shown = (Draft)Providers.SelectedItem;
        var provider = draft.Provider;
        Key.Password = draft.Key;
        KeyLabel.Text = provider.NeedsKey ? "API key" : "API key, if it needs one";
        KeyLink.Inlines.Clear();
        if (provider.KeyPage is not null) KeyLink.Inlines.Add("Get a key");
        Model.ItemsSource = draft.Models;
        Model.Text = draft.Model;
        BaseUrl.Text = draft.BaseUrl;
        Coordinates.SelectedIndex = (int)draft.Coordinates;
        // Claude and OpenAI each have one address and one position style, so there's nothing to choose.
        ConnectionPanel.Visibility = provider.Protocol == Protocol.ChatCompletions ? Visibility.Visible : Visibility.Collapsed;

        // Whatever was being looked up belonged to the one shown before.
        LoadButton.IsEnabled = true;
        var plan = provider.Protocol == Protocol.ClaudeCode;
        PlanPanel.Visibility = plan ? Visibility.Visible : Visibility.Collapsed;
        KeyPanel.Visibility = LoadButton.Visibility = plan ? Visibility.Collapsed : Visibility.Visible;
        if (plan)
        {
            Model.ItemsSource = ClaudeCode.Models;
            Model.Text = draft.Model;
            Note("Sonnet is quick and costs less to use. Opus is more capable and costs more.");
            _ = CheckPlanAsync();
        }
        else if (provider.IsOllama)
        {
            // Ollama has no key. One saved by an earlier version still shows, so that it can be taken out.
            if (draft.Key.Length == 0) KeyPanel.Visibility = Visibility.Collapsed;
            _ = ScanOllamaAsync(draft);
        }
        else Note("It has to be able to see images and use tools.");
        LoadButton.Content = provider.IsOllama ? "Look again" : "Check key and list models";
    }

    /// <summary>Fills the list with the models Ollama has on this PC.</summary>
    private async Task ScanOllamaAsync(Draft draft)
    {
        var lookup = LookUp();
        LoadButton.IsEnabled = false;
        Note("Looking for models on this PC…");
        try
        {
            var found = await ModelCatalog.ScanOllamaAsync(Probe(draft), draft.Key, lookup.Token);
            if (_lookup != lookup) return;
            draft.Models = found.Usable;
            var typed = Model.Text.Trim();
            Model.ItemsSource = draft.Models;
            // A model that isn't there can't be what they want, and the built-in suggestion often isn't.
            Model.Text = found.Usable.FirstOrDefault(name => OllamaModels.Same(name, typed))
                ?? (found.Usable.Count > 0 && !found.Has(typed) ? found.Usable[0] : typed);
            Note(Describe(found));
        }
        catch (Exception error)
        {
            if (_lookup == lookup) Note(error is ProviderException ? $"{error.Message} Open Ollama, then choose Look again." : "Ollama took too long to answer. Choose Look again to retry.", isError: true);
        }
        finally
        {
            if (_lookup == lookup) LoadButton.IsEnabled = true;
        }
    }

    /// <summary>Starts asking a provider something, for up to half a minute, and drops whatever was being asked before.</summary>
    private CancellationTokenSource LookUp()
    {
        _lookup.Cancel();
        return _lookup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    }

    internal static string Describe(OllamaModels found)
    {
        var text = found.Usable.Count switch
        {
            0 => "Ollama has no models on this PC that can see images and use tools. To get one, run: ollama pull qwen3-vl",
            1 => "Found 1 model that can see images and use tools.",
            var count => $"Found {count} models that can see images and use tools.",
        };
        if (found.Unsuited.Count > 0) text += $" Left out, because they can't: {string.Join(", ", found.Unsuited)}.";
        if (found.Online.Count > 0) text += $" Left out, because they run on Ollama's servers: {string.Join(", ", found.Online)}.";
        if (found.Usable.Count > 0) text += " If it loses track of what it's doing, raise the context length in Ollama's settings, to 32k or more if your PC can manage it.";
        return text;
    }

    /// <summary>The provider with the edits that haven't been saved yet.</summary>
    private static ProviderSettings Probe(Draft draft) =>
        new() { Id = draft.Provider.Id, Name = draft.Name, Protocol = draft.Provider.Protocol, BaseUrl = draft.BaseUrl };

    private async Task CheckPlanAsync()
    {
        var lookup = LookUp();
        PlanNote.Text = "Checking…";
        PlanNote.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        try
        {
            var answer = await ClaudeCode.CheckAsync(lookup.Token);
            if (_lookup == lookup) PlanNote.Text = answer;
        }
        catch (Exception error)
        {
            if (_lookup != lookup) return;
            PlanNote.Text = error is ProviderException ? error.Message : "Couldn't check whether Claude Code is signed in.";
            PlanNote.SetResourceReference(TextBlock.ForegroundProperty, "Coral");
        }
    }

    private void Note(string text, bool isError = false)
    {
        ModelNote.Text = text;
        ModelNote.SetResourceReference(TextBlock.ForegroundProperty, isError ? "Coral" : "TextQuiet");
        if (IsLoaded) ModelNote.Announce(text);
    }

    private void OnGetKey(object sender, RoutedEventArgs e)
    {
        if (_shown?.Provider.KeyPage is { } page && !Browser.Open(new Uri(page))) Note($"Couldn't open your browser. The page is {page}", isError: true);
    }

    private async void OnLoadModels(object sender, RoutedEventArgs e)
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
            Note("Enter an API key first.", isError: true);
            return;
        }

        var lookup = LookUp();
        LoadButton.IsEnabled = false;
        Note("Checking…");
        try
        {
            var models = await ModelCatalog.ListAsync(Probe(draft), draft.Key, lookup.Token);
            if (_lookup != lookup) return;
            draft.Models = models;
            var typed = Model.Text;
            Model.ItemsSource = draft.Models;
            Model.Text = typed;
            Note(draft.Models.Count == 0 ? "Connected, but it didn't list any models. Type the name yourself."
                : draft.Models.Contains(typed) || typed.Length == 0 ? "Connected. Choose any model from the list."
                : $"Connected, but {typed} isn't in the list. Choose another.");
        }
        catch (Exception error)
        {
            if (_lookup == lookup) Note(error is ProviderException ? error.Message : error is OperationCanceledException ? $"{draft.Name} took too long to answer. Try again." : "That didn't work. Check the key and web address.", isError: true);
        }
        finally
        {
            if (_lookup == lookup) LoadButton.IsEnabled = true;
        }
    }

    /// <summary>Says what's wrong, and goes to where it can be put right.</summary>
    private void Tell(string problem, TabItem? tab = null, UIElement? field = null)
    {
        Problem.Text = problem;
        Problem.Announce(problem);
        if (tab is null) return;
        Tabs.SelectedItem = tab;
        // What's on a tab can't get the keyboard before it's laid out.
        UpdateLayout();
        field?.Focus();
    }

    private void OnSave(object sender, RoutedEventArgs e) => Save();

    internal void Save()
    {
        Problem.Text = "";
        Stash();
        var chosen = _shown!;
        if (chosen.Provider.NeedsKey && chosen.Key.Length == 0) { Tell("Enter an API key.", AiTab, Key); return; }
        if (chosen.Model.Length == 0) { Tell("Choose a model.", AiTab, Model); return; }
        var plan = chosen.Provider.Protocol == Protocol.ClaudeCode;
        if (plan && ClaudeCode.Find() is null) { Tell("Install Claude Code and sign in first.", AiTab, Providers); return; }
        Uri? uri = null;
        if (!plan && (!Uri.TryCreate(chosen.BaseUrl, UriKind.Absolute, out uri) || uri.Scheme is not ("http" or "https"))) { Tell("Enter a full web address, starting with https://.", AiTab, BaseUrl); return; }
        if (uri is { Scheme: "http", IsLoopback: false } && chosen.Key.Length > 0) { Tell("Use https://, or your key could be read by others on the network.", AiTab, BaseUrl); return; }
        if (!HotKey.TryParse(Shortcut.Text, out var talkModifiers, out var talkKey)) { Tell("The shortcut to talk won't work. Try something like Ctrl+Space.", GeneralTab, Shortcut); return; }
        if (!HotKey.TryParse(TypeShortcut.Text, out var typeModifiers, out var typeKey)) { Tell("The shortcut to type won't work. Try something like Ctrl+Shift+Space.", GeneralTab, TypeShortcut); return; }
        if ((talkModifiers, talkKey) == (typeModifiers, typeKey)) { Tell("Talking and typing need different shortcuts.", GeneralTab, TypeShortcut); return; }

        var starts = _startup.On;
        // Only when it was changed here, because Windows has a setting of its own for this.
        var changesStartup = StartupBox.IsChecked != starts;
        try { if (changesStartup) _startup.Set(!starts); }
        catch (Exception error) when (error is UnauthorizedAccessException or SecurityException or IOException)
        {
            Tell("Windows didn't let Cloudive change whether it starts when you sign in.", GeneralTab, StartupBox);
            return;
        }

        // On a copy first, so that either all of it is saved or nothing changes.
        var trial = _settings.Copy();
        Apply(trial);
        if (!Store(trial))
        {
            try { if (changesStartup) _startup.Set(starts); }
            catch (Exception error) when (error is UnauthorizedAccessException or SecurityException or IOException) { }
            Tell("Couldn't save your settings. Check that this PC isn't out of space, then try again.");
            return;
        }
        var before = Conversation();
        Apply(_settings);
        Saved?.Invoke(before != Conversation());
        Close();
    }

    /// <summary>What a conversation starts out with, and can't change partway.</summary>
    private (string, string, string, CoordinateStyle, string, string, Speed) Conversation() =>
        (_settings.Provider.Id, _settings.Provider.Model, _settings.Provider.BaseUrl, _settings.Provider.Coordinates, AppSettings.GetKey(_settings.Provider), _settings.CustomInstructions, _settings.Speed);

    private void Apply(AppSettings settings)
    {
        foreach (Draft draft in Providers.ItemsSource)
        {
            var provider = settings.Providers.First(p => p.Id == draft.Provider.Id);
            AppSettings.SetKey(provider, draft.Key);
            provider.Model = draft.Model;
            provider.BaseUrl = draft.BaseUrl;
            provider.Coordinates = draft.Coordinates;
        }
        settings.ActiveProvider = _shown!.Provider.Id;
        settings.Speed = (Speed)SpeedBox.SelectedIndex;
        settings.ResumeAfterSeconds = Number(ResumeBox.SelectedItem);
        settings.AskBefore = AskBefore.Text.Trim();
        settings.CustomInstructions = Instructions.Text.Trim();
        settings.Shortcut = Shortcut.Text.Trim();
        settings.TypeShortcut = TypeShortcut.Text.Trim();
        settings.KeepHistoryDays = Number(HistoryBox.SelectedItem);
        settings.NewTaskEachTime = NewTaskBox.IsChecked == true;
        settings.CheckForUpdates = UpdatesBox.IsChecked == true;
        settings.Microphone = ChosenMicrophone;
        settings.SpeechQuality = (SpeechQuality)SpeechBox.SelectedIndex;
        settings.ReadAloud = (ReadAloud)AloudBox.SelectedIndex;
        settings.Appearance = (Appearance)AppearanceBox.SelectedIndex;
        settings.BarSize = Number(SizeBox.SelectedItem);
        // Left alone if it wasn't changed here, because the bar may have been dragged since this opened.
        if (PlaceBox.SelectedIndex != _place)
        {
            settings.BarPlace = (BarPlace)PlaceBox.SelectedIndex;
            settings.BarX = settings.BarY = null;
        }
    }

    private string ChosenMicrophone => (MicrophoneBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    private void ListMicrophones(string chosen)
    {
        MicrophoneBox.Items.Clear();
        foreach (var (name, shown) in Microphone.Choices(Microphone.Names(), chosen))
            MicrophoneBox.Items.Add(new ComboBoxItem { Content = shown, Tag = name, IsSelected = name == chosen });
    }

    /// <summary>One may have been plugged in since the window opened.</summary>
    private void OnListMicrophones(object? sender, EventArgs e) => ListMicrophones(ChosenMicrophone);

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    /// <summary>Raised after saving, with whether a conversation would have to start over for it.</summary>
    public event Action<bool>? Saved;
}
