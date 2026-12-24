using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using Android.Window;
using Cloudive.Agent;

namespace Cloudive.UI;

internal enum SheetShows { Nothing, Compose, Listen, Question, Setup, Answer }

/// <summary>
/// The panel that comes up from the bottom of the screen: to type or talk to Cloudive, and for it to ask something or give its answer. It
/// covers the whole screen, so that a tap beside the panel closes it. When it's there is up to <see cref="Overlay"/>.
/// </summary>
internal sealed class SheetView : FrameLayout
{
    private readonly View _shade;
    private readonly Morph _panel;
    private readonly SkyIcon _icon;
    private readonly TextView _heading, _heard, _body;
    private readonly CappedScroll _bodyScroll;
    private readonly EditText _input;
    private readonly Wave _wave;
    private readonly ImageButton _mic, _send, _stop, _keyboard, _close;
    private readonly HorizontalScrollView _chipScroll;
    private readonly LinearLayout _chips, _buttons;
    private readonly Button _newTask, _showMe;
    private int _under;
    private bool _busy, _showsWhere, _leaving;
    private string _text = "";
    private Backer? _backer;

    public event Action<string>? Submitted;
    public event Action? Dismissed, StopClicked, SettingsClicked, NewTaskClicked, ReplyClicked;
    public event Action<bool>? ShowMeChanged, VoiceChanged, Answered;

    public SheetShows Shows { get; private set; }
    public EditText Input => _input;

    public SheetView(Context context) : base(context)
    {
        _shade = new View(context) { ContentDescription = "Close Cloudive" };
        // Darker towards the bottom, where the panel is.
        _shade.Background = new GradientDrawable(GradientDrawable.Orientation.TopBottom, [Color.Argb(40, 6, 18, 32), Color.Argb(150, 6, 18, 32)]);
        _shade.Click += (_, _) => { if (Shows != SheetShows.Question) Dismissed?.Invoke(); };
        AddView(_shade, new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        var column = new LinearLayout(context) { Orientation = Orientation.Vertical, Clickable = true };
        column.SetPadding(context.Dp(14), context.Dp(12), context.Dp(14), context.Dp(14));

        _body = context.Words("", 16);
        _bodyScroll = new CappedScroll(context) { Focusable = false };
        _bodyScroll.AddView(_body);

        var row = new LinearLayout(context) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        row.AddView(_icon = new SkyIcon(context), new LinearLayout.LayoutParams(context.Dp(42), context.Dp(42)) { RightMargin = context.Dp(10) });
        _heading = context.Words("", 17, bold: true);
        row.AddView(_heading, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        _heard = context.Words("", 17);
        _heard.SetMaxLines(4);
        _heard.Ellipsize = TextUtils.TruncateAt.Start;
        row.AddView(_heard, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));

        _input = new EditText(context) { Hint = "What should I do?", Background = null };
        _input.SetTextSize(Android.Util.ComplexUnitType.Sp, 17);
        _input.SetTextColor(context.Paint(Resource.Color.text));
        _input.SetHintTextColor(context.Paint(Resource.Color.text_quiet));
        _input.SetMaxLines(6);
        _input.InputType = InputTypes.ClassText | InputTypes.TextFlagCapSentences | InputTypes.TextFlagAutoCorrect;
        // Wraps like a message, but the keyboard's action key still sends.
        _input.SetHorizontallyScrolling(false);
        // Turned sideways, some keyboards would otherwise cover everything with a text box of their own.
        _input.ImeOptions = ImeAction.Send | (ImeAction)(int)(ImeFlags.NoExtractUi | ImeFlags.NoFullscreen);
        _input.SetPadding(0, context.Dp(9), context.Dp(4), context.Dp(9));
        _input.EditorAction += (_, e) => { e.Handled = true; Submit(); };
        // Enter on a real keyboard. The on-screen one sometimes keeps the press to itself and only lets the release through,
        // which would otherwise move on to the next control.
        _input.KeyPress += (_, e) =>
        {
            e.Handled = e.KeyCode is Keycode.Enter or Keycode.NumpadEnter;
            if (e.Handled) Submit();
        };
        _input.TextChanged += (_, _) => ShowButtons();
        row.AddView(_input, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));

        row.AddView(_wave = new Wave(context), new LinearLayout.LayoutParams(context.Dp(40), context.Dp(30)) { LeftMargin = context.Dp(8), RightMargin = context.Dp(8) });
        row.AddView(_keyboard = context.Round(Resource.Drawable.ic_keyboard, "Type instead", () => VoiceChanged?.Invoke(false)));
        row.AddView(_mic = context.Round(Resource.Drawable.ic_mic, "Talk instead", () => VoiceChanged?.Invoke(true)));
        row.AddView(_stop = context.Round(Resource.Drawable.ic_stop, "Stop", () => StopClicked?.Invoke(), Resource.Color.coral));
        row.AddView(_send = context.Round(Resource.Drawable.ic_send, "Send", Submit, Resource.Color.on_sky, Resource.Color.sky));
        row.AddView(_close = context.Round(Resource.Drawable.ic_close, "Close", () => Dismissed?.Invoke()));
        column.AddView(row, context.Wide());
        column.AddView(_bodyScroll, context.Wide(top: 8));

        _chips = new LinearLayout(context) { Orientation = Orientation.Horizontal };
        _newTask = Chip("New task", () => NewTaskClicked?.Invoke());
        _showMe = Chip("Show me where to tap", () =>
        {
            ShowMeChanged?.Invoke(_showsWhere = !_showsWhere);
            PaintChips();
        });
        Chip("Settings", () => SettingsClicked?.Invoke());
        _chipScroll = new HorizontalScrollView(context) { HorizontalScrollBarEnabled = false };
        _chipScroll.AddView(_chips);
        column.AddView(_chipScroll, context.Wide(top: 10));

        _buttons = new LinearLayout(context) { Orientation = Orientation.Horizontal };
        column.AddView(_buttons, context.Wide(top: 14));

        _panel = new Morph(context, column, 28, fromBottom: true, full: true);
        AddView(_panel, new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom | GravityFlags.CenterHorizontal));
        PaintChips();
    }

    private Button Chip(string text, Action clicked)
    {
        var chip = Context!.Push(text, clicked);
        chip.SetTextSize(Android.Util.ComplexUnitType.Sp, 14);
        chip.SetPadding(Context!.Dp(15), 0, Context!.Dp(15), 0);
        _chips.AddView(chip, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Context!.Dp(44)) { RightMargin = Context!.Dp(8) });
        return chip;
    }

    private void PaintChips()
    {
        _showMe.SetTextColor(Context!.Paint(_showsWhere ? Resource.Color.on_sky : Resource.Color.text));
        ((_showMe.Background as RippleDrawable)?.GetDrawable(0) as GradientDrawable)?.SetColor(Context!.Paint(_showsWhere ? Resource.Color.sky : Resource.Color.haze));
        _showMe.ContentDescription = _showsWhere ? "Show me where to tap, on" : "Show me where to tap, off";
    }

    public void SetShowMe(bool on)
    {
        _showsWhere = on;
        PaintChips();
    }

    // ----- what's in it

    /// <param name="text">The last answer, the question, or what's needed to get started.</param>
    public void Show(SheetShows shows, string text, bool busy)
    {
        var from = Shows;
        (Shows, _busy) = (shows, busy);
        if (shows == SheetShows.Nothing) return;
        var (composing, listening, asking, setup, answering) = (shows == SheetShows.Compose, shows == SheetShows.Listen, shows == SheetShows.Question, shows == SheetShows.Setup, shows == SheetShows.Answer);
        _shade.ImportantForAccessibility = asking ? ImportantForAccessibility.No : ImportantForAccessibility.Yes;
        // Screen readers say this when it appears.
        _panel.AccessibilityPaneTitle = asking ? "Cloudive asks if this is OK" : listening ? "Cloudive is listening" : answering ? "Cloudive's answer" : "Cloudive";
        _heading.Show(asking || setup || answering);
        _heading.Text = asking ? "Is this OK?" : answering ? "Answer" : "Welcome to Cloudive";
        _heard.Show(listening);
        if (listening && from != shows) SetHeard("");
        _input.Show(composing);
        _wave.Show(listening);
        _keyboard.Show(listening);
        _close.Show(listening || answering);
        _body.SetTextColor(Context!.Paint(composing ? Resource.Color.text_quiet : Resource.Color.text));
        _bodyScroll.Show(text.Length > 0 && !listening);
        // An answer gets most of the screen. Otherwise there has to be space for the keyboard.
        _bodyScroll.Share = answering ? 0.62 : 0.34;
        if (_text != text || from != shows)
        {
            _text = text;
            // Only answers are written with marks. A question is about what's on the screen, which has to be shown as it is.
            if (composing || answering) _body.TextFormatted = Context!.Written(text);
            else _body.Text = text;
            // Not if it's only being shown again, because it may be being read.
            _bodyScroll.ScrollTo(0, 0);
        }
        _chipScroll.Show(composing && !busy);
        _newTask.Show(text.Length > 0);
        _panel.SetEdge(asking ? Resource.Color.sun_deep : listening ? Resource.Color.sky_bright : Resource.Color.line, asking || listening ? 2 : 1);
        _icon.Show(asking ? Weather.Sunny : Weather.Calm);

        _buttons.RemoveAllViews();
        if (asking)
        {
            Choice("No", () => Answered?.Invoke(false));
            Choice("Yes, do it", () => Answered?.Invoke(true), primary: true);
        }
        else if (setup)
        {
            Choice("Not now", () => Dismissed?.Invoke());
            Choice("Choose an AI", () => SettingsClicked?.Invoke(), primary: true);
        }
        else if (answering)
        {
            Button copy = null!;
            copy = Choice("Copy", () =>
            {
                ((Android.Content.ClipboardManager)Context!.GetSystemService(Android.Content.Context.ClipboardService)!).PrimaryClip = ClipData.NewPlainText("Cloudive", AnswerText.Plain(_text));
                copy.Text = "Copied";
            });
            Choice("Reply", () => ReplyClicked?.Invoke(), primary: true);
        }
        _buttons.Show(asking || setup || answering);
        ShowButtons();
        if (from == shows) return;
        foreach (var (part, i) in new View[] { _bodyScroll, _chipScroll, _buttons }.Where(v => v.Visibility == ViewStates.Visible).Select((v, i) => (v, i))) part.Arrive(60 + 50 * i);
    }

    private Button Choice(string label, Action clicked, bool primary = false)
    {
        var button = Context!.Push(label, clicked, primary);
        _buttons.AddView(button, new LinearLayout.LayoutParams(0, Context!.Dp(50), 1) { LeftMargin = _buttons.ChildCount > 0 ? Context!.Dp(10) : 0 });
        return button;
    }

    private void ShowButtons()
    {
        var composing = Shows == SheetShows.Compose;
        var typed = _input.Text?.Trim().Length > 0;
        _mic.Show(composing && !typed);
        _stop.Show(composing && _busy && !typed);
        var wasThere = _send.Visibility == ViewStates.Visible;
        _send.Show(composing && typed);
        if (!composing || !typed || wasThere) return;
        (_send.ScaleX, _send.ScaleY) = (0.4f, 0.4f);
        _send.Animate()!.ScaleX(1)!.ScaleY(1)!.SetDuration(Motion.In)!.SetInterpolator(Motion.Spring)!.Start();
    }

    private void Submit()
    {
        var text = _input.Text?.Trim() ?? "";
        if (text.Length == 0) return;
        _input.Text = "";
        Submitted?.Invoke(text);
    }

    /// <summary>What the person is saying, as far as it's been made out.</summary>
    public void SetHeard(string text)
    {
        _heard.Text = text.Length > 0 ? text : "I'm listening";
        _heard.SetTextColor(Context!.Paint(text.Length > 0 ? Resource.Color.text : Resource.Color.text_quiet));
    }

    public void SetSpeaking(bool on)
    {
        if (Shows == SheetShows.Listen) _icon.Show(on ? Weather.Windy : Weather.Calm);
    }

    public void SetLevel(double level)
    {
        _wave.SetLevel(level);
        _icon.SetLevel(Shows == SheetShows.Listen ? level : 0);
    }

    // ----- coming and going

    public void Arrive()
    {
        if (_leaving) RequestApplyInsets();
        _leaving = false;
        _panel.Forget();
        _shade.Animate()!.Cancel();
        _panel.Animate()!.Cancel();
        _shade.Alpha = 0;
        _shade.Animate()!.Alpha(1)!.SetDuration(260)!.Start();
        (_panel.TranslationY, _panel.Alpha, _panel.ScaleX, _panel.ScaleY) = (Context!.Dp(150), 0, 0.94f, 0.94f);
        _panel.Animate()!.TranslationY(0)!.Alpha(1)!.ScaleX(1)!.ScaleY(1)!.SetDuration(Motion.In)!.SetInterpolator(Motion.Spring)!.Start();
    }

    public void Leave(Action done)
    {
        _leaving = true;
        _shade.Animate()!.Alpha(0)!.SetDuration(Motion.Out)!.Start();
        _panel.Animate()!.Cancel();
        _panel.Animate()!.TranslationY(Context!.Dp(70))!.Alpha(0)!.ScaleX(0.96f)!.ScaleY(0.96f)!.SetDuration(Motion.Out)!.SetInterpolator(Motion.Leave)!.WithEndAction(new Java.Lang.Runnable(done))!.Start();
    }

    /// <summary>Keeps the panel above the on-screen keyboard and the navigation bar.</summary>
    public override WindowInsets? OnApplyWindowInsets(WindowInsets? insets)
    {
        // The keyboard is leaving too, and following it down would call the panel back.
        if (insets is null || _leaving) return insets;
        var kept = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout() | WindowInsets.Type.Ime());
        var wide = Math.Max(0, (Resources!.DisplayMetrics!.WidthPixels - kept.Left - kept.Right - Context!.Dp(520)) / 2);
        SetPadding(0, kept.Top, 0, 0);
        var place = (LayoutParams)_panel.LayoutParameters!;
        (place.LeftMargin, place.RightMargin, place.BottomMargin) = (kept.Left + wide, kept.Right + wide, kept.Bottom);
        _panel.LayoutParameters = place;
        var moved = kept.Bottom - _under;
        _under = kept.Bottom;
        // It rides up and down with the keyboard, rather than being somewhere else all of a sudden.
        if (moved != 0 && IsLaidOut && Motion.On)
        {
            _panel.TranslationY += moved;
            _panel.Animate()!.TranslationY(0)!.Alpha(1)!.ScaleX(1)!.ScaleY(1)!.SetDuration(300)!.SetInterpolator(Motion.Settle)!.Start();
        }
        return WindowInsets.Consumed;
    }

    public override bool DispatchKeyEvent(KeyEvent? e)
    {
        if (e is not { KeyCode: Keycode.Back }) return base.DispatchKeyEvent(e);
        if (e.Action == KeyEventActions.Up && Shows != SheetShows.Question) Dismissed?.Invoke();
        return true;
    }

    // Newer versions of Android report Back this way instead.
    protected override void OnAttachedToWindow()
    {
        base.OnAttachedToWindow();
        if (OperatingSystem.IsAndroidVersionAtLeast(33)) FindOnBackInvokedDispatcher()?.RegisterOnBackInvokedCallback(0, _backer = new Backer(this));
    }

    protected override void OnDetachedFromWindow()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(33) && _backer is not null) FindOnBackInvokedDispatcher()?.UnregisterOnBackInvokedCallback(_backer);
        _backer = null;
        base.OnDetachedFromWindow();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android33.0")]
    private sealed class Backer(SheetView sheet) : Java.Lang.Object, IOnBackInvokedCallback
    {
        public void OnBackInvoked()
        {
            if (sheet.Shows != SheetShows.Question) sheet.Dismissed?.Invoke();
        }
    }

    /// <summary>Scrolls once it's taller than a share of the screen, or than there's space for.</summary>
    private sealed class CappedScroll(Context context) : ScrollView(context)
    {
        private double _share;
        public double Share
        {
            set
            {
                if (_share == value) return;
                _share = value;
                RequestLayout();
            }
        }

        protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
        {
            // Turned sideways, what's above and below it takes up much of the screen.
            var screen = Context!.Resources!.DisplayMetrics!.HeightPixels;
            var most = Math.Max(Context!.Dp(72), Math.Min(screen * _share, screen - Context!.Dp(215)));
            base.OnMeasure(widthMeasureSpec, MeasureSpec.MakeMeasureSpec((int)most, MeasureSpecMode.AtMost));
        }
    }
}
