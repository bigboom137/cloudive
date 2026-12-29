using System.Drawing;
using Cloudive.Agent;
using Cloudive.Native;
using Monitor = Cloudive.Native.Monitor;

namespace Cloudive.UI;

public enum BarPlace { TopMiddle, TopLeft, TopRight, BottomMiddle, BottomLeft, BottomRight }

/// <summary>
/// What there is to see of Cloudive while it waits or works. Listening, it's a circle that widens when it has something
/// to show. For typing, it's a short bar. What the AI says goes in <see cref="CaptionWindow"/> and <see cref="AnswerWindow"/> instead.
/// </summary>
internal sealed class BarWindow
{
    private enum CardShows { Nothing, Question, Setup }

    // All of these are at the usual size.
    private const int FullWidth = 436, FullHeight = 420, Edge = 24, TypingWidth = 380, Circle = 46;
    // Between the bar and the edge of the screen.
    private const int Gap = 10;
    /// <summary>How far the mouse has to go before the keyboard goes along with it.</summary>
    private const double Leaves = 60;
    private const int Return = 0xFF0D, Enter = 0xFF8D, Up = 0xFF52, Down = 0xFF54, Escape = 0xFF1B, Tab = 0xFF09;

    private readonly AppSettings _settings;
    private readonly Hyprland _hyprland;
    private readonly Gtk.Window _window;
    private readonly SkyIcon _sky = new();
    private readonly Gtk.Overlay _shell = Gtk.Overlay.New();
    private readonly Gtk.DrawingArea _ring = Gtk.DrawingArea.New();
    private readonly Gtk.Box _bar, _row, _field;
    private readonly Gtk.Revealer _statusPart, _hoverPart, _typePart, _card;
    private readonly Gtk.Label _status = Gtk.Label.New(""), _hint = Gtk.Label.New(""), _cardText = Ui.Words("");
    private readonly Gtk.TextView _input = Gtk.TextView.New();
    private readonly Gtk.ScrolledWindow _cardScroll = Gtk.ScrolledWindow.New(), _inputScroll = Gtk.ScrolledWindow.New();
    private readonly Gtk.Overlay _chip = Gtk.Overlay.New();
    private readonly Gtk.Picture _thumbnail = Gtk.Picture.New();
    private readonly Gtk.Button _send, _stop, _hoverStop, _resume, _hoverResume, _more, _hoverMore, _type, _voice, _approve, _decline, _setup;
    private readonly Gtk.Popover _menu = Gtk.Popover.New();
    private readonly List<Action<double>> _sized = [];
    // How high the bar is inside while there's one line in it. Everything in that line has its middle halfway down.
    private int _tall = Circle - 2;
    private readonly Glide _rise, _loud;
    private readonly Timer _hoverTimer, _labelTimer, _keysTimer;
    private readonly Recall _recall = new();

    private TaskCompletionSource<bool>? _answer;
    private AgentPhase _phase = AgentPhase.Idle;
    private CardShows _cardShows;
    private string _statusText = "", _label = "", _lastAnswer = "", _about = "", _recalled = "";
    private bool _shown, _speaking, _gettingReady, _talking, _listening, _hovered, _over, _showMe, _aside, _opening, _sendOnceOpen, _spelling;
    private Layer.Keys _keys;
    private (double X, double Y)? _from;
    private Shot? _picture;
    /// <summary>Counts the pictures, so that one that took long to open doesn't replace a newer one.</summary>
    private int _pictures;
    /// <summary>Where the window's corner is on the desktop.</summary>
    private Point _corner;

    /// <summary>What the person wants done, and the picture that goes with it.</summary>
    public event Action<string, Shot?>? Submitted;
    /// <summary>One of their saved tasks, to run now.</summary>
    public event Action<string>? SavedTaskChosen;
    /// <summary>Something they tried didn't work.</summary>
    public event Action<string>? Troubled;
    /// <summary>The person wants to read the last answer again.</summary>
    public event Action<string>? AnswerWanted;
    public event Action? StopClicked, ResumeClicked, SettingsClicked, NewTaskClicked, HistoryClicked, SavedTasksClicked, HideClicked, QuitClicked, Reshaped;
    /// <summary>The mouse or the keyboard came into it, or left it.</summary>
    public event Action? InsideChanged;
    public event Action<bool>? ShowMeChanged, VoiceChanged, ComposingChanged;

    public BarWindow(AppSettings settings, Hyprland hyprland)
    {
        (_settings, _hyprland) = (settings, hyprland);
        // Passing over it on the way to something else shouldn't make it open, and slipping off it shouldn't shut it.
        _hoverTimer = new Timer(() => SetHovered(_over || _menu.GetVisible()));
        _labelTimer = new Timer(() => ShowLabel(""));
        _keysTimer = new Timer(() => { if (_shown && !_aside && _keys == Layer.Keys.Never) SetKeys(Layer.Keys.WhenClicked); });

        // While it's listening: a word or two about what's going on, and buttons for when the mouse is over it.
        _status.SetEllipsize(Pango.EllipsizeMode.End);
        _status.Class("status").Place(down: Gtk.Align.Start).SetMaxWidthChars(24);
        _statusPart = Slider(_status, Gtk.RevealerTransitionType.SlideRight);
        _hoverResume = Ui.Button("Hand back", () => ResumeClicked?.Invoke(), "words", "primary", "small");
        _type = Small(Icon.Keyboard, 16, "Type instead", Write);
        _hoverMore = Small(Icon.More, 16, "More", () => OpenMenu(_hoverMore!));
        _hoverStop = Small(Icon.Stop, 12, "Stop (press Esc twice)", () => StopClicked?.Invoke(), "round", "stop");
        _hoverPart = Slider(Ui.Row(0, _hoverResume, _type, _hoverMore, _hoverStop).Place(down: Gtk.Align.Center, end: 7), Gtk.RevealerTransitionType.SlideRight);

        // While it's for typing.
        _input.SetWrapMode(Gtk.WrapMode.WordChar);
        _input.SetAcceptsTab(false);
        _input.Named("Message to Cloudive");
        _input.OnPreeditChanged += (_, about) => _spelling = about.Preedit.Length > 0;
        _input.GetBuffer().OnChanged += (_, _) => OnInputChanged();
        _inputScroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        _inputScroll.SetPropagateNaturalHeight(true);
        _inputScroll.SetChild(_input.Place(down: Gtk.Align.Center));
        // It gets there gradually, which may go on after there's room for all of it.
        _inputScroll.GetVadjustment().OnValueChanged += (_, _) => Ui.Post(ScrollBack);
        _hint.SetEllipsize(Pango.EllipsizeMode.End);
        _hint.SetXalign(0);
        _hint.SetCanTarget(false);
        var written = Gtk.Overlay.New();
        written.SetChild(_inputScroll);
        written.AddOverlay(_hint.Class("hint").Place(Gtk.Align.Start, Gtk.Align.Start));
        // A picture that goes with the message.
        // Anything else makes it as wide as the field.
        _thumbnail.SetContentFit(Gtk.ContentFit.ScaleDown);
        _thumbnail.SetOverflow(Gtk.Overflow.Hidden);
        _chip.SetChild(_thumbnail.Class("thumbnail").Place(end: 9, top: 6));
        _chip.AddOverlay(Small(Icon.Close, 10, "Take the picture away", () => { SetPicture(null); _input.GrabFocus(); }, "drop").Place(Gtk.Align.End, Gtk.Align.Start));
        _chip.Place(Gtk.Align.Start, start: 2, top: 6);
        _resume = Ui.Button("Hand back", () => ResumeClicked?.Invoke(), "words", "primary", "small");
        _voice = Small(Icon.Microphone, 16, "Talk instead", OnVoice);
        _more = Small(Icon.More, 16, "More", () => OpenMenu(_more!));
        _stop = Small(Icon.Stop, 12, "Stop (press Esc twice)", () => StopClicked?.Invoke(), "round", "stop");
        _send = Small(Icon.Send, 16, "Send (Enter)", Submit, "round");
        _field = Ui.Column(0, _chip, written).Place(down: Gtk.Align.Center, end: 4, wide: true);
        written.SetHexpand(true);
        // Next to the last line, when there are several.
        var buttons = Ui.Row(0, _resume, _voice, _more, _stop, _send).Place(down: Gtk.Align.End, end: 7);
        foreach (var button in new[] { _hoverResume, _hoverStop, _resume, _stop, _send }) button.SetValign(Gtk.Align.Center);
        var typing = Ui.Row(0, _field, buttons);
        _typePart = Slider(typing, Gtk.RevealerTransitionType.SlideRight);
        _sized.Add(scale => typing.SetSizeRequest((int)((TypingWidth - Circle) * scale), _tall));
        _sized.Add(scale => buttons.SetMarginBottom((_tall - Even(32 * scale)) / 2));
        _sized.Add(_ => FitWords());

        _sized.Add(scale => _sky.Widget.SetSizeRequest(Even(34 * scale), Even(34 * scale)));
        var icon = Ui.Row(0, _sky.Widget.Place(Gtk.Align.Center, Gtk.Align.Center, wide: true));
        icon.SetValign(Gtk.Align.Start);
        // Otherwise it would take whatever room there is to spare.
        icon.SetHexpand(false);
        _sized.Add(_ => icon.SetSizeRequest(_tall, _tall));
        _row = Ui.Row(0, icon, _statusPart, _hoverPart, _typePart);

        // Only opens for something that has to be answered.
        _cardScroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        _cardScroll.SetPropagateNaturalHeight(true);
        _cardScroll.SetChild(_cardText);
        _sized.Add(scale => _cardScroll.SetMaxContentHeight((int)(180 * scale)));
        _approve = Ui.Button("Yes, go ahead", () => _answer?.TrySetResult(true), "words", "primary");
        _decline = Ui.Button("No, don't", () => _answer?.TrySetResult(false), "words");
        _setup = Ui.Button("Open settings", () => SettingsClicked?.Invoke(), "words", "primary");
        var cardBody = Ui.Column(12, _cardScroll, Ui.Row(8, _approve, _decline, _setup)).Place(start: 20, end: 20, top: 4, bottom: 16);
        _sized.Add(scale => cardBody.SetSizeRequest((int)((TypingWidth - 43) * scale), -1));
        _card = Slider(cardBody, Gtk.RevealerTransitionType.SlideDown);
        // Shut, it would still be as wide as when it's open.
        _card.OnNotify += (_, about) => { if (about.Pspec.GetName() == "child-revealed" && _cardShows == CardShows.Nothing) _card.SetVisible(false); };
        _card.SetVisible(false);

        _bar = Ui.Column(0, _row, _card).Class("bar");
        _bar.SetOverflow(Gtk.Overflow.Hidden);
        // Around it is where the ring goes that moves with the voice, and the shadow.
        _shell.SetChild(_bar.Place(start: Edge, end: Edge, top: Edge, bottom: Edge));
        _ring.SetCanTarget(false);
        _ring.SetDrawFunc((_, on, wide, tall) => DrawRing(on, wide, tall));
        _shell.AddOverlay(_ring);
        _ring.OnResize += (_, _) => OnResized();
        _window = Layer.NewWindow("bar", over: false, _shell);
        _loud = new Glide(_ring, 0, _ => _ring.QueueDraw());
        _rise = new Glide(_shell, 0, value => _shell.SetOpacity(value));

        var hover = Gtk.EventControllerMotion.New();
        hover.OnEnter += (_, _) => OnHover(true);
        hover.OnLeave += (_, _) => OnHover(false);
        _bar.AddController(hover);
        // While it holds on to the keyboard, it hears about the mouse wherever that is.
        var wander = Gtk.EventControllerMotion.New();
        wander.OnMotion += (_, about) => OnWander(about.X, about.Y);
        _window.AddController(wander);
        var press = Gtk.GestureClick.New();
        press.SetPropagationPhase(Gtk.PropagationPhase.Capture);
        press.OnPressed += (_, about) => { if (!IsOver(about.X, about.Y)) SetKeys(Layer.Keys.WhenClicked); };
        _window.AddController(press);

        var keys = Gtk.EventControllerKey.New();
        keys.SetPropagationPhase(Gtk.PropagationPhase.Capture);
        keys.OnKeyPressed += (_, about) => OnKey((int)about.Keyval, about.State);
        _window.AddController(keys);
        _window.OnNotify += (_, about) => { if (about.Pspec.GetName() == "is-active") OnFocusChanged(); };

        var drag = Gtk.GestureDrag.New();
        drag.OnDragBegin += (_, _) => _ = DragAsync();
        drag.OnDragEnd += (_, _) => _dragging = false;
        icon.AddController(drag);
        icon.SetCursorFromName("grab");

        var drop = Gtk.DropTarget.New(Gdk.FileList.GetGType(), Gdk.DragAction.Copy);
        // Before the field, which would write down where the file is.
        drop.SetPropagationPhase(Gtk.PropagationPhase.Capture);
        drop.OnDrop += (_, about) => OnDropped(about.Value);
        _bar.AddController(drop);

        _menu.Class("sky").SetHasArrow(false);
        _menu.SetParent(_bar);
        _menu.OnClosed += (_, _) => _hoverTimer.Start(450);
        _window.OnMap += (_, _) => FitWords();
        // It takes a moment to get to everything on the screen.
        var fontTimer = new Timer(FitWords);
        if (Gtk.Settings.GetDefault() is { } desktop) desktop.OnNotify += (_, about) => { if (about.Pspec.GetName() == "gtk-font-name") fontTimer.Start(150); };
        Reshape();
    }

    /// <summary>A button with an icon that grows with the bar.</summary>
    private Gtk.Button Small(Icon icon, double size, string name, Action click, params string[] classes)
    {
        var button = Ui.Button(icon, size, name, click, classes);
        var picture = (Gtk.DrawingArea)button.GetChild()!;
        _sized.Add(scale =>
        {
            picture.SetContentWidth(Even(size * scale));
            picture.SetContentHeight(Even(size * scale));
        });
        return button;
    }

    /// <summary>Two things that are both an even number of pixels high can have their middles at exactly the same height.</summary>
    private static int Even(double size) => 2 * (int)Math.Round(size / 2, MidpointRounding.AwayFromZero);

    /// <summary>Puts the words level with the icons. How far the letters are from the middle of their line depends on the font.</summary>
    private void FitWords()
    {
        // The same as in bar.css.
        var size = 14 * _settings.BarSize / 100.0;
        var (line, middle) = Ui.Letters(_input, size);
        var top = Math.Max(2, (int)Math.Round(_tall / 2.0 - middle));
        _input.SetMarginTop(top);
        _input.SetMarginBottom(Math.Max(2, _tall - top - line));
        _hint.SetMarginTop(top);
        // Up to four lines, and then it scrolls. Until it has looked at what's written, it would be lower than one line, which has the hint drop.
        _inputScroll.SetMinContentHeight(-1);
        _inputScroll.SetMaxContentHeight(Math.Max(_tall, top + line) + 3 * line);
        _inputScroll.SetMinContentHeight(_tall);
        _status.SetMarginTop(Math.Max(0, (int)Math.Round(_tall / 2.0 - Ui.Letters(_status, size).Middle)));
    }

    private static Gtk.Revealer Slider(Gtk.Widget child, Gtk.RevealerTransitionType how)
    {
        var part = Gtk.Revealer.New();
        part.SetTransitionType(how);
        part.SetTransitionDuration(240);
        part.SetChild(child);
        return part;
    }

    public Gtk.Window Window => _window;
    public Gtk.Widget Menu => _menu;
    /// <summary>Something to have at the top of the menu, if there is anything, and what it does.</summary>
    public Func<(string Words, Action Do)?> News { get; set; } = () => null;
    public bool Shown => _shown;
    public bool Active => _window.IsActive;
    /// <summary>Whether the mouse is on it.</summary>
    public bool Hovered => _over || _menu.GetVisible();
    private bool Busy => _phase != AgentPhase.Idle;
    private bool Hangs => _settings.BarPlace is BarPlace.TopMiddle or BarPlace.TopLeft or BarPlace.TopRight;
    private Gtk.Align Side => _settings.BarPlace switch
    {
        BarPlace.TopLeft or BarPlace.BottomLeft => Gtk.Align.Start,
        BarPlace.TopRight or BarPlace.BottomRight => Gtk.Align.End,
        _ => Gtk.Align.Center,
    };
    private T BySide<T>(T left, T middle, T right) => Side switch { Gtk.Align.Start => left, Gtk.Align.End => right, _ => middle };

    // ----- where it is

    /// <summary>Puts the bar where the settings say, at the size they say.</summary>
    public void Place()
    {
        IReadOnlyList<Monitor> monitors;
        try { monitors = _hyprland.Monitors(); }
        catch (InvalidOperationException) { return; }
        if (monitors.Count == 0) return;
        var dragged = _settings is { BarX: { } x, BarY: { } y } ? new Point((int)x, (int)y) : (Point?)null;
        // The one it was dragged to may be gone.
        var there = dragged is { } spot ? monitors.FirstOrDefault(m => m.Bounds.Contains(spot)) : null;
        if (there is null) dragged = null;
        var monitor = there ?? monitors.FirstOrDefault(m => m.Focused) ?? monitors[0];
        var area = monitor.Bounds;

        // However big it's meant to be, it has to fit.
        var size = Math.Min(_settings.BarSize / 100.0, Math.Min(area.Width / (double)FullWidth, area.Height / (double)FullHeight));
        _tall = Even((Circle - 2) * size);
        foreach (var apply in _sized) apply(size);
        var (wide, tall) = ((int)(FullWidth * size), (int)(FullHeight * size));
        _window.SetDefaultSize(wide, tall);
        _window.SetSizeRequest(wide, tall);

        // Near the top, the card opens below the bar. Near the bottom, above it.
        _shell.SetHalign(Side);
        _shell.SetValign(Hangs ? Gtk.Align.Start : Gtk.Align.End);
        _card.SetTransitionType(Hangs ? Gtk.RevealerTransitionType.SlideDown : Gtk.RevealerTransitionType.SlideUp);
        _bar.ReorderChildAfter(Hangs ? _card : _row, Hangs ? _row : _card);

        Layer.SetMonitor(_window, monitor.Name);
        Layer.SetOver(_window, over: dragged is not null);
        var down = Hangs ? Layer.Edge.Top : Layer.Edge.Bottom;
        if (dragged is { } at)
        {
            // The corner or edge that stays put is what's remembered. Its distance to each side is what has to be given.
            var left = Math.Clamp(at.X - area.X, BySide(0, TypingWidth / 2, TypingWidth), area.Width - BySide(TypingWidth, TypingWidth / 2, 0)) - BySide(Edge, wide / 2, wide - Edge);
            var top = Math.Clamp(at.Y - area.Y, 0, area.Height);
            Layer.Stick(_window, (Layer.Edge.Left, left), (down, (Hangs ? top : area.Height - top) - Edge));
            _corner = new Point(area.X + left, area.Y + (Hangs ? top - Edge : top + Edge - tall));
        }
        else
        {
            if (Side == Gtk.Align.Center) Layer.Stick(_window, (down, Gap - Edge));
            else Layer.Stick(_window, (Side == Gtk.Align.Start ? Layer.Edge.Left : Layer.Edge.Right, Gap - Edge), (down, Gap - Edge));
            // Where the compositor puts it, which keeps out of the way of panels.
            var free = monitor.Usable;
            _corner = new Point(BySide(free.Left + Gap - Edge, free.Left + (free.Width - wide) / 2, free.Right - Gap + Edge - wide), Hangs ? free.Top + Gap - Edge : free.Bottom - Gap + Edge - tall);
        }
        Reshaped?.Invoke();
    }

    /// <summary>The part of the window that the bar itself is in.</summary>
    private Rectangle Inside
    {
        get
        {
            if (!_bar.ComputeBounds(_window, out var bounds)) return Rectangle.Empty;
            return new Rectangle((int)bounds.GetX(), (int)bounds.GetY(), (int)Math.Ceiling(bounds.GetWidth()), (int)Math.Ceiling(bounds.GetHeight()));
        }
    }

    /// <summary>The part of the desktop the bar covers. Empty when it isn't showing.</summary>
    public Rectangle Covers
    {
        get
        {
            if (!_shown) return Rectangle.Empty;
            var inside = Inside;
            inside.Offset(_corner);
            return inside;
        }
    }

    private void OnResized()
    {
        // Later, because it's in the middle of working out its layout.
        Ui.Post(() =>
        {
            ApplyClickable();
            ScrollBack();
            Reshaped?.Invoke();
        });
    }

    /// <summary>What's written scrolls down to a new line before the bar has grown for it, and would stay there with the first line out of sight.</summary>
    private void ScrollBack()
    {
        // How far down the words really go. What it says itself counts the empty part below them as well.
        _input.GetBuffer().GetEndIter(out var end);
        _input.GetLineYrange(end, out var last, out var high);
        var most = Math.Max(0, last + high - _input.GetHeight());
        var scrolled = _inputScroll.GetVadjustment();
        if (scrolled.Value > most) scrolled.SetValue(most);
    }

    private void ApplyClickable()
    {
        Layer.SetClickable(_window, _aside || !_shown ? null : Inside);
        // It only counts from the next frame on.
        _window.QueueDraw();
    }

    /// <summary>Lets clicks through and gives up the keyboard while the AI needs both, or takes them again.</summary>
    /// <returns>Whether anything changed.</returns>
    public bool StepAside(bool on)
    {
        if (on && Active) SetKeys(Layer.Keys.Never);
        else if (!on && _keys == Layer.Keys.Never && _shown) SetKeys(Layer.Keys.WhenClicked);
        if (_aside == on) return false;
        _aside = on;
        ApplyClickable();
        return true;
    }

    private bool _dragging;

    /// <summary>Follows the mouse until it's let go of. It goes by where the mouse is on the desktop, because the bar moves along under it.</summary>
    private async Task DragAsync()
    {
        _dragging = true;
        try
        {
            var from = _hyprland.Cursor();
            var start = Covers;
            var (at, moved) = (from, false);
            // Once more after it's let go of, because the mouse can have gone further since the last look.
            for (var going = true; going;)
            {
                await Task.Delay(16);
                going = _dragging;
                at = _hyprland.Cursor();
                if (!moved && Math.Abs(at.X - from.X) + Math.Abs(at.Y - from.Y) < 6) continue;
                moved = true;
                if (_hyprland.Monitors().FirstOrDefault(m => m.Bounds.Contains(at.X, at.Y)) is not { } monitor) continue;
                var bar = start with { X = start.X + at.X - from.X, Y = start.Y + at.Y - from.Y };
                _settings.BarPlace = Nearest(monitor.Bounds, new Point(bar.X + bar.Width / 2, bar.Y + bar.Height / 2));
                _settings.BarX = Math.Clamp(BySide(bar.Left, bar.Left + bar.Width / 2, bar.Right), monitor.Bounds.Left, monitor.Bounds.Right - 1);
                _settings.BarY = Math.Clamp(Hangs ? bar.Top : bar.Bottom, monitor.Bounds.Top, monitor.Bounds.Bottom - 1);
                Place();
            }
            if (moved) _settings.Save();
        }
        catch (InvalidOperationException) { }
    }

    /// <summary>The place that suits a spot on a monitor: which way there's room to grow.</summary>
    internal static BarPlace Nearest(Rectangle monitor, Point at)
    {
        var across = (at.X - monitor.Left) / (double)monitor.Width;
        var side = across < 1 / 3.0 ? 1 : across > 2 / 3.0 ? 2 : 0;
        return (BarPlace)(side + (at.Y < monitor.Top + monitor.Height / 2 ? 0 : 3));
    }

    // ----- coming and going

    /// <summary>Brings the bar up, unless it's already there. It doesn't take the keyboard.</summary>
    public void Appear()
    {
        if (_shown) return;
        _shown = true;
        _rise.Set(0);
        Place();
        Reshape();
        SetKeys(Layer.Keys.WhenClicked);
        _window.SetVisible(true);
        _rise.To(1, 160);
        ApplyClickable();
    }

    /// <summary>Puts the bar away, and stops listening: a microphone that's on has to be in plain sight.</summary>
    public void Dismiss()
    {
        if (!_shown) return;
        _shown = _hovered = false;
        _menu.Popdown();
        Talk(false);
        SetKeys(Layer.Keys.Never);
        ApplyClickable();
        _rise.To(0, 150, done: () =>
        {
            if (_shown) return;
            _window.SetVisible(false);
            Reshape();
        });
        Reshaped?.Invoke();
    }

    /// <summary>Brings it up as it was left: listening, or ready to type in.</summary>
    public void Summon()
    {
        Appear();
        var asking = _cardShows == CardShows.Question;
        if (_listening && !asking) return;
        SetKeys(Layer.Keys.Always);
        // Without a field, the safe answer is what gets the keyboard.
        if (_listening) _decline.GrabFocus();
        else _input.GrabFocus();
    }

    /// <summary>
    /// Brings the bar up to talk to or to type in, or switches it from one to the other. If it's already up that way,
    /// this hides it, whichever app has focus. With a question waiting, it first brings the keyboard to it.
    /// </summary>
    public void Toggle(bool talk)
    {
        if (_shown && _talking == talk && (_cardShows != CardShows.Question || Active))
        {
            Dismiss();
            return;
        }
        // First, so that it appears in the right shape.
        Talk(talk);
        Summon();
    }

    /// <summary>Turns the microphone off without hiding anything, because nobody's there to see that it's on.</summary>
    public void StopListening() => Talk(false);

    // This is what the person asked for, so it stays true even if the microphone then turns out not to work.
    private void Talk(bool on)
    {
        if (_talking == on) return;
        _talking = on;
        VoiceChanged?.Invoke(on);
    }

    private void OnVoice()
    {
        // Not through Talk, because this also tries again after the microphone didn't work.
        _talking = true;
        VoiceChanged?.Invoke(true);
    }

    /// <summary>Brings it up ready to type in, even if it was listening.</summary>
    public void Write()
    {
        Talk(false);
        Summon();
    }

    /// <summary>The same, with something there to change or send. What was being typed can be brought back with Up.</summary>
    public void Write(string text)
    {
        Write();
        if (text.Length == 0) return;
        if (_input.Text().Trim().Length > 0 && _input.Text() != text) _recall.Add(_input.Text());
        _input.Write(text);
    }

    private void SetKeys(Layer.Keys keys)
    {
        _from = null;
        if (_keys == keys) return;
        Layer.SetKeys(_window, _keys = keys);
        _window.QueueDraw();
    }

    /// <summary>Gives the keyboard back to the app that had it. A click on the bar gets it again.</summary>
    private void LetGo()
    {
        SetKeys(Layer.Keys.Never);
        _keysTimer.Start(150);
    }

    private bool IsOver(double x, double y) => Inside.Contains((int)x, (int)y);

    /// <summary>Lets go of the keyboard once the mouse goes off to do something else. A nudge of the desk doesn't count.</summary>
    private void OnWander(double x, double y)
    {
        if (_keys != Layer.Keys.Always) return;
        _from ??= (x, y);
        if (!IsOver(x, y) && Math.Abs(x - _from.Value.X) + Math.Abs(y - _from.Value.Y) > Leaves) SetKeys(Layer.Keys.WhenClicked);
    }

    // ----- what it shows

    public void SetStatus(AgentStatus status)
    {
        var was = _phase;
        (_phase, _statusText) = (status.Phase, status.Text);
        // Nothing to say about still listening each time a task ends. The ring already shows it.
        if (was != _phase && !Busy) _label = "";
        Reshape();
        UpdateWeather();
        if (was != _phase && Busy && !Working(_phase)) _bar.Tell(status.Text);
    }

    private static bool Working(AgentPhase phase) => phase is AgentPhase.Thinking or AgentPhase.Acting;

    private void UpdateWeather()
    {
        _sky.Show(_phase switch
        {
            AgentPhase.Idle => _gettingReady ? Weather.Windy : Weather.Calm,
            AgentPhase.Thinking => Weather.Windy,
            AgentPhase.Acting => Weather.Racing,
            _ => Weather.Sunny,
        });
        _sky.Swell(_speaking);
    }

    /// <summary>Shows a word or two next to the circle.</summary>
    /// <param name="brief">Whether to take it away again shortly.</param>
    private void ShowLabel(string text, bool brief = false)
    {
        _labelTimer.Stop();
        _label = text;
        if (brief) _labelTimer.Start(1800);
        Reshape();
        if (_listening && !Busy) _bar.Tell(text);
    }

    /// <summary>Works out what's showing from the state it's in, and moves to that shape.</summary>
    private void Reshape()
    {
        var typed = _input.Text().Trim().Length > 0;
        var words = Busy ? _statusText : _label.Length == 0 && _picture is not null ? "With a picture" : _label;
        // The old words stay while they slide shut.
        if (words.Length > 0) _status.SetText(words);
        // Opened wide for a question, it's as wide as for typing, but there's nothing to type in.
        _statusPart.SetRevealChild(_listening && words.Length > 0);
        _typePart.SetRevealChild(!_listening);
        _hoverResume.SetVisible(_phase == AgentPhase.TakenOver);
        _type.SetVisible(_hovered);
        _hoverMore.SetVisible(_hovered);
        _hoverStop.SetVisible(Busy);
        _hoverPart.SetRevealChild(_listening && (_hovered || Busy));

        _hint.SetText(Busy ? _statusText : _opening ? "Opening the picture" : _picture is not null ? "Ask about this picture" : _about.Length > 0 ? $"Go on: {_about}" : "What should I do?");
        _hint.SetVisible(_input.Text().Length == 0);
        // There's only so much room, and a question comes first.
        _chip.SetVisible((_picture is not null || _opening) && _cardShows == CardShows.Nothing);
        _resume.SetVisible(_phase == AgentPhase.TakenOver);
        _stop.SetVisible(Busy);
        // While the agent works, Stop takes Send's place until there's something to send.
        _send.SetVisible(typed || !Busy);
        _send.SetSensitive(typed);

        _approve.SetVisible(_cardShows == CardShows.Question);
        _decline.SetVisible(_cardShows == CardShows.Question);
        _setup.SetVisible(_cardShows == CardShows.Setup);
        if (_cardShows != CardShows.Nothing) _card.SetVisible(true);
        _card.SetRevealChild(_cardShows != CardShows.Nothing);
        // Without animation, or out of sight, it's shut right away.
        if (_cardShows == CardShows.Nothing && !_card.GetChildRevealed()) _card.SetVisible(false);

        var needed = _phase is AgentPhase.TakenOver or AgentPhase.Confirming or AgentPhase.YourTurn;
        Mark("needed", needed);
        Mark("awake", !needed && (_listening || Active || Working(_phase)));
    }

    private void Mark(string name, bool on)
    {
        if (on) _bar.AddCssClass(name);
        else _bar.RemoveCssClass(name);
    }

    private void OpenCard(CardShows shows, string text = "")
    {
        _cardShows = shows;
        // The old words stay while it closes.
        if (shows != CardShows.Nothing) _cardText.SetText(text);
        Reshape();
        if (shows != CardShows.Nothing) _bar.Tell(text);
    }

    public void ShowSetup() => OpenCard(CardShows.Setup, "Choose an AI to get started.");

    /// <summary>Closes the card, unless there's a question in it that hasn't been answered.</summary>
    public void CloseCard()
    {
        if (_cardShows != CardShows.Question) OpenCard(CardShows.Nothing);
    }

    /// <summary>Keeps what the AI last said, so that it can still be read once it has gone from the screen.</summary>
    public void Remember(string answer) => _lastAnswer = answer;

    public async Task<bool> ConfirmAsync(string question, CancellationToken ct)
    {
        OpenCard(CardShows.Question, question);
        // Enter mustn't approve by accident, so the buttons don't take focus.
        Appear();
        var answer = _answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var _ = ct.Register(() => answer.TrySetCanceled(ct));
        try { return await answer.Task; }
        finally
        {
            _answer = null;
            OpenCard(CardShows.Nothing);
        }
    }

    /// <summary>Whether the microphone is on, which decides whether this is a circle or somewhere to type.</summary>
    public void SetVoice(bool on)
    {
        if (_listening == on) return;
        _listening = on;
        // Talking doesn't need the keyboard, so the app being worked on can have it back.
        if (on) LetGo();
        SetLevel(0);
        ShowLabel("");
        ReportComposing();
    }

    /// <summary>Swells the ring with how loud the microphone is, from 0 to 1.</summary>
    public void SetLevel(double level) => _loud.To(_listening ? 0.25 + level * 0.75 : 0, 90);

    private void DrawRing(Cairo.Context on, int wide, int tall)
    {
        if (_loud.Value < 0.01) return;
        var size = _bar.GetHeight() / (double)Circle;
        size = Math.Clamp(size, 0.5, 1.6);
        foreach (var (reach, strength) in new[] { (12 * size, 0.32 * Math.Max(0, _loud.Value - 0.25)), (6 * size, 0.6 * _loud.Value) })
        {
            // Between the bar's own outline and a larger one, so that none of it is over the bar.
            Outline(on, Edge, wide, tall, 23 * size);
            Outline(on, Edge - reach, wide, tall, 23 * size + reach);
            on.FillRule = Cairo.FillRule.EvenOdd;
            ((Tone)Skin.Now.SkyBright).Use(on, strength);
            on.Fill();
        }
    }

    private static void Outline(Cairo.Context on, double inset, int wide, int tall, double round)
    {
        var (left, top, right, bottom) = (inset, inset, wide - inset, tall - inset);
        round = Math.Min(round, Math.Min(right - left, bottom - top) / 2);
        on.NewSubPath();
        on.Arc(right - round, top + round, round, -Math.PI / 2, 0);
        on.Arc(right - round, bottom - round, round, 0, Math.PI / 2);
        on.Arc(left + round, bottom - round, round, Math.PI / 2, Math.PI);
        on.Arc(left + round, top + round, round, Math.PI, Math.PI * 1.5);
        on.ClosePath();
    }

    /// <summary>Voice is on but isn't listening yet, so anything said now would be missed.</summary>
    public void SetGettingReady()
    {
        _gettingReady = true;
        ShowLabel("Getting ready");
        UpdateWeather();
    }

    /// <summary>It can hear now. Says so for a moment, then shrinks to just the circle.</summary>
    public void SetReady()
    {
        (_gettingReady, _speaking) = (false, false);
        if (_listening) ShowLabel("Listening", brief: true);
        UpdateWeather();
    }

    public void SetHearing(bool speaking)
    {
        (_speaking, _gettingReady) = (speaking, false);
        UpdateWeather();
    }

    private void OnHover(bool over)
    {
        _over = over;
        InsideChanged?.Invoke();
        _hoverTimer.Start(over ? 120 : 450);
    }

    private void SetHovered(bool on)
    {
        if (_hovered == on) return;
        _hovered = on;
        Reshape();
    }

    // ----- typing

    private void Submit()
    {
        var text = _input.Text().Trim();
        if (text.Length == 0) return;
        // What they typed is still there once that's done.
        if (!_settings.Ready)
        {
            ShowSetup();
            return;
        }
        if (_opening)
        {
            _sendOnceOpen = true;
            return;
        }
        var picture = TakePicture();
        _input.Write("");
        SetKeys(Layer.Keys.WhenClicked);
        Submitted?.Invoke(text, picture);
    }

    /// <summary>The picture that's to go with the next message, however that's given. After this, it's gone from here.</summary>
    public Shot? TakePicture()
    {
        var picture = _picture;
        if (picture is not null) SetPicture(null);
        return picture;
    }

    /// <summary>Notes a message, however it was given, so that Up brings it back.</summary>
    public void Said(string text) => _recall.Add(text);
    /// <summary>Messages from before Cloudive was opened, the oldest first.</summary>
    public void SaidBefore(IEnumerable<string> texts) => _recall.Before(texts);
    /// <param name="texts">Which ones, or null for all of them.</param>
    public void Forget(IEnumerable<string>? texts = null) => _recall.Forget(texts);

    /// <summary>What the next message goes on with, or nothing if it's something new.</summary>
    public void GoOnAbout(string title)
    {
        _about = title;
        Reshape();
    }

    private void OnFocusChanged()
    {
        InsideChanged?.Invoke();
        Reshape();
        ReportComposing();
    }

    private void ReportComposing() => ComposingChanged?.Invoke(Active && !_listening && (_input.Text().Length > 0 || _picture is not null || _opening));

    private void OnInputChanged()
    {
        // They're not done after all.
        _sendOnceOpen = false;
        Reshape();
        ReportComposing();
    }

    private bool OnKey(int key, Gdk.ModifierType with)
    {
        var plain = (with & (Gdk.ModifierType.ShiftMask | Gdk.ModifierType.ControlMask | Gdk.ModifierType.AltMask)) == 0;
        if (key == Escape)
        {
            if (_answer is not null) _answer.TrySetResult(false);
            // The app that had it before gets the keyboard back.
            else LetGo();
            return true;
        }
        // While a word is being put together, such as in Chinese, the keys are for that.
        if (!_input.GetHasFocus() || _spelling) return false;
        // The answers come right after the message.
        if (plain && key == Tab && _answer is not null) return _approve.GrabFocus();
        if (plain && key is Up or Down) return GoThrough(key == Up ? -1 : 1);
        if (key is 'v' or 'V' && with.HasFlag(Gdk.ModifierType.ControlMask))
        {
            var clipboard = _input.GetClipboard();
            if (clipboard.GetFormats().ContainMimeType("text/uri-list"))
            {
                _ = PasteFileAsync(clipboard);
                return true;
            }
            if (HasCopiedPicture())
            {
                _ = OpenAsync(() => Copied.PictureAsync(clipboard));
                return true;
            }
        }
        if (key is not (Return or Enter) || with.HasFlag(Gdk.ModifierType.ShiftMask)) return false;
        Submit();
        return true;
    }

    /// <summary>Puts an earlier message in the field, or a later one, unless the caret still has lines to go through.</summary>
    private bool GoThrough(int by)
    {
        var buffer = _input.GetBuffer();
        buffer.GetIterAtMark(out var caret, buffer.GetInsert());
        var text = _input.Text();
        // Right after bringing one back, it goes straight on to the next, however many lines this one has.
        var untouched = _recalled.Length > 0 && text == _recalled && caret.IsEnd();
        if (!untouched && (by < 0 ? caret.GetLine() > 0 : caret.GetLine() < buffer.GetLineCount() - 1)) return false;
        if (_recall.Move(by, text) is not { } other) return false;
        _recalled = other;
        _input.Write(other);
        return true;
    }

    // ----- a picture to go with the message

    public void SetPicture(Shot? picture)
    {
        _pictures++;
        (_picture, _opening, _sendOnceOpen) = (picture, false, false);
        if (picture is not null)
        {
            // A small copy, because it would otherwise want to be as large as the picture.
            var small = Pictures.Fit(picture, Math.Max(1, (int)Math.Min(110, Math.Max(48.0, 48.0 * picture.Width / picture.Height))));
            _thumbnail.SetPaintable(Gdk.Texture.NewFromBytes(GLib.Bytes.New(small.Data)));
            _thumbnail.SetSizeRequest((int)Math.Clamp(48.0 * picture.Width / picture.Height, 36, 110), 48);
        }
        else _thumbnail.SetPaintable(null);
        Reshape();
        ReportComposing();
    }

    private async Task OpenAsync(Func<Task<byte[]>> read)
    {
        SetPicture(null);
        var mine = _pictures;
        _opening = true;
        _thumbnail.SetSizeRequest(64, 48);
        Reshape();
        ReportComposing();
        Shot? picture = null;
        var most = _settings.Provider.MaxImageEdge;
        // A big photo takes a moment. There are many ways for a file not to be what its name says.
        try { picture = await Task.Run(async () => Pictures.Read(await read(), most)); }
        catch (Exception) { }
        // It was taken away in the meantime, or there's a newer one.
        if (mine != _pictures) return;
        var send = _sendOnceOpen;
        SetPicture(picture);
        if (picture is null) Troubled?.Invoke("That picture couldn't be opened.");
        else if (send) Submit();
    }

    /// <summary>What was copied counts if it's a picture and not also words, the way a cell in a spreadsheet is.</summary>
    private bool HasCopiedPicture()
    {
        var kinds = _input.GetClipboard().GetFormats();
        return !kinds.ContainMimeType("text/plain") && !kinds.ContainMimeType("text/plain;charset=utf-8") && (kinds.ContainMimeType("image/png") || kinds.ContainMimeType("image/jpeg") || kinds.ContainMimeType("image/bmp") || kinds.ContainMimeType("image/webp"));
    }

    private static readonly HashSet<string> PictureKinds = new([".png", ".jpg", ".jpeg", ".jfif", ".bmp", ".gif", ".webp", ".heic", ".heif", ".avif"], StringComparer.OrdinalIgnoreCase);

    private static string? PictureIn(IEnumerable<string> files) => files.FirstOrDefault(file => PictureKinds.Contains(Path.GetExtension(file)));

    /// <summary>A file that was copied in a file manager. If it isn't a picture, where it is gets written down, as in any other field.</summary>
    private async Task PasteFileAsync(Gdk.Clipboard clipboard)
    {
        if (PictureIn(await Copied.FilesAsync(clipboard)) is { } picture) await OpenAsync(() => File.ReadAllBytesAsync(picture));
        else if (await clipboard.ReadTextAsync() is { Length: > 0 } text) _input.GetBuffer().InsertAtCursor(text, -1);
    }

    private bool OnDropped(GObject.Value value)
    {
        if (PictureIn(Copied.Files(value)) is not { } file) return false;
        _ = OpenAsync(() => File.ReadAllBytesAsync(file));
        // It has to be seen, and asked about.
        Write();
        return true;
    }

    // ----- the menu

    private void OpenMenu(Gtk.Widget from)
    {
        _menu.SetChild(NewMenu());
        _menu.SetPosition(Hangs ? Gtk.PositionType.Bottom : Gtk.PositionType.Top);
        if (from.ComputeBounds(_bar, out var at)) _menu.SetPointingTo(new Gdk.Rectangle { X = (int)at.GetX(), Y = (int)at.GetY(), Width = (int)at.GetWidth(), Height = (int)at.GetHeight() });
        // The mouse and the arrow keys have to reach it.
        _menu.Popup();
    }

    private Gtk.Widget NewMenu()
    {
        var pages = Gtk.Stack.New();
        pages.SetTransitionType(Gtk.StackTransitionType.SlideLeftRight);
        pages.SetVhomogeneous(false);
        pages.SetHhomogeneous(false);
        pages.SetInterpolateSize(true);
        Gtk.Button Item(string words, Action? action)
        {
            var button = Gtk.Button.New();
            var label = Gtk.Label.New(words);
            label.SetXalign(0);
            button.SetChild(label);
            button.OnClicked += (_, _) =>
            {
                if (action is null) return;
                _menu.Popdown();
                action();
            };
            return button;
        }
        var tasks = _settings.SavedTasks.Where(task => task.Text.Trim().Length > 0).ToList();
        var saved = Item("Saved tasks" + (tasks.Count > 0 ? "  ›" : ""), tasks.Count > 0 ? null : () => SavedTasksClicked?.Invoke());
        if (tasks.Count > 0) saved.OnClicked += (_, _) => pages.SetVisibleChildName("saved");
        var first = Ui.Column(0);
        if (News() is { } news)
        {
            first.Append(Item(news.Words, news.Do));
            first.Append(Gtk.Separator.New(Gtk.Orientation.Horizontal));
        }
        first.Append(Item("New task", () => NewTaskClicked?.Invoke()));
        if (_lastAnswer.Length > 0) first.Append(Item("Read the last answer", () => AnswerWanted?.Invoke(_lastAnswer)));
        first.Append(Item("History", () => HistoryClicked?.Invoke()));
        first.Append(saved);
        first.Append(Item(_showMe ? "Turn off Show me mode" : "Show me where to click instead", () => ShowMeChanged?.Invoke(_showMe = !_showMe)));
        first.Append(Gtk.Separator.New(Gtk.Orientation.Horizontal));
        first.Append(Item("Settings", () => SettingsClicked?.Invoke()));
        var shortcut = _talking ? _settings.Shortcut : _settings.TypeShortcut;
        first.Append(Item(shortcut.Length > 0 ? $"Hide ({shortcut})" : "Hide", () => HideClicked?.Invoke()));
        first.Append(Item("Quit Cloudive", () => QuitClicked?.Invoke()));
        pages.AddNamed(first, "first");

        var back = Item("‹  Back", null);
        back.OnClicked += (_, _) => pages.SetVisibleChildName("first");
        var list = Ui.Column(0);
        foreach (var task in tasks) list.Append(Item(task.Title, () => SavedTaskChosen?.Invoke(task.Text.Trim())));
        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetPropagateNaturalHeight(true);
        scroll.SetMaxContentHeight(420);
        scroll.SetChild(list);
        pages.AddNamed(Ui.Column(0, back, Gtk.Separator.New(Gtk.Orientation.Horizontal), scroll, Gtk.Separator.New(Gtk.Orientation.Horizontal), Item("Change these", () => SavedTasksClicked?.Invoke())), "saved");
        return pages;
    }
}
