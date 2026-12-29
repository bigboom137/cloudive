using System.Globalization;
using Cloudive.Agent;

namespace Cloudive.UI;

/// <summary>What was asked before and what came of it, and the tasks the person saved to use again.</summary>
public partial class HistoryWindow
{
    private const double TextSize = 15;

    private readonly AppSettings _settings;
    private readonly History _history;
    private readonly Timer _save;
    private readonly Gtk.Button _askedTab, _savedTab, _clear, _new, _goOn, _again, _saveTask, _run, _emptyButton, _sureButton, _keep;
    private readonly Gtk.SearchEntry _search = Gtk.SearchEntry.New();
    private readonly Gtk.ListBox _asked = Gtk.ListBox.New(), _saved = Gtk.ListBox.New();
    private readonly Gtk.ScrolledWindow _askedScroll, _savedScroll, _entryScroll;
    private readonly Gtk.Label _noMatch = Ui.Words("", "quiet"), _copied = Gtk.Label.New(""), _emptyTitle = Ui.Words("", "big"), _emptyText = Ui.Words("", "quiet"), _sureText = Ui.Words("");
    private readonly Gtk.Box _entry = Ui.Column(0).Class("answer"), _read, _edit, _empty, _sure, _foot;
    private readonly Gtk.Entry _taskName = Gtk.Entry.New();
    private readonly Gtk.TextView _taskText;
    private List<Chat> _chats = [], _listed = [];
    private Chat? _shown;
    private int _shownTurns;
    private SavedTask? _task;
    private bool _loaded, _filling, _onSaved;
    private Action? _then;

    internal Gtk.Window Window { get; }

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
        _save = new Timer(() => _settings.Save());

        _askedTab = Ui.Button("What you asked", () => ShowTab(saved: false), "tab").Place(wide: true);
        _savedTab = Ui.Button("Saved tasks", () => ShowTab(saved: true), "tab").Place(wide: true);
        _search.SetPlaceholderText("Search");
        _search.Named("Search your history").Place(start: 14, end: 14, bottom: 8);
        _search.OnSearchChanged += (_, _) => { CloseSure(); Filter(); };
        _search.OnStopSearch += (_, _) => { if (_search.GetText().Length > 0) _search.SetText(""); else Window!.Close(); };
        _asked.OnRowSelected += (_, about) => { if (!_filling && about.Row is { } row) { CloseSure(); Show(_listed[row.GetIndex()]); ShowPanels(); } };
        _saved.OnRowSelected += (_, about) => { if (!_filling && about.Row is { } row) { CloseSure(); Edit(_settings.SavedTasks[row.GetIndex()]); ShowPanels(); } };
        _asked.SetHeaderFunc((row, before) =>
        {
            var now = DateTimeOffset.Now;
            var group = ChatLog.Group(_listed[row.GetIndex()].Last, now);
            if (before is not null && ChatLog.Group(_listed[before.GetIndex()].Last, now) == group) { row.SetHeader(null); return; }
            var label = Gtk.Label.New(group);
            label.SetXalign(0);
            row.SetHeader(label.Class("quiet", "group"));
        });
        (_askedScroll, _savedScroll) = (OwnWindow.Scroll(_asked), OwnWindow.Scroll(_saved));
        _noMatch.SetXalign(0.5f);
        _clear = Ui.Button("Clear all", OnClear).Place(Gtk.Align.Start);
        _new = Ui.Button("New saved task", OnNew).Place(Gtk.Align.Start);
        _foot = Ui.Row(0, _clear, _new).Class("foot");
        var side = Ui.Column(0, Ui.Row(4, _askedTab, _savedTab).Place(start: 14, end: 14, top: 14, bottom: 10), _search, _noMatch.Place(start: 24, end: 24, top: 20), _askedScroll, _savedScroll, _foot).Class("side");
        side.SetSizeRequest(300, -1);

        // One thing that was asked, and what came of it.
        _goOn = Ui.Button("Go on with it", () => { if (_shown is not null) GoOnClicked?.Invoke(_shown); }, "primary");
        _again = Ui.Button("Ask again", OnAgain);
        _saveTask = Ui.Button("Save as a task", OnSaveTask);
        _entryScroll = OwnWindow.Scroll(_entry.Place(start: 24, end: 24, top: 16, bottom: 18));
        _read = Ui.Column(0, _entryScroll, Ui.Row(8,
            Ui.Button(Icon.Copy, 16, "Copy all of this", OnCopy), Ui.Button(Icon.Delete, 16, "Delete this", OnDelete), _copied.Class("quiet"), Gtk.Label.New("").Place(wide: true), _saveTask, _again, _goOn).Class("foot"));

        // One saved task. What's changed here is kept as it's typed.
        (var frame, _taskText) = OwnWindow.Field("What Cloudive should do", 120, 0);
        _taskName.SetMaxLength(80);
        _taskName.Named("Name").OnNotify += (_, about) => { if (about.Pspec.GetName() == "text") OnTaskChanged(); };
        _taskText.GetBuffer().OnChanged += (_, _) => OnTaskChanged();
        _run = Ui.Button("Do it now", OnRun, "primary");
        _edit = Ui.Column(0, Ui.Column(0, Ui.Words("Name", "label"), _taskName, Ui.Words("What Cloudive should do", "label"), frame.Place(tall: true),
                Ui.Words("Run it from here, or from Saved tasks in the bar's … menu. Changes are saved as you type.", "quiet").Place(top: 8)).Place(start: 26, end: 26, bottom: 20, tall: true),
            Ui.Row(8, Ui.Button(Icon.Delete, 16, "Delete this saved task", OnDeleteTask), Gtk.Label.New("").Place(wide: true), _run).Class("foot"));

        _emptyButton = Ui.Button("", OnEmpty, "primary").Place(Gtk.Align.Center, top: 18);
        foreach (var label in new[] { _emptyTitle, _emptyText })
        {
            label.SetXalign(0.5f);
            label.SetJustify(Gtk.Justification.Center);
            label.SetMaxWidthChars(46);
        }
        _empty = Ui.Column(8, Sky.Clouds().Place(Gtk.Align.Center), _emptyTitle, _emptyText, _emptyButton).Place(Gtk.Align.Center, Gtk.Align.Center, bottom: 30, wide: true, tall: true);

        // Only there while there's something to make sure of.
        _sureButton = Ui.Button("Delete", OnSure, "danger");
        _keep = Ui.Button("Keep it", () => { CloseSure(); ReturnToList(); });
        _sure = Ui.Row(8, _sureText.Place(wide: true), _sureButton, _keep).Class("sure");

        var right = Ui.Column(0, _read.Place(tall: true), _edit.Place(tall: true), _empty).Place(wide: true);
        Window = OwnWindow.New("Cloudive history", "History", 920, 640, 64, Ui.Column(0, Ui.Row(0, side, right).Place(tall: true), _sure));
        var keys = Gtk.EventControllerKey.New();
        keys.SetPropagationPhase(Gtk.PropagationPhase.Capture);
        keys.OnKeyPressed += (_, about) => OnKey(about.Keyval, about.State);
        Window.AddController(keys);
        _history.Changed += Refresh;
        Skin.Changed += Rewrite;
        Window.OnCloseRequest += (_, _) =>
        {
            _history.Changed -= Refresh;
            Skin.Changed -= Rewrite;
            // GTK holds on to this, and this to the window, so none of it would ever go.
            _asked.SetHeaderFunc(null);
            SaveTasks(tidy: true);
            return false;
        };
        _sure.SetVisible(false);
        ListTasks();
        ShowTab(saved: false);
        Refresh();
    }

    /// <summary>Opens the part with the saved tasks, or the one with what was asked.</summary>
    public void ShowTab(bool saved)
    {
        _onSaved = saved;
        _askedTab.SetCssClasses(saved ? ["tab"] : ["tab", "chosen"]);
        _savedTab.SetCssClasses(saved ? ["tab", "chosen"] : ["tab"]);
        CloseSure();
        if (!saved) SaveTasks(tidy: true);
        ShowPanels();
    }

    /// <summary>Shows what there is to show on the right, or an invitation if there's nothing.</summary>
    private void ShowPanels()
    {
        _savedScroll.SetVisible(_onSaved);
        _new.SetVisible(_onSaved);
        _askedScroll.SetVisible(!_onSaved && (_listed.Count > 0 || _chats.Count == 0));
        _read.SetVisible(!_onSaved && _shown is not null);
        _edit.SetVisible(_onSaved && _task is not null);
        _clear.SetVisible(!_onSaved && _chats.Count > 0);
        _search.SetVisible(!_onSaved && _chats.Count > 0);
        _foot.SetVisible(_onSaved || _chats.Count > 0);
        _noMatch.SetVisible(!_onSaved && _chats.Count > 0 && _listed.Count == 0);
        // Until it has looked, it doesn't know.
        _empty.SetVisible(_onSaved ? _settings.SavedTasks.Count == 0 : _loaded && _chats.Count == 0);
        var (title, text, button) = _onSaved
            ? ("Save what you ask for often", "Things like “Tidy up my Downloads folder” or “Read me today's calendar”. Then they're one click away in the bar's … menu.", "New saved task")
            : _history.Keeps
                ? ("Clear skies so far", $"What you ask Cloudive to do shows up here for {(_settings.KeepHistoryDays == 1 ? "a day" : $"{_settings.KeepHistoryDays} days")}, so you can read it again or pick up where you left off. It stays on this PC.", "Ask for something")
                : ("History is turned off", "Turn it on in Settings to find what you asked for here. It would stay on this PC.", "Open settings");
        _emptyTitle.SetText(title);
        _emptyText.SetText(text);
        _emptyButton.SetLabel(button);
    }

    private void OnEmpty()
    {
        if (_onSaved) OnNew();
        else if (_history.Keeps) WriteClicked?.Invoke("");
        else SettingsClicked?.Invoke();
    }

    private static Gtk.Widget Line(string title, string under)
    {
        var (first, second) = (Gtk.Label.New(title), Gtk.Label.New(under));
        foreach (var label in new[] { first, second })
        {
            label.SetXalign(0);
            label.SetEllipsize(Pango.EllipsizeMode.End);
        }
        return Ui.Column(1, first, second.Class("quiet"));
    }

    // ----- what was asked

    private async void Refresh()
    {
        _chats = await _history.AllAsync();
        _loaded = true;
        Filter();
    }

    /// <summary>Lists what fits the search, and stays on the one that was being read if that's still there.</summary>
    private void Filter()
    {
        var search = _search.GetText();
        var now = DateTimeOffset.Now;
        _filling = true;
        _asked.RemoveAll();
        _listed = _chats.Where(chat => History.Matches(chat, search)).ToList();
        foreach (var chat in _listed) _asked.Append(Line(chat.Title, When(chat.Last, now)));
        var chosen = Math.Max(0, _listed.FindIndex(chat => chat.Id == _shown?.Id));
        if (_listed.Count > 0) _asked.SelectRow(_asked.GetRowAtIndex(chosen));
        _filling = false;
        Show(_listed.Count > 0 ? _listed[chosen] : null);
        _noMatch.SetText($"Nothing here has “{search.Trim()}” in it.");
        ShowPanels();
        if (_noMatch.GetMapped()) _noMatch.Tell(_noMatch.GetText());
    }

    private void Show(Chat? chat)
    {
        var (same, turns) = (chat is not null && chat.Id == _shown?.Id, _shownTurns);
        (_shown, _shownTurns) = (chat, chat?.Turns.Count ?? 0);
        // Written again only when something was added, so that it doesn't jump while somebody's reading.
        if (chat is null || same && turns == _shownTurns) return;
        _copied.SetText("");
        Write(chat, TextSize * _settings.BarSize / 100.0);
        // It's only that tall once it's laid out.
        new Timer(() => _entryScroll.GetVadjustment().SetValue(same ? double.MaxValue : 0)).Start(30);
        _saveTask.SetVisible(Request(chat) is not null);
        _again.SetVisible(Request(chat) is not null);
    }

    private void Write(Chat chat, double size)
    {
        _entry.Clear();
        foreach (var turn in chat.Turns)
        {
            var section = Ui.Column((int)(size * 0.3)).Place(top: _entry.GetFirstChild() is null ? 0 : (int)(size * 1.3));
            var who = turn.From switch { From.Person => "You", From.Cloudive => "Cloudive", _ => "It didn't work" };
            var when = $"{turn.At.LocalDateTime.ToString("t", CultureInfo.CurrentCulture)}{(turn.Picture is null ? "" : ", with a picture")}";
            section.Append(WrittenAnswer.Label($"<b>{who}</b>  {WrittenAnswer.Escape(when)}", size * 0.85, Browser.Open).Class(turn.From == From.Trouble ? "bad" : "quiet"));
            if (turn.From == From.Cloudive) WrittenAnswer.Add(section, turn.Text, size, Browser.Open);
            else section.Append(WrittenAnswer.Label(WrittenAnswer.Escape(turn.Text), size, Browser.Open));
            if (turn.From == From.Person) section.Class("asked");
            _entry.Append(section);
        }
    }

    /// <summary>The background of code in it is part of the words, so it doesn't change along with the rest.</summary>
    private void Rewrite()
    {
        if (_shown is not null) Write(_shown, TextSize * _settings.BarSize / 100.0);
    }

    private void OnCopy()
    {
        if (_shown is null) return;
        Ui.Copy(_entry, Plain(_shown));
        _copied.SetText("Copied");
        _copied.Tell("Copied");
    }

    private void OnAgain()
    {
        if (_shown is null || Request(_shown) is not { } request) return;
        // The picture it was about isn't kept, so it needs that first.
        if (request.Picture is not null) WriteClicked?.Invoke(request.Text);
        else AskClicked?.Invoke(request.Text);
    }

    private void OnDelete()
    {
        if (_shown is { } chat) MakeSure("Delete this from your history?", "Delete", () => _history.Delete(chat));
    }

    private void OnClear() =>
        MakeSure($"Delete everything you asked before? That's {(_chats.Count == 1 ? "1 entry" : $"{_chats.Count} entries")}. Saved tasks stay.", "Delete all", _history.Clear);

    // ----- saved tasks

    private void OnSaveTask()
    {
        if (_shown is null || Request(_shown) is not { } request) return;
        // It may have been saved before.
        AddTask(_settings.SavedTasks.Find(task => task.Text == request.Text) ?? new SavedTask { Name = SavedTask.Shorten(request.Text), Text = request.Text });
        _taskName.GrabFocus();
    }

    private void OnNew()
    {
        AddTask(_settings.SavedTasks.Find(task => task.Text.Trim().Length == 0) ?? new SavedTask());
        _taskText.GrabFocus();
    }

    private void AddTask(SavedTask task)
    {
        if (!_settings.SavedTasks.Contains(task)) _settings.SavedTasks.Add(task);
        ShowTab(saved: true);
        ListTasks(task);
        ShowPanels();
        _save.Start(700);
    }

    private void ListTasks(SavedTask? chosen = null)
    {
        chosen ??= _task;
        if (chosen is null || !_settings.SavedTasks.Contains(chosen)) chosen = _settings.SavedTasks.FirstOrDefault();
        _filling = true;
        _saved.RemoveAll();
        foreach (var task in _settings.SavedTasks) _saved.Append(Line(task.Title, SavedTask.Shorten(task.Text, 80)));
        if (chosen is not null) _saved.SelectRow(_saved.GetRowAtIndex(_settings.SavedTasks.IndexOf(chosen)));
        _filling = false;
        Edit(chosen);
    }

    private void Edit(SavedTask? task)
    {
        if (_task == task) return;
        _filling = true;
        _task = task;
        _taskName.SetText(task?.Name ?? "");
        _taskText.Write(task?.Text ?? "");
        _run.SetSensitive(_taskText.Text().Trim().Length > 0);
        _filling = false;
    }

    private void OnTaskChanged()
    {
        if (_filling || _task is null) return;
        (_task.Name, _task.Text) = (_taskName.GetText(), _taskText.Text());
        _run.SetSensitive(_task.Text.Trim().Length > 0);
        ListTasks();
        _save.Start(700);
    }

    /// <param name="tidy">Whether to drop the ones nothing was put in.</param>
    private void SaveTasks(bool tidy = false)
    {
        var due = _save.Running;
        _save.Stop();
        if (tidy && _settings.SavedTasks.RemoveAll(task => task.Text.Trim().Length == 0) > 0)
        {
            due = true;
            ListTasks();
        }
        if (due) _settings.Save();
    }

    private void OnRun()
    {
        if (_task is null) return;
        SaveTasks();
        RunClicked?.Invoke(_task.Text.Trim());
    }

    private void OnDeleteTask()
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

    private void MakeSure(string question, string yes, Action then)
    {
        _then = then;
        _sureText.SetText(question);
        _sureButton.SetLabel(yes);
        _sure.SetVisible(true);
        // Pressing Enter straight away shouldn't delete anything.
        _keep.GrabFocus();
        _sureText.Tell(question);
    }

    private void CloseSure()
    {
        _then = null;
        _sure.SetVisible(false);
    }

    private void OnSure()
    {
        var then = _then;
        CloseSure();
        then?.Invoke();
        ReturnToList();
    }

    // The button that had the keyboard is gone.
    private void ReturnToList()
    {
        var list = _onSaved ? _saved : _asked;
        (list.GetSelectedRow() as Gtk.Widget ?? list).GrabFocus();
    }

    private bool OnKey(uint key, Gdk.ModifierType with)
    {
        const uint Escape = 0xFF1B, Delete = 0xFFFF;
        switch (key)
        {
            case Escape when _then is not null: CloseSure(); ReturnToList(); break;
            case 'f' when !_onSaved && with.HasFlag(Gdk.ModifierType.ControlMask): _search.GrabFocus(); break;
            case Delete when !_onSaved && _asked.GetFocusChild() is not null: OnDelete(); break;
            case Delete when _onSaved && _saved.GetFocusChild() is not null: OnDeleteTask(); break;
            default: return false;
        }
        return true;
    }
}
