using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Cloudive.Agent;
using Cloudive.Native;

namespace Cloudive.UI;

public enum BarPlace { TopMiddle, TopLeft, TopRight, BottomMiddle, BottomLeft, BottomRight }

/// <summary>
/// What there is to see of Cloudive while it waits or works. Listening, it's a circle that widens when it has something
/// to show. For typing, it's a short bar. What the AI says goes in <see cref="CaptionWindow"/> and <see cref="AnswerWindow"/> instead.
/// </summary>
public partial class BarWindow : Window
{
    private enum CardShows { Nothing, Question, Setup }

    // All of these are at the usual size.
    private const double FullWidth = 436, FullHeight = 400, Edge = 20;
    internal const double TypingWidth = 380, Circle = 46;
    // Enough space for the bar and its card, so nothing that needs a click ends up off the screen.
    private const double Room = 340;
    // Between the bar and the edge of the screen.
    private const double Gap = 10;

    private readonly AppSettings _settings;
    private readonly DispatcherTimer _hoverTimer, _labelTimer;
    private TaskCompletionSource<bool>? _answer;
    private AgentPhase _phase = AgentPhase.Idle;
    private CardShows _card;
    private string _status = "", _label = "", _lastAnswer = "";
    private bool _leaving, _speaking, _gettingReady, _talking, _listening, _hovered, _menuOpen, _showMe;
    private double _width = TypingWidth;
    private nint? _handle;

    public event Action<string>? Submitted;
    /// <summary>The person wants to read the last answer again.</summary>
    public event Action<string>? AnswerWanted;
    public event Action? StopClicked, ResumeClicked, SettingsClicked, NewTaskClicked, HideClicked, QuitClicked, Reshaped;
    public event Action<bool>? ShowMeChanged, VoiceChanged, ComposingChanged;

    public BarWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        // Passing over it on the way to something else shouldn't make it open, and slipping off it shouldn't shut it.
        _hoverTimer = NewTimer(() => SetHovered(Shell.IsMouseOver || _menuOpen));
        _labelTimer = NewTimer(() => ShowLabel(""));
        SourceInitialized += (_, _) =>
        {
            Win32.SetExStyle(Handle, Win32.WS_EX_TOOLWINDOW, true);
            // Keeps the bar out of screenshots, so the model never sees or tries to use it.
            Win32.SetWindowDisplayAffinity(Handle, Win32.WDA_EXCLUDEFROMCAPTURE);
        };
        Place();
        Reshape();
        Deactivated += (_, _) => OnFocusChanged();
        Activated += (_, _) => OnFocusChanged();
    }

    private DispatcherTimer NewTimer(Action done)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
        timer.Tick += (_, _) => { timer.Stop(); done(); };
        return timer;
    }

    private static void Start(DispatcherTimer timer, int milliseconds)
    {
        timer.Stop();
        timer.Interval = TimeSpan.FromMilliseconds(milliseconds);
        timer.Start();
    }

    internal nint Handle => _handle ??= Dispatcher.Invoke(() => new WindowInteropHelper(this).Handle);
    internal bool Shown => IsVisible && !_leaving;
    private bool Busy => _phase != AgentPhase.Idle;
    private bool Hangs => _settings.BarPlace is BarPlace.TopMiddle or BarPlace.TopLeft or BarPlace.TopRight;

    /// <summary>Which side stays put when the bar changes width.</summary>
    private HorizontalAlignment Side => _settings.BarPlace switch
    {
        BarPlace.TopLeft or BarPlace.BottomLeft => HorizontalAlignment.Left,
        BarPlace.TopRight or BarPlace.BottomRight => HorizontalAlignment.Right,
        _ => HorizontalAlignment.Center,
    };

    private T BySide<T>(T left, T middle, T right) => Side switch { HorizontalAlignment.Left => left, HorizontalAlignment.Right => right, _ => middle };

    /// <summary>Puts the bar where the settings say, at the size they say.</summary>
    public void Place()
    {
        var area = SystemParameters.WorkArea;
        // However big it's meant to be, it has to fit.
        var size = Math.Min(_settings.BarSize / 100.0, Math.Min(area.Width / FullWidth, area.Height / Room));
        Zoom.ScaleX = Zoom.ScaleY = size;
        (Width, Height) = (FullWidth * size, FullHeight * size);

        // Near the top, the card opens below the bar. Near the bottom, above it.
        Shell.HorizontalAlignment = Side;
        Shell.VerticalAlignment = Hangs ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        Shell.RenderTransformOrigin = new Point(BySide(0, 0.5, 1), Hangs ? 0 : 1);
        Rows.Children.Remove(Card);
        Rows.Children.Insert(Hangs ? 1 : 0, Card);

        var at = new Point(BySide(area.Left + Gap, area.Left + area.Width / 2, area.Right - Gap), Hangs ? area.Top + Gap : area.Bottom - Gap);
        if (_settings is { BarX: { } x, BarY: { } y })
        {
            // Anywhere on any monitor. The one it was last on may be gone.
            area = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            var (wide, tall) = (TypingWidth * size, Room * size);
            at = new Point(
                Within(x, area.Left + BySide(0, wide / 2, wide), area.Right - BySide(wide, wide / 2, 0)),
                Within(y, area.Top + (Hangs ? 0 : tall), area.Bottom - (Hangs ? tall : 0)));
        }
        Left = at.X - BySide(Edge, FullWidth / 2, FullWidth - Edge) * size;
        Top = at.Y - (Hangs ? Edge : FullHeight - Edge) * size;
    }

    private static double Within(double value, double from, double to) => Math.Max(from, Math.Min(value, to));

    /// <summary>The place that suits a spot on a monitor: which way there's room to grow.</summary>
    internal static BarPlace Nearest(Rect monitor, Point at)
    {
        var across = (at.X - monitor.Left) / monitor.Width;
        var side = across < 1 / 3.0 ? 1 : across > 2 / 3.0 ? 2 : 0;
        return (BarPlace)(side + (at.Y < monitor.Top + monitor.Height / 2 ? 0 : 3));
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        var before = (Left, Top);
        DragMove();
        if ((Left, Top) == before) return;

        var screen = System.Windows.Forms.Screen.FromHandle(Handle).WorkingArea;
        _settings.BarPlace = Nearest(new Rect(screen.X, screen.Y, screen.Width, screen.Height), Row.PointToScreen(new Point(Row.ActualWidth / 2, Row.ActualHeight / 2)));
        // The corner or edge that now stays put is what's remembered, so that it lands where it was dropped.
        var row = Row.TransformToAncestor(this).TransformBounds(new Rect(Row.RenderSize));
        _settings.BarX = Left + BySide(row.Left, row.Left + row.Width / 2, row.Right);
        _settings.BarY = Top + (Hangs ? row.Top : row.Bottom);
        _settings.Save();
        Place();
        Reshaped?.Invoke();
    }

    public void SetClickThrough(bool on) => Win32.SetExStyle(Handle, Win32.WS_EX_TRANSPARENT, on);

    /// <summary>The part of the screen the bar covers, or is about to, in real pixels. Empty when it isn't showing.</summary>
    internal Rect Covers
    {
        get
        {
            if (!IsVisible || _leaving) return Rect.Empty;
            var (wide, tall) = (_width, Row.ActualHeight + CardHeight);
            var from = new Point(BySide(Edge, (FullWidth - wide) / 2, FullWidth - Edge - wide), Hangs ? Edge : FullHeight - Edge - tall);
            var content = (Visual)Content;
            return new Rect(content.PointToScreen(from), content.PointToScreen(from + new Vector(wide, tall)));
        }
    }

    /// <summary>Drops the bar in from the nearest edge, unless it's already there. It doesn't take focus.</summary>
    public void Appear()
    {
        if (IsVisible && !_leaving) return;
        _leaving = false;
        if (!IsVisible)
        {
            Place();
            Motion.Set(Shell, OpacityProperty, 0);
            Motion.Set(ShellShift, TranslateTransform.YProperty, Hangs ? -30 : 30);
            SetScale(0.7);
        }
        Reshape();
        Show();
        Motion.To(Shell, OpacityProperty, 1, 160);
        Motion.To(ShellShift, TranslateTransform.YProperty, 0, 420, Motion.Settle);
        ScaleTo(1, 420, Motion.Settle);
    }

    /// <summary>Puts the bar away, and stops listening: a microphone that's on has to be in plain sight.</summary>
    public void Dismiss()
    {
        if (!IsVisible || _leaving) return;
        // First, so that it leaves in the shape it's in.
        _leaving = true;
        _hovered = false;
        Talk(false);
        Motion.To(ShellShift, TranslateTransform.YProperty, Hangs ? -30 : 30, 170, Motion.In);
        ScaleTo(0.7, 170, Motion.In);
        Motion.To(Shell, OpacityProperty, 0, 170, Motion.In, () => { if (_leaving) { Hide(); _leaving = false; Reshape(); } });
        Reshaped?.Invoke();
    }

    /// <summary>Brings it up as it was left: listening, or ready to type in.</summary>
    public void Summon()
    {
        Appear();
        if (_listening) return;
        Activate();
        Input.Focus();
    }

    /// <summary>
    /// Brings the bar up to talk to or to type in, or switches it from one to the other. If it's already up that way,
    /// this hides it, whichever app has focus.
    /// </summary>
    public void Toggle(bool talk)
    {
        if (IsVisible && !_leaving && _talking == talk)
        {
            Dismiss();
            return;
        }
        // First, so that it appears in the right shape.
        Talk(talk);
        Summon();
    }

    // This is what the person asked for, so it stays true even if the microphone then turns out not to work.
    private void Talk(bool on)
    {
        if (_talking == on) return;
        _talking = on;
        VoiceChanged?.Invoke(on);
    }

    public void SetStatus(AgentStatus status)
    {
        var was = _phase;
        (_phase, _status) = (status.Phase, status.Text);
        // Nothing to say about still listening each time a task ends. The ring already shows it.
        if (was != _phase && !Busy) _label = "";
        Reshape();
        UpdateWeather();
    }

    private static bool Working(AgentPhase phase) => phase is AgentPhase.Thinking or AgentPhase.Acting;

    private void UpdateWeather()
    {
        SkyIcon.Show(_phase switch
        {
            AgentPhase.Idle => _gettingReady ? Weather.Windy : Weather.Calm,
            AgentPhase.Thinking => Weather.Windy,
            AgentPhase.Acting => Weather.Racing,
            _ => Weather.Sunny,
        });
        SkyIcon.Swell(_speaking);
    }

    /// <summary>Shows a word or two next to the circle.</summary>
    /// <param name="brief">Whether to take it away again shortly.</param>
    private void ShowLabel(string text, bool brief = false)
    {
        _labelTimer.Stop();
        _label = text;
        if (brief) Start(_labelTimer, 1800);
        Reshape();
    }

    /// <summary>Works out what's showing from the state it's in, and moves to that shape.</summary>
    private void Reshape()
    {
        // It keeps its shape on the way out.
        if (_leaving) return;
        static Visibility If(bool show) => show ? Visibility.Visible : Visibility.Collapsed;

        var typed = Input.Text.Trim().Length > 0;
        StatusText.Text = Busy ? _status : _label;
        StatusText.Visibility = If(_listening && StatusText.Text.Length > 0);
        Field.Visibility = If(!_listening);
        Placeholder.Text = Busy ? _status : "What should I do?";
        Placeholder.Visibility = If(Input.Text.Length == 0);
        ResumeButton.Visibility = If(_phase == AgentPhase.TakenOver);
        TypeButton.Visibility = If(_listening && _hovered);
        VoiceButton.Visibility = If(!_listening);
        MoreButton.Visibility = If(!_listening || _hovered);
        StopButton.Visibility = If(Busy);
        // While the agent works, Stop takes Send's place until there's something to send.
        SendButton.Visibility = If(!_listening && (typed || !Busy));
        SendButton.IsEnabled = typed;
        // Empty, it would still take up its margin.
        Buttons.Visibility = If(Buttons.Children.Cast<UIElement>().Any(button => button.Visibility == Visibility.Visible));

        ConfirmButtons.Visibility = If(_card == CardShows.Question);
        SetupButton.Visibility = If(_card == CardShows.Setup);

        var needsPerson = _phase is AgentPhase.TakenOver or AgentPhase.Confirming or AgentPhase.YourTurn;
        Body.SetResourceReference(Border.BorderBrushProperty, needsPerson ? "SunDeep" : _listening || IsActive || Working(_phase) ? "SkyBright" : "Line");

        _width = !_listening || _card != CardShows.Nothing ? TypingWidth : Circle + Needs(StatusText) + (Buttons.Visibility == Visibility.Visible ? Needs(Buttons) : StatusText.Visibility == Visibility.Visible ? 10 : 0);
        // Out of sight, it might as well already be there.
        if (IsVisible) Motion.To(Shell, WidthProperty, _width, 260);
        else Motion.Set(Shell, WidthProperty, _width);
        SizeCard();
    }

    private static double Needs(UIElement element)
    {
        if (element.Visibility != Visibility.Visible) return 0;
        element.InvalidateMeasure();
        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // Its row has to fit it in again, which it otherwise wouldn't know.
        ((UIElement)VisualTreeHelper.GetParent(element)).InvalidateMeasure();
        // Part of a pixel short is enough to cut the last letters off.
        return Math.Ceiling(element.DesiredSize.Width) + 1;
    }

    private double CardHeight => _card == CardShows.Nothing ? 0 : CardBody.ActualHeight;

    /// <summary>Slides the card open, shut, or to fit what's now in it.</summary>
    private void SizeCard()
    {
        if (IsVisible) Motion.To(Card, HeightProperty, CardHeight, 240);
        else Motion.Set(Card, HeightProperty, CardHeight);
        Reshaped?.Invoke();
    }

    private void OnCardBodySized(object sender, SizeChangedEventArgs e) => SizeCard();

    private void OpenCard(CardShows shows, string text = "")
    {
        _card = shows;
        // The old words stay while it closes.
        if (shows != CardShows.Nothing) CardText.Text = text;
        Reshape();
    }

    public void ShowSetup() => OpenCard(CardShows.Setup, "Choose an AI to get started.");

    /// <summary>Closes the card, unless there's a question in it that hasn't been answered.</summary>
    public void CloseCard()
    {
        if (_card != CardShows.Question) OpenCard(CardShows.Nothing);
    }

    /// <summary>Keeps what the AI last said, so that it can still be read once it has gone from the screen.</summary>
    public void Remember(string answer) => _lastAnswer = answer;

    public async Task<bool> ConfirmAsync(string question, CancellationToken ct)
    {
        ShowQuestion(question);
        // Enter mustn't approve by accident, so the buttons don't take focus.
        Appear();
        var answer = _answer = new TaskCompletionSource<bool>();
        await using var _ = ct.Register(() => answer.TrySetCanceled(ct));
        try { return await answer.Task; }
        finally
        {
            _answer = null;
            OpenCard(CardShows.Nothing);
        }
    }

    internal void ShowQuestion(string question) => OpenCard(CardShows.Question, question);

    /// <summary>Whether the microphone is on, which decides whether this is a circle or somewhere to type.</summary>
    public void SetVoice(bool on)
    {
        if (_listening == on) return;
        _listening = on;
        if (!on) SetLevel(0);
        Motion.To(InnerRing, OpacityProperty, on ? QuietRing : 0, 200);
        ShowLabel("");
        ReportComposing();
    }

    private const double QuietRing = 0.22;

    /// <summary>Swells the rings with how loud the microphone is, from 0 to 1.</summary>
    public void SetLevel(double level)
    {
        if (!_listening) level = 0;
        Motion.To(InnerRing, OpacityProperty, _listening ? QuietRing + level * 0.5 : 0, 90);
        Motion.To(OuterRing, OpacityProperty, level * 0.4, 90);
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

    private void Submit()
    {
        var text = Input.Text.Trim();
        if (text.Length == 0) return;
        Input.Clear();
        Submitted?.Invoke(text);
    }

    private void OnFocusChanged()
    {
        Reshape();
        ReportComposing();
    }

    private void ReportComposing() => ComposingChanged?.Invoke(IsActive && !_listening && Input.Text.Length > 0);

    private void OnInputChanged(object sender, TextChangedEventArgs e)
    {
        Reshape();
        ReportComposing();
    }

    private void OnInputKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            var at = Input.SelectionStart;
            Input.SelectedText = "\n";
            Input.Select(at + 1, 0);
        }
        else Submit();
    }

    private void OnHover(object sender, MouseEventArgs e) => Start(_hoverTimer, Shell.IsMouseOver ? 120 : 450);

    internal void SetHovered(bool on)
    {
        if (_hovered == on) return;
        _hovered = on;
        Reshape();
    }

    private void OnMore(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = MoreButton };
        MenuItem Add(string header, Action? action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action?.Invoke();
            menu.Items.Add(item);
            return item;
        }
        Add("New task", NewTaskClicked);
        if (_lastAnswer.Length > 0) Add("Read the last answer", () => AnswerWanted?.Invoke(_lastAnswer));
        Add(_showMe ? "Turn off Show me mode" : "Show me where to click instead", () => ShowMeChanged?.Invoke(_showMe = !_showMe));
        menu.Items.Add(new Separator());
        Add("Settings", SettingsClicked);
        Add($"Hide ({(_talking ? _settings.Shortcut : _settings.TypeShortcut)})", HideClicked);
        Add("Quit Cloudive", QuitClicked);
        // The mouse leaves the bar for the menu, which would otherwise close what the menu hangs from.
        _menuOpen = true;
        menu.Closed += (_, _) => { _menuOpen = false; Start(_hoverTimer, 450); };
        menu.IsOpen = true;
    }

    private void SetScale(double value)
    {
        Motion.Set(ShellScale, ScaleTransform.ScaleXProperty, value);
        Motion.Set(ShellScale, ScaleTransform.ScaleYProperty, value);
    }

    private void ScaleTo(double value, int milliseconds, System.Windows.Media.Animation.IEasingFunction easing)
    {
        Motion.To(ShellScale, ScaleTransform.ScaleXProperty, value, milliseconds, easing);
        Motion.To(ShellScale, ScaleTransform.ScaleYProperty, value, milliseconds, easing);
    }

    private void OnApprove(object sender, RoutedEventArgs e) => _answer?.TrySetResult(true);
    private void OnDecline(object sender, RoutedEventArgs e) => _answer?.TrySetResult(false);
    private void OnResume(object sender, RoutedEventArgs e) => ResumeClicked?.Invoke();
    private void OnSettings(object sender, RoutedEventArgs e) => SettingsClicked?.Invoke();
    private void OnSend(object sender, RoutedEventArgs e) => Submit();
    private void OnStop(object sender, RoutedEventArgs e) => StopClicked?.Invoke();

    private void OnType(object sender, RoutedEventArgs e) => Write();

    /// <summary>Brings it up ready to type in, even if it was listening.</summary>
    public void Write()
    {
        Talk(false);
        Summon();
    }

    private void OnVoice(object sender, RoutedEventArgs e)
    {
        // Not through Talk, because this also tries again after the microphone didn't work.
        _talking = true;
        VoiceChanged?.Invoke(true);
    }
}
