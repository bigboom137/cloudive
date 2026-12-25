using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Cloudive.Agent;
using Cloudive.Native;

namespace Cloudive.UI;

/// <summary>What was asked before and what came of it, and the tasks the person saved to use again.</summary>
public partial class HistoryWindow : Window
{
    private const double TextSize = 15;

    /// <summary>A line in either list.</summary>
    /// <param name="Under">What's below it, in small letters.</param>
    private sealed record Row(string Title, string Under, string Group, object Item)
    {
        public string Spoken => $"{Title}, {Under}";
    }

    private readonly AppSettings _settings;
    private readonly History _history;
    private readonly DispatcherTimer _save;
    private List<Chat> _chats = [];
    private Chat? _shown;
    private int _shownTurns;
    private SavedTask? _task;
    private bool _loaded, _filling;
    private Action? _sure;

    /// <summary>To send again, as something new.</summary>
    public event Action<string>? AskClicked;
    /// <summary>To send as it is.</summary>
    public event Action<string>? RunClicked;
    /// <summary>To put in the bar, for the person to finish.</summary>
    public event Action<string>? WriteClicked;
    internal event Action<Chat>? GoOnClicked;
    public event Action? SettingsClicked;

    internal HistoryWindow(AppSettings settings, History history)
    {
        (_settings, _history) = (settings, history);
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            // What was asked before is nothing for the AI to see while it does something else.
            Win32.SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, Win32.WDA_EXCLUDEFROMCAPTURE);
            ColorTitleBar();
        };
        Skin.Changed += ColorTitleBar;
        _save = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = TimeSpan.FromMilliseconds(700) };
        _save.Tick += (_, _) => SaveTasks();
        _history.Changed += Refresh;
        Closed += (_, _) =>
        {
            Skin.Changed -= ColorTitleBar;
            _history.Changed -= Refresh;
            SaveTasks(tidy: true);
        };
        ListTasks();
        ShowTab();
        Refresh();
    }

    private void ColorTitleBar() =>
        Win32.SetTitleBarColor(new WindowInteropHelper(this).Handle, ((SolidColorBrush)FindResource("SkyTop")).Color);

    private static Visibility If(bool show) => show ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Opens the part with the saved tasks.</summary>
    public void ShowSaved() => SavedTab.IsChecked = true;
    public void ShowAsked() => AskedTab.IsChecked = true;

    private void OnTab(object sender, RoutedEventArgs e)
    {
        // The first time is before the rest of the window is there.
        if (IsInitialized) ShowTab();
    }

    private void ShowTab()
    {
        var saved = SavedTab.IsChecked == true;
        CloseSure();
        Asked.Visibility = If(!saved);
        Saved.Visibility = NewButton.Visibility = If(saved);
        if (!saved) SaveTasks(tidy: true);
        ShowPanels();
    }

    /// <summary>Shows what there is to show on the right, or an invitation if there's nothing.</summary>
    private void ShowPanels()
    {
        var saved = SavedTab.IsChecked == true;
        ReadPanel.Visibility = If(!saved && _shown is not null);
        EditPanel.Visibility = If(saved && _task is not null);
        ClearButton.Visibility = SearchPanel.Visibility = If(!saved && _chats.Count > 0);
        ListFooter.Visibility = If(saved || _chats.Count > 0);
        NoMatch.Visibility = If(!saved && _chats.Count > 0 && Asked.Items.Count == 0);
        // Until it has looked, it doesn't know.
        Empty.Visibility = If(saved ? _settings.SavedTasks.Count == 0 : _loaded && _chats.Count == 0);
        (EmptyTitle.Text, EmptyText.Text, EmptyButton.Content) = saved
            ? ("Save what you ask for often", "Things like “Tidy up my Downloads folder” or “Read me today's calendar”. Then they're one click away in the bar's … menu.", "New saved task")
            : _history.Keeps
                ? ("Clear skies so far", $"What you ask Cloudive to do shows up here for {(_settings.KeepHistoryDays == 1 ? "a day" : $"{_settings.KeepHistoryDays} days")}, so you can read it again or pick up where you left off. It stays on this PC.", "Ask for something")
                : ("History is turned off", "Turn it on in Settings to find what you asked for here. It would stay on this PC.", "Open settings");
    }

    private void OnEmpty(object sender, RoutedEventArgs e)
    {
        if (SavedTab.IsChecked == true) OnNew(sender, e);
        else if (_history.Keeps) WriteClicked?.Invoke("");
        else SettingsClicked?.Invoke();
    }

    // ----- what was asked

    private async void Refresh() => await LoadAsync();

    internal async Task LoadAsync()
    {
        _chats = await _history.AllAsync();
        _loaded = true;
        Filter();
    }

    internal static string When(DateTimeOffset at, DateTimeOffset now)
    {
        var (day, time) = (at.LocalDateTime, at.LocalDateTime.ToString("t", CultureInfo.CurrentCulture));
        return ChatLog.Group(at, now) switch
        {
            "Today" or "Yesterday" => time,
            "Earlier" => $"{day.ToString("d", CultureInfo.CurrentCulture)}, {time}",
            _ => $"{day.ToString("dddd", CultureInfo.CurrentCulture)}, {time}",
        };
    }

    /// <summary>Lists what fits the search, and stays on the one that was being read if that's still there.</summary>
    private void Filter()
    {
        var (now, had) = (DateTimeOffset.Now, Asked.IsKeyboardFocusWithin);
        var rows = _chats.Where(chat => History.Matches(chat, Search.Text)).Select(chat => new Row(chat.Title, When(chat.Last, now), ChatLog.Group(chat.Last, now), chat)).ToList();
        var chosen = rows.Find(row => ((Chat)row.Item).Id == _shown?.Id) ?? rows.FirstOrDefault();
        _filling = true;
        var list = new ListCollectionView(rows);
        list.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Row.Group)));
        Asked.ItemsSource = list;
        Asked.SelectedItem = chosen;
        _filling = false;
        if (had) FocusChosen(Asked);
        Show((Chat?)chosen?.Item);
        NoMatch.Text = $"Nothing here has “{Search.Text.Trim()}” in it.";
        ShowPanels();
        if (NoMatch.IsVisible) NoMatch.Announce(NoMatch.Text);
    }

    private void OnSearch(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = If(Search.Text.Length == 0);
        CloseSure();
        Filter();
    }

    private void OnSearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Down or Key.Enter) || Asked.Items.Count == 0) return;
        e.Handled = true;
        FocusChosen(Asked);
    }

    private static void FocusChosen(ListBox list)
    {
        if (list.SelectedItem is null) return;
        list.ScrollIntoView(list.SelectedItem);
        list.UpdateLayout();
        (list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem) as ListBoxItem)?.Focus();
    }

    private void OnAsked(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || Asked.SelectedItem is not Row row) return;
        CloseSure();
        Show((Chat)row.Item);
        ShowPanels();
    }

    private void Show(Chat? chat)
    {
        var (same, turns) = (chat is not null && chat.Id == _shown?.Id, _shownTurns);
        (_shown, _shownTurns) = (chat, chat?.Turns.Count ?? 0);
        // Written again only when something was added, so that it doesn't jump while somebody's reading.
        if (chat is null || (same && turns == _shownTurns)) return;
        Copied.Text = "";
        Entry.Document = Write(chat, TextSize * _settings.BarSize / 100.0);
        if (same) Entry.ScrollToEnd();
        else Entry.ScrollToHome();
        SaveButton.Visibility = AgainButton.Visibility = If(Request(chat) is not null);
    }

    /// <summary>What it started with.</summary>
    private static Turn? Request(Chat chat) => chat.Turns.Find(turn => turn.From == From.Person);

    private static FlowDocument Write(Chat chat, double size)
    {
        var document = new FlowDocument { PagePadding = new Thickness(6, 0, 6, 0), FontSize = size, LineHeight = size * 1.5, TextAlignment = TextAlignment.Left };
        foreach (var turn in chat.Turns)
        {
            var section = new Section { Margin = new Thickness(0, document.Blocks.Count == 0 ? 0 : size * 1.3, 0, 0) };
            var who = new Paragraph(new Run(turn.From switch { From.Person => "You", From.Cloudive => "Cloudive", _ => "It didn't work" }) { FontWeight = FontWeights.SemiBold })
            {
                FontSize = size * 0.85, LineHeight = size * 1.2, Margin = new Thickness(0, 0, 0, size * 0.3),
            };
            who.Inlines.Add(new Run($"  {turn.At.LocalDateTime.ToString("t", CultureInfo.CurrentCulture)}{(turn.Picture is null ? "" : ", with a picture")}"));
            who.SetResourceReference(TextElement.ForegroundProperty, turn.From == From.Trouble ? "Coral" : "TextQuiet");
            section.Blocks.Add(who);
            if (turn.From == From.Cloudive) WrittenAnswer.Add(section.Blocks, turn.Text, size, Browser.Open);
            else section.Blocks.Add(new Paragraph(new Run(turn.Text)) { Margin = new Thickness(0) });
            if (turn.From == From.Person)
            {
                (section.BorderThickness, section.Padding) = (new Thickness(3, 0, 0, 0), new Thickness(size * 0.8, size * 0.5, size * 0.8, size * 0.6));
                section.SetResourceReference(Block.BorderBrushProperty, "SkyBright");
                section.SetResourceReference(TextElement.BackgroundProperty, "Haze");
            }
            document.Blocks.Add(section);
        }
        return document;
    }

    internal static string Plain(Chat chat) => string.Join("\n\n", chat.Turns.Select(turn =>
        $"{(turn.From == From.Person ? "You" : "Cloudive")}: {(turn.From == From.Cloudive ? AnswerText.Plain(turn.Text) : turn.Text)}"));

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        if (_shown is null) return;
        try
        {
            Clipboard.SetText(Plain(_shown));
            Copied.Text = "Copied";
        }
        // Another app can be holding on to the clipboard.
        catch (System.Runtime.InteropServices.ExternalException) { Copied.Text = "Try again"; }
        Copied.Announce(Copied.Text);
    }

    private void OnGoOn(object sender, RoutedEventArgs e)
    {
        if (_shown is not null) GoOnClicked?.Invoke(_shown);
    }

    private void OnAgain(object sender, RoutedEventArgs e)
    {
        if (_shown is null || Request(_shown) is not { } request) return;
        // The picture it was about isn't kept, so it needs that first.
        if (request.Picture is not null) WriteClicked?.Invoke(request.Text);
        else AskClicked?.Invoke(request.Text);
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (_shown is { } chat) MakeSure("Delete this from your history?", "Delete", () => _history.Delete(chat));
    }

    private void OnClear(object sender, RoutedEventArgs e) =>
        MakeSure($"Delete everything you asked before? That's {(_chats.Count == 1 ? "1 entry" : $"{_chats.Count} entries")}. Saved tasks stay.", "Delete all", _history.Clear);

    // ----- saved tasks

    private void OnSaveTask(object sender, RoutedEventArgs e)
    {
        if (_shown is null || Request(_shown) is not { } request) return;
        // It may have been saved before.
        AddTask(_settings.SavedTasks.Find(task => task.Text == request.Text) ?? new SavedTask { Name = SavedTask.Shorten(request.Text), Text = request.Text });
        TaskName.Focus();
        TaskName.SelectAll();
    }

    private void OnNew(object sender, RoutedEventArgs e)
    {
        AddTask(_settings.SavedTasks.Find(task => task.Text.Trim().Length == 0) ?? new SavedTask());
        TaskText.Focus();
    }

    private void AddTask(SavedTask task)
    {
        if (!_settings.SavedTasks.Contains(task)) _settings.SavedTasks.Add(task);
        SavedTab.IsChecked = true;
        ListTasks(task);
        ShowPanels();
        SaveSoon();
    }

    private void ListTasks(SavedTask? chosen = null)
    {
        var rows = _settings.SavedTasks.Select(task => new Row(task.Title, SavedTask.Shorten(task.Text, 80), "", task)).ToList();
        _filling = true;
        Saved.ItemsSource = rows;
        Saved.SelectedItem = rows.Find(row => row.Item == (chosen ?? _task)) ?? rows.FirstOrDefault();
        _filling = false;
        Edit((SavedTask?)(Saved.SelectedItem as Row)?.Item);
    }

    private void OnSaved(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || Saved.SelectedItem is not Row row) return;
        CloseSure();
        Edit((SavedTask)row.Item);
        ShowPanels();
    }

    private void Edit(SavedTask? task)
    {
        if (_task == task) return;
        _filling = true;
        _task = task;
        (TaskName.Text, TaskText.Text) = (task?.Name ?? "", task?.Text ?? "");
        RunButton.IsEnabled = TaskText.Text.Trim().Length > 0;
        _filling = false;
    }

    private void OnTaskChanged(object sender, TextChangedEventArgs e)
    {
        if (_filling || _task is null) return;
        (_task.Name, _task.Text) = (TaskName.Text, TaskText.Text);
        RunButton.IsEnabled = TaskText.Text.Trim().Length > 0;
        ListTasks();
        SaveSoon();
    }

    private void SaveSoon()
    {
        _save.Stop();
        _save.Start();
    }

    /// <param name="tidy">Whether to drop the ones nothing was put in.</param>
    private void SaveTasks(bool tidy = false)
    {
        var due = _save.IsEnabled;
        _save.Stop();
        if (tidy && _settings.SavedTasks.RemoveAll(task => task.Text.Trim().Length == 0) > 0)
        {
            due = true;
            ListTasks();
        }
        if (due) _settings.Save();
    }

    private void OnRun(object sender, RoutedEventArgs e)
    {
        if (_task is null) return;
        SaveTasks();
        RunClicked?.Invoke(_task.Text.Trim());
    }

    private void OnDeleteTask(object sender, RoutedEventArgs e)
    {
        if (_task is not { } task) return;
        MakeSure($"Delete “{task.Title}”?", "Delete", () =>
        {
            _settings.SavedTasks.Remove(task);
            ListTasks();
            ShowPanels();
            _settings.Save();
        });
    }

    // ----- making sure

    internal void MakeSure(string question, string yes, Action then)
    {
        (_sure, SureText.Text, SureButton.Content) = (then, question, yes);
        Sure.Visibility = Visibility.Visible;
        // Pressing Enter straight away shouldn't delete anything.
        KeepButton.Focus();
        SureText.Announce(SureText.Text);
    }

    private void CloseSure()
    {
        _sure = null;
        Sure.Visibility = Visibility.Collapsed;
    }

    private void OnSure(object sender, RoutedEventArgs e)
    {
        var then = _sure;
        CloseSure();
        then?.Invoke();
        ReturnToList();
    }

    private void OnKeep(object sender, RoutedEventArgs e)
    {
        CloseSure();
        ReturnToList();
    }

    // The button that had the keyboard is gone.
    private void ReturnToList()
    {
        var list = SavedTab.IsChecked == true ? Saved : Asked;
        list.Focus();
        FocusChosen(list);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        var asked = SavedTab.IsChecked != true;
        switch (e.Key)
        {
            case Key.Escape when _sure is not null: OnKeep(sender, e); break;
            case Key.Escape when asked && Search.IsKeyboardFocused && Search.Text.Length > 0: Search.Clear(); break;
            case Key.Escape: Close(); break;
            case Key.F when asked && Keyboard.Modifiers == ModifierKeys.Control: Search.Focus(); break;
            case Key.Delete when Asked.IsKeyboardFocusWithin: OnDelete(sender, e); break;
            case Key.Delete when Saved.IsKeyboardFocusWithin: OnDeleteTask(sender, e); break;
            default: return;
        }
        e.Handled = true;
    }
}
