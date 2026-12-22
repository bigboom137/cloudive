using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Cloudive.Agent;
using Cloudive.Native;

namespace Cloudive.UI;

/// <summary>The floating bar: what the agent is doing, what it said, and where to talk to it.</summary>
public partial class BarWindow : Window
{
    // Enough space above the bar for its card, so nothing that needs a click ends up off the screen.
    private const double RoomAbove = 430;

    private readonly AppSettings _settings;
    private TaskCompletionSource<bool>? _answer;
    private AgentPhase _phase = AgentPhase.Idle;
    private bool _cardOpen, _leaving, _speaking, _gettingReady, _breezy;
    private nint? _handle;

    public event Action<string>? Submitted;
    public event Action? StopClicked, ResumeClicked, SettingsClicked, NewTaskClicked, HideClicked, QuitClicked;
    public event Action<bool>? ShowMeChanged, VoiceChanged, ComposingChanged;

    public BarWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            Win32.SetExStyle(Handle, Win32.WS_EX_TOOLWINDOW, true);
            // Keeps the bar out of screenshots, so the model never sees or tries to use it.
            Win32.SetWindowDisplayAffinity(Handle, Win32.WDA_EXCLUDEFROMCAPTURE);
        };
        Place();
        Deactivated += (_, _) => OnFocusChanged();
        Activated += (_, _) => OnFocusChanged();
    }

    internal nint Handle => _handle ??= Dispatcher.Invoke(() => new WindowInteropHelper(this).Handle);

    private void Place()
    {
        var area = SystemParameters.WorkArea;
        var center = _settings.BarCenterX ?? area.Left + area.Width / 2;
        var bottom = _settings.BarBottom ?? area.Bottom;

        // The monitor it was last on may be gone.
        double left = SystemParameters.VirtualScreenLeft, top = SystemParameters.VirtualScreenTop;
        center = Math.Clamp(center, left + Width / 2, left + SystemParameters.VirtualScreenWidth - Width / 2);
        bottom = Math.Clamp(bottom, top + RoomAbove, top + SystemParameters.VirtualScreenHeight);

        Left = center - Width / 2;
        Top = bottom - Height;
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        DragMove();
        _settings.BarCenterX = Left + Width / 2;
        _settings.BarBottom = Top + Height;
        _settings.Save();
        Place();
    }

    public void SetClickThrough(bool on) => Win32.SetExStyle(Handle, Win32.WS_EX_TRANSPARENT, on);

    /// <summary>Blows the bar in and puffs it up, unless it's already there.</summary>
    public void Appear()
    {
        if (IsVisible && !_leaving) return;
        if (!IsVisible)
        {
            Motion.Set(Shell, OpacityProperty, 0);
            Motion.Set(ShellShift, TranslateTransform.XProperty, -90);
            Motion.Set(ShellShift, TranslateTransform.YProperty, 14);
            SetScale(ShellScale, 0.94);
            Motion.Set(Body, CloudShape.PuffinessProperty, 0);
        }
        _leaving = false;
        Show();
        Motion.To(Shell, OpacityProperty, 1, 220);
        Motion.To(ShellShift, TranslateTransform.XProperty, 0, 520);
        Motion.To(ShellShift, TranslateTransform.YProperty, 0, 520);
        ScaleTo(ShellScale, 1, 520, Motion.Out);
        Motion.To(Body, CloudShape.PuffinessProperty, 1, 720, Motion.Settle);
    }

    /// <summary>Blows the bar away.</summary>
    public void Dismiss()
    {
        if (!IsVisible || _leaving) return;
        _leaving = true;
        Motion.To(ShellShift, TranslateTransform.XProperty, 90, 200, Motion.In);
        ScaleTo(ShellScale, 0.96, 200, Motion.In);
        Motion.To(Shell, OpacityProperty, 0, 200, Motion.In, () => { if (_leaving) { _leaving = false; Hide(); } });
    }

    public void Summon()
    {
        Appear();
        Activate();
        Input.Focus();
    }

    /// <summary>Hides the bar if it can be seen, whichever app has focus, and brings it up otherwise.</summary>
    public void Toggle()
    {
        if (IsVisible && !_leaving) Dismiss();
        else Summon();
    }

    public void SetStatus(AgentStatus status)
    {
        _phase = status.Phase;
        var busy = _phase != AgentPhase.Idle;
        ShowStatus(busy ? status.Text : "");
        StopButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        UpdateSend();
        Placeholder.Text = busy ? "Change course, or add something" : "What should I do?";
        ResumeButton.Visibility = _phase == AgentPhase.TakenOver ? Visibility.Visible : Visibility.Collapsed;
        if (_phase == AgentPhase.TakenOver) _cardOpen = true;
        SizeCard();
        UpdateColors();
        UpdateWeather();
    }

    private static bool Working(AgentPhase phase) => phase is AgentPhase.Thinking or AgentPhase.Acting;

    private void ShowStatus(string text)
    {
        StatusText.Text = text;
        StatusText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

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

        if (_breezy == Working(_phase)) return;
        _breezy = !_breezy;
        Motion.To(Breeze, OpacityProperty, _breezy ? 1 : 0, 400);
        foreach (var (streak, time, delay) in new[] { (BreezeTop, 3400, 0.0), (BreezeBottom, 4300, 0.25) })
        {
            if (_breezy) Motion.Flow(streak, TranslateTransform.XProperty, -140, Width, time, delay);
            else Motion.Set(streak, TranslateTransform.XProperty, -140);
        }
    }

    private void UpdateColors()
    {
        var needsPerson = _phase is AgentPhase.TakenOver or AgentPhase.Confirming or AgentPhase.YourTurn;
        Body.SetResourceReference(CloudShape.StrokeProperty, needsPerson ? "SunDeep" : IsActive || Working(_phase) ? "SkyBright" : "Line");
        Body.StrokeThickness = needsPerson ? 2 : 1.5;
    }

    public void SetAsked(string text)
    {
        AskedText.Text = text.ReplaceLineEndings(" ");
        AskedText.Visibility = Visibility.Visible;
        ReplyText.Text = "";
        ReplyText.Visibility = Visibility.Collapsed;
        SetupButton.Visibility = Visibility.Collapsed;
        _cardOpen = true;
        SizeCard();
    }

    public void ShowReply(string text, bool isError = false)
    {
        ReplyText.Visibility = Visibility.Visible;
        ReplyText.SetResourceReference(TextBlock.ForegroundProperty, isError ? "Coral" : "Text");
        SetupButton.Visibility = Visibility.Collapsed;
        if (ReplyText.Text != text)
        {
            ReplyText.Text = text;
            Motion.Set(ReplyText, OpacityProperty, 0);
            Motion.To(ReplyText, OpacityProperty, 1, 260);
        }
        _cardOpen = true;
        SizeCard();
    }

    public void ShowSetup()
    {
        AskedText.Visibility = Visibility.Collapsed;
        ShowReply("Choose an AI to get started.");
        SetupButton.Visibility = Visibility.Visible;
        SizeCard();
    }

    public void ClearCard()
    {
        ReplyText.Text = AskedText.Text = "";
        AskedText.Visibility = Visibility.Collapsed;
        SetupButton.Visibility = Visibility.Collapsed;
        _cardOpen = false;
        SizeCard();
    }

    /// <summary>Slides the card open, shut, or to fit what's now in it.</summary>
    private void SizeCard() => Motion.To(Card, HeightProperty, _cardOpen ? CardBody.ActualHeight : 0, 240);

    private void OnCardBodySized(object sender, SizeChangedEventArgs e) => SizeCard();

    public async Task<bool> ConfirmAsync(string question, CancellationToken ct)
    {
        var before = (ReplyText.Text, ReplyText.Visibility);
        ShowQuestion(question);
        Appear();
        // Enter mustn't approve by accident, so the buttons don't take focus.
        var answer = _answer = new TaskCompletionSource<bool>();
        await using var _ = ct.Register(() => answer.TrySetCanceled(ct));
        try { return await answer.Task; }
        finally
        {
            _answer = null;
            ConfirmButtons.Visibility = Visibility.Collapsed;
            (ReplyText.Text, ReplyText.Visibility) = before;
            SizeCard();
        }
    }

    internal void ShowQuestion(string question)
    {
        ConfirmButtons.Visibility = Visibility.Visible;
        ShowReply(question);
    }

    public void SetVoice(bool on, string? tip = null)
    {
        VoiceButton.IsChecked = on;
        VoiceButton.ToolTip = tip ?? (on ? "Stop listening" : "Talk to Cloudive");
    }

    /// <summary>Voice is on but isn't listening yet, so anything said now would be missed.</summary>
    public void SetGettingReady()
    {
        _gettingReady = true;
        if (_phase == AgentPhase.Idle) ShowStatus("Getting ready");
        UpdateWeather();
    }

    public void SetHearing(bool speaking)
    {
        (_speaking, _gettingReady) = (speaking, false);
        if (_phase == AgentPhase.Idle) ShowStatus(speaking ? "Hearing you" : VoiceButton.IsChecked == true ? "Listening" : "");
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
        UpdateColors();
        ReportComposing();
    }

    private void ReportComposing() => ComposingChanged?.Invoke(IsActive && Input.Text.Length > 0);

    private void UpdateSend()
    {
        var typed = Input.Text.Trim().Length > 0;
        SendButton.IsEnabled = typed;
        // While the agent works, Stop takes Send's place until there's something to send.
        SendButton.Visibility = typed || _phase == AgentPhase.Idle ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnInputChanged(object sender, TextChangedEventArgs e)
    {
        Placeholder.Visibility = Input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSend();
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

    private void OnMore(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = MoreButton };
        void Add(string header, Action? action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action?.Invoke();
            menu.Items.Add(item);
        }
        Add("New task", NewTaskClicked);
        Add("Settings", SettingsClicked);
        Add($"Hide ({_settings.Shortcut})", HideClicked);
        menu.Items.Add(new Separator());
        Add("Quit Cloudive", QuitClicked);
        menu.IsOpen = true;
    }

    private static void SetScale(ScaleTransform transform, double value)
    {
        Motion.Set(transform, ScaleTransform.ScaleXProperty, value);
        Motion.Set(transform, ScaleTransform.ScaleYProperty, value);
    }

    private static void ScaleTo(ScaleTransform transform, double value, int milliseconds, System.Windows.Media.Animation.IEasingFunction easing)
    {
        Motion.To(transform, ScaleTransform.ScaleXProperty, value, milliseconds, easing);
        Motion.To(transform, ScaleTransform.ScaleYProperty, value, milliseconds, easing);
    }

    private void OnApprove(object sender, RoutedEventArgs e) => _answer?.TrySetResult(true);
    private void OnDecline(object sender, RoutedEventArgs e) => _answer?.TrySetResult(false);
    private void OnResume(object sender, RoutedEventArgs e) => ResumeClicked?.Invoke();
    private void OnSettings(object sender, RoutedEventArgs e) => SettingsClicked?.Invoke();
    private void OnSend(object sender, RoutedEventArgs e) => Submit();
    private void OnStop(object sender, RoutedEventArgs e) => StopClicked?.Invoke();
    private void OnShowMe(object sender, RoutedEventArgs e) => ShowMeChanged?.Invoke(ShowMeButton.IsChecked == true);
    private void OnVoice(object sender, RoutedEventArgs e) => VoiceChanged?.Invoke(VoiceButton.IsChecked == true);
}
