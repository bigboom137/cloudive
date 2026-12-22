using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Cloudive.Agent;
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
    private Draft? _shown;

    public SettingsWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        // The key field shouldn't end up in a screenshot if a task is running.
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            Win32.SetWindowDisplayAffinity(handle, Win32.WDA_EXCLUDEFROMCAPTURE);
            ColorTitleBar();
        };

        Skin.Changed += ColorTitleBar;
        Closed += (_, _) => Skin.Changed -= ColorTitleBar;

        Loaded += (_, _) =>
        {
            var rise = new System.Windows.Media.TranslateTransform(0, 18);
            Sections.RenderTransform = rise;
            Sections.Opacity = 0;
            Motion.To(Sections, OpacityProperty, 1, 260);
            Motion.To(rise, System.Windows.Media.TranslateTransform.YProperty, 0, 340);
            foreach (var (cloud, distance, time) in new[] { (FarCloud, 34, 9000), (MiddleCloud, -26, 12000), (NearCloud, 16, 15000) })
                Motion.Loop(cloud, System.Windows.Media.TranslateTransform.XProperty, 0, distance, time);
        };

        VersionText.Text = $"Cloudive {typeof(SettingsWindow).Assembly.GetName().Version!.ToString(3)}";
        SpeedBox.SelectedIndex = (int)settings.Speed;
        ResumeBox.SelectedIndex = settings.ResumeAfterSeconds switch { 0 => 0, <= 3 => 1, _ => 2 };
        AskBefore.Text = settings.AskBefore;
        Instructions.Text = settings.CustomInstructions;
        Shortcut.Text = settings.Shortcut;
        SpeechBox.SelectedIndex = (int)settings.SpeechQuality;
        AppearanceBox.SelectedIndex = (int)settings.Appearance;

        var drafts = settings.Providers.Select(p => new Draft(p)).ToList();
        Providers.ItemsSource = drafts;
        Providers.SelectedItem = drafts.First(d => d.Provider == settings.Provider);
    }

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
        else Note("It has to be able to see images and use tools.");
    }

    private async Task CheckPlanAsync()
    {
        PlanNote.Text = "Checking…";
        PlanNote.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            PlanNote.Text = await ClaudeCode.CheckAsync(limit.Token);
        }
        catch (Exception error)
        {
            PlanNote.Text = error is ProviderException ? error.Message : "Couldn't check whether Claude Code is signed in.";
            PlanNote.SetResourceReference(TextBlock.ForegroundProperty, "Coral");
        }
    }

    private void Note(string text, bool isError = false)
    {
        ModelNote.Text = text;
        ModelNote.SetResourceReference(TextBlock.ForegroundProperty, isError ? "Coral" : "TextQuiet");
    }

    private void OnGetKey(object sender, RoutedEventArgs e)
    {
        if (_shown?.Provider.KeyPage is { } page) Process.Start(new ProcessStartInfo(page) { UseShellExecute = true });
    }

    private async void OnLoadModels(object sender, RoutedEventArgs e)
    {
        Stash();
        var draft = _shown!;
        if (draft.Provider.NeedsKey && draft.Key.Length == 0)
        {
            Note("Enter an API key first.", isError: true);
            return;
        }

        LoadButton.IsEnabled = false;
        Note("Checking…");
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var probe = new ProviderSettings { Id = draft.Provider.Id, Name = draft.Name, Protocol = draft.Provider.Protocol, BaseUrl = draft.BaseUrl };
            draft.Models = await ModelCatalog.ListAsync(probe, draft.Key, limit.Token);
            if (_shown != draft) return;
            var typed = Model.Text;
            Model.ItemsSource = draft.Models;
            Model.Text = typed;
            Note(draft.Models.Count == 0 ? "Connected, but it didn't list any models. Type the name yourself."
                : draft.Models.Contains(typed) || typed.Length == 0 ? "Connected. Choose any model from the list."
                : $"Connected, but {typed} isn't in the list. Choose another.");
        }
        catch (Exception error)
        {
            if (_shown == draft) Note(error is ProviderException ? error.Message : "That didn't work. Check the key and web address.", isError: true);
        }
        finally
        {
            LoadButton.IsEnabled = true;
        }
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        Stash();
        var chosen = _shown!;
        if (chosen.Provider.NeedsKey && chosen.Key.Length == 0) { Problem.Text = "Enter an API key."; return; }
        if (chosen.Model.Length == 0) { Problem.Text = "Choose a model."; return; }
        var plan = chosen.Provider.Protocol == Protocol.ClaudeCode;
        if (plan && ClaudeCode.Find() is null) { Problem.Text = "Install Claude Code and sign in first."; return; }
        Uri? uri = null;
        if (!plan && (!Uri.TryCreate(chosen.BaseUrl, UriKind.Absolute, out uri) || uri.Scheme is not ("http" or "https"))) { Problem.Text = "Enter a full web address, starting with https://."; return; }
        if (uri is { Scheme: "http", IsLoopback: false } && chosen.Key.Length > 0) { Problem.Text = "Use https://, or your key could be read by others on the network."; return; }
        if (!HotKey.TryParse(Shortcut.Text, out _, out _)) { Problem.Text = "That shortcut won't work. Try something like Ctrl+Space."; return; }

        foreach (Draft draft in Providers.ItemsSource)
        {
            AppSettings.SetKey(draft.Provider, draft.Key);
            draft.Provider.Model = draft.Model;
            draft.Provider.BaseUrl = draft.BaseUrl;
            draft.Provider.Coordinates = draft.Coordinates;
        }
        _settings.ActiveProvider = chosen.Provider.Id;
        _settings.Speed = (Speed)SpeedBox.SelectedIndex;
        _settings.ResumeAfterSeconds = int.Parse((string)((ComboBoxItem)ResumeBox.SelectedItem).Tag);
        _settings.AskBefore = AskBefore.Text.Trim();
        _settings.CustomInstructions = Instructions.Text.Trim();
        _settings.Shortcut = Shortcut.Text.Trim();
        _settings.SpeechQuality = (SpeechQuality)SpeechBox.SelectedIndex;
        _settings.Appearance = (Appearance)AppearanceBox.SelectedIndex;
        _settings.Save();
        Saved?.Invoke();
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    public event Action? Saved;
}
