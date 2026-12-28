using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using Android.Window;
using Cloudive.Agent;
using Cloudive.Native;

namespace Cloudive.UI;

internal enum SheetShows { Nothing, Compose, Listen, Question, Setup, Answer, Circle, Live }

/// <summary>What can be asked with a tap.</summary>
internal enum Quick { Circle, Live, Picture, Camera, Chats, Explain, Summarize, Translate, WhatIsIt, TranslateIt, CopyIt, LensIt }

/// <summary>
/// The panel that comes up from the bottom of the screen: to type or talk to Cloudive, and for it to ask something or give its answer. It
/// covers the whole screen, so that a tap beside the panel closes it. When it's there is up to <see cref="Overlay"/>.
/// </summary>
internal sealed class SheetView : FrameLayout
{
    private readonly View _shade, _handle;
    private readonly LinearLayout _column;
    private readonly Morph _panel;
    private readonly SkyIcon _icon;
    private readonly TextView _heading, _heard, _body;
    private readonly CappedScroll _bodyScroll;
    private readonly EditText _input;
    private readonly Wave _wave;
    private readonly ImageButton _mic, _send, _stop, _keyboard, _close, _expand, _shield;
    private readonly LinearLayout _buttons;
    private readonly Options _options, _partOptions;
    private readonly Tile _more, _showMe;
    private readonly Button _search;
    private readonly Shimmer _shimmer;
    private readonly Orb _orb;
    private readonly LiveBar _liveBar;
    private readonly Captions _captions;
    private readonly FrameLayout _attached;
    private readonly ImageView _picture;
    private readonly Surge _surge;
    private readonly MicrophoneBar _microphone;
    private Button? _listen;
    private string? _look;
    private bool _reading, _circling, _waiting;
    private int _under;
    private bool _busy, _showsWhere, _goesAhead, _leaving;
    private string _text = "";
    private Backer? _backer;

    public event Action<string>? Submitted;
    public event Action? Dismissed, StopClicked, SettingsClicked, NewTaskClicked, ReplyClicked, UnrestrictedClicked, MoreOpened;
    public event Action<bool>? ShowMeChanged, VoiceChanged, Answered, ReadAloudChanged;
    public event Action<Quick>? QuickClicked;
    public event Action<string>? SearchClicked;
    public event Action? PictureDropped, OrbClicked, MuteClicked;
    /// <summary>The answer was pulled up, to read it in the app.</summary>
    public event Action? Raised;
    /// <summary>A finger started to draw beside the panel. By the end of this, the screen has to be there to draw on, or it comes to nothing.</summary>
    public event Action? Drawing;

    public SheetShows Shows { get; private set; }
    public EditText Input => _input;
    public CircleView Circle { get; }

    public SheetView(Context context) : base(context)
    {
        _shade = new View(context) { ContentDescription = "Close Cloudive" };
        // Darker towards the bottom, where the panel is.
        _shade.Background = new GradientDrawable(GradientDrawable.Orientation.TopBottom, [Color.Argb(40, 6, 18, 32), Color.Argb(150, 6, 18, 32)]);
        // Not in a conversation, which somebody holding the phone would keep ending by accident.
        _shade.Click += (_, _) => { if (Shows is not (SheetShows.Question or SheetShows.Live)) Dismissed?.Invoke(); };
        _shade.Touch += (_, e) =>
        {
            e.Handled = false;
            if (e.Event is { ActionMasked: MotionEventActions.Down } down && CanDraw) _from = MotionEvent.Obtain(down);
        };
        var fill = new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent);
        AddView(_shade, fill);
        AddView(Circle = new CircleView(context) { Visibility = ViewStates.Gone }, new LayoutParams(fill));
        AddView(_surge = new Surge(context), new LayoutParams(fill));

        var column = _column = new LinearLayout(context) { Orientation = Orientation.Vertical, Clickable = true, Focusable = false };
        // Says that it can be pulled down.
        column.AddView(_handle = new View(context) { Background = context.Rounded(Resource.Color.line, 2) }, new LinearLayout.LayoutParams(context.Dp(34), context.Dp(4)) { Gravity = GravityFlags.CenterHorizontal, BottomMargin = context.Dp(8) });

        _attached = new FrameLayout(context);
        _picture = new ImageView(context) { ContentDescription = "The picture that goes with your message", ClipToOutline = true, Background = context.Rounded(Resource.Color.haze, 16), OutlineProvider = ViewOutlineProvider.Background };
        _picture.SetScaleType(ImageView.ScaleType.CenterCrop);
        _attached.AddView(_picture, new LayoutParams(context.Dp(84), context.Dp(84)));
        var drop = context.Round(Resource.Drawable.ic_close, "Take the picture away", () => PictureDropped?.Invoke());
        drop.SetPadding(context.Dp(5), context.Dp(5), context.Dp(5), context.Dp(5));
        drop.Elevation = context.Dp(2);
        _attached.AddView(drop, new LayoutParams(context.Dp(30), context.Dp(30)) { LeftMargin = context.Dp(66) });
        column.AddView(_attached, context.Wide(bottom: 6));

        _body = context.Words("", context.Reads(16));
        _bodyScroll = new CappedScroll(context) { Focusable = false };
        _bodyScroll.AddView(_body);

        var row = new LinearLayout(context) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        row.AddView(_icon = new SkyIcon(context), new LinearLayout.LayoutParams(context.Dp(42), context.Dp(42)) { RightMargin = context.Dp(10) });
        _heading = context.Words("", 17, bold: true);
        row.AddView(_heading, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        _heard = context.Words("", context.Reads(17));
        _heard.SetMaxLines(4);
        row.AddView(_heard, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));

        _input = new EditText(context) { Hint = "What should I do?", Background = null };
        _input.SetTextSize(Android.Util.ComplexUnitType.Sp, context.Reads(17));
        _input.Matching();
        _input.SetTextColor(context.Paint(Resource.Color.text));
        _input.SetHintTextColor(context.Paint(Resource.Color.text_quiet));
        _input.InputType = InputTypes.ClassText | InputTypes.TextFlagCapSentences | InputTypes.TextFlagAutoCorrect;
        // Wraps like a message, but the keyboard's action key still sends.
        _input.SetHorizontallyScrolling(false);
        // After the type, which would set it to one.
        _input.SetMaxLines(6);
        // Turned sideways, some keyboards would otherwise cover everything with a text box of their own.
        _input.ImeOptions = ImeAction.Send | (ImeAction)(int)(ImeFlags.NoExtractUi | ImeFlags.NoFullscreen);
        _input.SetPadding(0, 0, context.Dp(4), 0);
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
        row.AddView(_shield = context.Round(Resource.Drawable.ic_shield, "", () => UnrestrictedClicked?.Invoke()));
        row.AddView(_mic = context.Round(Resource.Drawable.ic_mic, "Talk instead", () => VoiceChanged?.Invoke(true)));
        row.AddView(_stop = context.Round(Resource.Drawable.ic_stop, "Stop", () => StopClicked?.Invoke(), Resource.Color.coral));
        row.AddView(_send = context.Round(Resource.Drawable.ic_send, "Send", Submit, Resource.Color.on_sky, Resource.Color.sky));
        row.AddView(_expand = context.Round(Resource.Drawable.ic_expand, "Open in the app", () => Raised?.Invoke()));
        row.AddView(_close = context.Round(Resource.Drawable.ic_close, "Close", () => Dismissed?.Invoke()));
        row.Along(_input, _heard);
        // Of more lines than fit, it shows the last ones, which are what the person is saying now.
        _heard.Gravity = GravityFlags.Bottom | GravityFlags.Start;
        column.AddView(row, context.Wide());
        column.AddView(_shimmer = new Shimmer(context) { ContentDescription = "Looking" }, context.Wide(top: 12, bottom: 4));
        column.AddView(_bodyScroll, context.Wide(top: 8));

        // At the top of the screen, away from the thumb of the hand that holds the phone.
        AddView(_orb = new Orb(context) { ContentDescription = "Tap to interrupt", Visibility = ViewStates.Gone, DefaultFocusHighlightEnabled = false }, new LayoutParams(context.Ball(), context.Ball(), GravityFlags.Top | GravityFlags.CenterHorizontal));
        _orb.Click += (_, _) => OrbClicked?.Invoke();
        _orb.Yields(0.92f);
        column.AddView(_captions = new Captions(context), context.Wide(top: 4, bottom: 8));
        column.AddView(_liveBar = new LiveBar(context, shield: true), new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { Gravity = GravityFlags.CenterHorizontal });
        _liveBar.MuteClicked += () => MuteClicked?.Invoke();
        _liveBar.ShieldClicked += () => UnrestrictedClicked?.Invoke();
        _liveBar.KeyboardClicked += () => VoiceChanged?.Invoke(false);
        column.AddView(_microphone = new MicrophoneBar(context), context.Wide(top: 12));
        _microphone.MuteClicked += () => MuteClicked?.Invoke();

        Action Does(Quick quick) => () => QuickClicked?.Invoke(quick);
        _options = new Options(context);
        _options.Add("New chat", Resource.Drawable.ic_plus, () => NewTaskClicked?.Invoke(), lit: true);
        _options.Add("Live", Resource.Drawable.ic_live, Does(Quick.Live));
        _options.Add("Circle", Resource.Drawable.ic_circle, Does(Quick.Circle)).ContentDescription = "Circle to search";
        _more = _options.Add("More", Resource.Drawable.ic_more, () =>
        {
            ShowMore(!_options.Open);
            // There isn't always space for both.
            if (_options.Open) MoreOpened?.Invoke();
        });
        _options.Add("Photo", Resource.Drawable.ic_picture, Does(Quick.Picture));
        _options.Add("Camera", Resource.Drawable.ic_camera, Does(Quick.Camera));
        _options.Add("Chats", Resource.Drawable.ic_chats, Does(Quick.Chats));
        _options.Add("Settings", Resource.Drawable.ic_gear, () => SettingsClicked?.Invoke());
        _options.Add("Explain", Resource.Drawable.ic_spark, Does(Quick.Explain)).ContentDescription = "Explain this screen";
        _options.Add("Summarize", Resource.Drawable.ic_lines, Does(Quick.Summarize)).ContentDescription = "Summarize this screen";
        _options.Add("Translate", Resource.Drawable.ic_translate, Does(Quick.Translate)).ContentDescription = "Translate this screen";
        _showMe = _options.Add("Show me", Resource.Drawable.ic_pointer, () => { ShowMeChanged?.Invoke(!_showsWhere); SetShowMe(!_showsWhere); });
        column.AddView(_options, context.Wide(top: 8));

        // About what's circled.
        _partOptions = new Options(context);
        _partOptions.Add("What is it?", Resource.Drawable.ic_spark, Does(Quick.WhatIsIt));
        _partOptions.Add("Lens", Resource.Drawable.ic_search, Does(Quick.LensIt)).ContentDescription = "Google Lens";
        _partOptions.Add("Translate", Resource.Drawable.ic_translate, Does(Quick.TranslateIt));
        _partOptions.Add("Copy text", Resource.Drawable.ic_copy, Does(Quick.CopyIt));
        column.AddView(_partOptions, context.Wide(top: 8));

        column.AddView(_search = context.Push("", () => { if (_look is { } look) SearchClicked?.Invoke(look); }), context.Wide(top: 12));
        _search.Ellipsize = TextUtils.TruncateAt.End;
        _search.SetSingleLine(true);
        Picture(_search, Resource.Drawable.ic_search);

        _buttons = new LinearLayout(context) { Orientation = Orientation.Horizontal };
        column.AddView(_buttons, context.Wide(top: 14));

        _panel = new Morph(context, column, context.Corner(Look.PanelCorner), fromBottom: true, full: true);
        AddView(_panel, new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom | GravityFlags.CenterHorizontal));
        _panel.Pulled = down =>
        {
            // A question isn't to be got rid of by accident, so it only gives a little.
            _panel.Put(Moves.Y, Shows == SheetShows.Question ? 12 * MathF.Log(1 + Math.Max(0, down) / 12) : down > 0 ? down : Rising ? down * 0.6f : -14 * MathF.Log(1 - down / 14));
            _shade.Alpha = Math.Clamp(1 - down / Math.Max(1, _panel.Height), 0.15f, 1);
        };
        _panel.Rises = () => Rising;
        _panel.LetGo = speed =>
        {
            if (Rising && (_panel.TranslationY < -Context!.Dp(48) && speed < 300 || speed < -1100))
            {
                Raised?.Invoke();
                return;
            }
            if (Shows != SheetShows.Question && (_panel.TranslationY > _panel.Height * 0.33f && speed > -300 || speed > 1400))
            {
                _thrown = speed;
                Dismissed?.Invoke();
                _thrown = 0;
                if (_leaving) return;
            }
            _panel.Go(Moves.Y, 0, 420, 0.72f, speed: speed);
            _shade.Go(Moves.Alpha, 1);
        };
        _panel.LayoutChange += (_, _) => Circle.SetPanelTop(_panel.Top + _panel.Room);
        ShowMore(false);
        SetUnrestricted(false);
    }

    private float _thrown;

    private void Picture(Button button, int icon)
    {
        var picture = Context!.GetDrawable(icon)!.Mutate();
        picture.SetTint(Context!.Paint(Resource.Color.sky));
        picture.SetBounds(0, 0, Context!.Dp(19), Context!.Dp(19));
        button.SetCompoundDrawablesRelative(picture, null, null, null);
        button.CompoundDrawablePadding = Context!.Dp(7);
    }

    private void ShowMore(bool on)
    {
        _options.SetOpen(on);
        _more.Show(on ? "Less" : "More", on ? Resource.Drawable.ic_close : Resource.Drawable.ic_more, lit: false);
    }

    /// <summary>Whether it goes ahead without asking first. What's written in the panel only changes with the next <see cref="Show"/>.</summary>
    public void SetUnrestricted(bool on)
    {
        _goesAhead = on;
        _shield.Guards(!on, Resource.Color.surface);
        _liveBar.SetUnrestricted(on);
        ShowButtons();
    }

    public void SetShowMe(bool on)
    {
        _showsWhere = on;
        _showMe.Show("Show me", Resource.Drawable.ic_pointer, lit: on);
        _showMe.ContentDescription = on ? "Show me where to tap, on" : "Show me where to tap, off";
    }

    // ----- what's in it

    /// <param name="text">The last answer, the question, or what's needed to get started.</param>
    /// <param name="look">What there is to look up on the web, if anything.</param>
    public void Show(SheetShows shows, string text, bool busy, string? look = null)
    {
        var from = Shows;
        var (waited, circled) = (_waiting, _circling);
        (Shows, _busy, _look) = (shows, busy, look);
        _circling = Circle.Visibility == ViewStates.Visible;
        // About what was circled, the panel stays to show that it's looking.
        _waiting = busy && shows == SheetShows.Circle;
        _shade.Show(!_circling);
        if (shows == SheetShows.Nothing) return;
        var (composing, listening, asking, setup, answering) = (shows == SheetShows.Compose, shows == SheetShows.Listen, shows == SheetShows.Question, shows == SheetShows.Setup, shows == SheetShows.Answer);
        _shade.ImportantForAccessibility = asking ? ImportantForAccessibility.No : ImportantForAccessibility.Yes;
        // Screen readers say this when it appears.
        _panel.AccessibilityPaneTitle = asking ? "Cloudive asks if this is OK" : listening ? "Cloudive is listening" : answering ? "Cloudive's answer" : "Cloudive";
        var (circling, living) = (shows == SheetShows.Circle, shows == SheetShows.Live);
        var picked = circling && Circle.Part is not null;
        _heading.Show(asking || setup || answering || _waiting || circling && !picked);
        _heading.Text = asking ? "Is this OK?" : answering ? "Answer" : _waiting ? "Taking a look…" : circling ? "Circle or tap anything" : "Welcome to Cloudive";
        ((View)_icon.Parent!).Show(!living);
        _liveBar.Show(living);
        ShapeLive();
        _orb.SetThere(living);
        _shimmer.Show(_waiting);
        _attached.Show(composing && _picture.Drawable is not null);
        _heard.Show(listening);
        if (listening && from != shows) SetHeard("");
        _input.Show(composing || picked && !_waiting);
        _input.Hint = picked ? "Ask about this" : _picture.Drawable is not null ? "Ask about this picture" : _goesAhead ? "Tell me, and I won't ask first" : CanDraw ? "Ask, or circle anything" : "What should I do?";
        _wave.Show(listening);
        _microphone.Show(listening);
        _keyboard.Show(listening);
        _close.Show(listening || answering || circling);
        _expand.Show(Rising);
        _body.SetTextColor(Context!.Paint(composing ? Resource.Color.text_quiet : Resource.Color.text));
        _bodyScroll.Show(text.Length > 0 && !listening && !living && !_waiting);
        // An answer gets most of the screen. Otherwise there has to be space for the keyboard.
        _bodyScroll.Share = answering ? (_circling ? 0.42 : 0.62) : 0.34;
        if (_text != text || from != shows)
        {
            _text = text;
            // Only answers are written with marks. A question is about what's on the screen, which has to be shown as it is.
            if (composing || answering) _body.TextFormatted = Context!.Written(text);
            else _body.Text = text;
            // Not if it's only being shown again, because it may be being read.
            _bodyScroll.ScrollTo(0, 0);
            if (answering) _body.Reveal();
        }
        _options.Show(composing && !busy);
        _partOptions.Show(picked && !_waiting);
        _search.Show(answering && look is not null);
        _search.Text = $"Search for {look}";
        _panel.SetLight(listening || living || _waiting);
        _panel.SetEdge(asking ? Resource.Color.sun_deep : _goesAhead ? Resource.Color.coral : listening ? Resource.Color.sky_bright : Resource.Color.line, asking || listening || _goesAhead ? 2 : 1);
        _icon.Show(asking ? Weather.Sunny : _waiting ? Weather.Windy : Weather.Calm);

        // Building them again would cut short a press.
        if (from == shows && waited == _waiting && circled == _circling && _buttons.ChildCount > 0)
        {
            ShowButtons();
            return;
        }
        _buttons.RemoveAllViews();
        _listen = null;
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
            _listen = Choice(_reading ? "Quiet" : "Listen", () => ReadAloudChanged?.Invoke(!_reading));
            Choice("Reply", () => ReplyClicked?.Invoke(), primary: true);
        }
        _buttons.Show(asking || setup || answering);
        ShowButtons();
        if (from == shows && waited == _waiting) return;
        foreach (var (part, i) in new View[] { _shimmer, _bodyScroll, _captions, _liveBar, _microphone, _options, _partOptions, _search, _buttons }.Where(v => v.Visibility == ViewStates.Visible).Select((v, i) => (v, i))) part.Arrive(50 + 45 * i);
    }

    /// <summary>What goes along with the next message, or null for nothing.</summary>
    public void SetPicture(Bitmap? picture)
    {
        _picture.SetImageBitmap(picture);
        if (picture is null) _picture.SetImageDrawable(null);
        else _attached.Arrive();
    }

    /// <summary>Whether the answer is being read out loud.</summary>
    public void SetReading(bool on)
    {
        _reading = on;
        if (_listen is not null) _listen.Text = on ? "Quiet" : "Listen";
    }

    /// <param name="words">What there is to read.</param>
    /// <param name="aloud">Whether that's being said right now, as <see cref="Follow"/> tells.</param>
    /// <param name="doing">What it's busy with, if it is.</param>
    /// <param name="on">Whether it can hear anything now.</param>
    /// <param name="muted">Whether that's because the person muted it.</param>
    /// <param name="heard">Whether the words are the person's own.</param>
    public void SetLive(string words, bool aloud, string? doing, bool on, bool muted, bool heard)
    {
        _liveBar.Show(on, muted);
        _liveBar.SetDoing(doing);
        _captions.Show(words, aloud, heard);
        ShapeLive();
    }

    /// <summary>The voice has got this far into what it's saying.</summary>
    public void Follow(int end) => _captions.Follow(end);

    /// <summary>In Live, the panel is only a pill around its two buttons, unless there's something to read.</summary>
    private void ShapeLive()
    {
        var reads = Shows == SheetShows.Live && _captions.Any;
        var pill = Shows == SheetShows.Live && !reads;
        _captions.Show(reads);
        _handle.Show(!pill);
        _panel.SetFull(!pill);
        int side = Context!.Dp(pill ? 5 : 16), top = Context!.Dp(pill ? 3 : 8), under = Context!.Dp(pill ? 3 : reads ? 6 : 16);
        _column.SetPadding(side, top, side, under);
    }

    /// <summary>Has the light show whose turn it is, which screen readers are told in words.</summary>
    /// <param name="does">What a tap on it does now.</param>
    /// <param name="dim">Whether nobody is listening.</param>
    public void SetLight(string state, string does, bool thinking, bool dim)
    {
        (_orb.StateDescription, _orb.ContentDescription) = (state, does);
        _orb.SetThinking(thinking);
        _orb.SetDim(dim);
    }

    /// <param name="on">Whether it can hear anything now.</param>
    /// <param name="muted">Whether that's because the person muted it.</param>
    public void SetMicrophone(bool on, bool muted, string title, string note = "")
    {
        _microphone.Show(on, muted, title, note);
        _wave.Show(on && Shows == SheetShows.Listen);
        if (!on) _microphone.SetLevel(0);
    }

    private Button Choice(string label, Action clicked, bool primary = false)
    {
        var button = Context!.Push(label, clicked, primary);
        _buttons.AddView(button, new LinearLayout.LayoutParams(0, Context!.Dp(50), 1) { LeftMargin = _buttons.ChildCount > 0 ? Context!.Dp(10) : 0 });
        return button;
    }

    private void ShowButtons()
    {
        var composing = _input.Visibility == ViewStates.Visible;
        var typed = _input.Text?.Trim().Length > 0;
        _mic.Show(Shows == SheetShows.Compose && !typed);
        _stop.Show(composing && _busy && !typed);
        // During a task it can only be turned off.
        _shield.Show(Shows == SheetShows.Compose && (!_busy || _goesAhead));
        var wasThere = _send.Visibility == ViewStates.Visible;
        _send.Show(composing && typed);
        if (!composing || !typed || wasThere) return;
        _send.Put(Moves.Scale, 0.4f);
        _send.Go(Moves.Scale, 1, 480, 0.55f);
    }

    private void Submit()
    {
        var text = _input.Text?.Trim() ?? "";
        if (text.Length == 0) return;
        _input.Text = "";
        Submitted?.Invoke(text);
    }

    /// <summary>What the person is saying, as far as it's been made out.</summary>
    public void SetHeard(string text, string otherwise = "I'm listening")
    {
        _heard.Text = text.Length > 0 ? text : otherwise;
        _heard.SetTextColor(Context!.Paint(text.Length > 0 ? Resource.Color.text : Resource.Color.text_quiet));
    }

    public void SetSpeaking(bool on)
    {
        if (Shows == SheetShows.Listen) _icon.Show(on ? Weather.Windy : Weather.Calm);
    }

    /// <param name="heard">Whether it's what the microphone hears, rather than Cloudive talking.</param>
    public void SetLevel(double level, bool heard)
    {
        _wave.SetLevel(level);
        if (heard) _microphone.SetLevel(level);
        if (heard) _liveBar.SetLevel(level);
        _icon.SetLevel(Shows == SheetShows.Listen ? level : 0);
        if (heard) _orb.Hear(level);
        else _orb.SetLevel(level);
    }

    // ----- drawing beside it

    private MotionEvent? _from;
    private bool _drawing;

    /// <summary>Whether what's beside the panel can be circled right away. While the agent works, the screen is its own.</summary>
    private bool CanDraw => Shows is SheetShows.Compose or SheetShows.Listen && !_busy;

    /// <summary>A tap beside the panel closes it, but going on from there draws. The rest of that touch belongs to the screen that's drawn on, which only appears now.</summary>
    public override bool DispatchTouchEvent(MotionEvent? e)
    {
        if (e is null) return false;
        if (e.ActionMasked == MotionEventActions.Down) (_from, _drawing) = (null, false);
        if (_drawing)
        {
            Circle.OnTouchEvent(e);
            return true;
        }
        if (_from is { } from)
        {
            if (e.ActionMasked != MotionEventActions.Move) _from = null;
            else if (Math.Max(Math.Abs(e.GetX() - from.GetX()), Math.Abs(e.GetY() - from.GetY())) > Context!.Dp(CircleView.Drawn))
            {
                (_from, _drawing) = (null, true);
                // Or it would count as a tap in the end.
                var over = MotionEvent.Obtain(e)!;
                over.Action = MotionEventActions.Cancel;
                base.DispatchTouchEvent(over);
                over.Recycle();
                if (CanDraw) Drawing?.Invoke();
                Circle.OnTouchEvent(from);
                Circle.OnTouchEvent(e);
                return true;
            }
        }
        return base.DispatchTouchEvent(e);
    }

    // ----- growing into the app

    private bool _growing;

    /// <summary>Whether there's an answer in it that could be opened in the app.</summary>
    private bool Rising => Shows == SheetShows.Answer && !_growing;

    /// <summary>Takes up the whole screen, for the app to appear in its place.</summary>
    public void Grow()
    {
        _growing = true;
        _expand.Show(false);
        _search.Show(false);
        _buttons.Show(false);
        _bodyScroll.Fill = _panel.TopFirst = true;
        _panel.Go(Moves.Y, 0, 260, 1);
        this.Buzz(FeedbackConstants.ContextClick);
    }

    // ----- coming and going

    public void Arrive()
    {
        if (_leaving) RequestApplyInsets();
        (_leaving, _growing, _bodyScroll.Fill, _panel.TopFirst) = (false, false, false, false);
        Circle.Alpha = 1;
        _panel.Forget();
        ShowMore(false);
        _shade.Put(Moves.Alpha, 0);
        _shade.Go(Moves.Alpha, 1, 170, 1);
        // It can still be there if the panel went at once, as when the phone is locked.
        if (!_orb.There)
        {
            _orb.Halt();
            _orb.Show(false);
        }
        _panel.Put(Moves.Y, Context!.Dp(170));
        _panel.Put(Moves.Alpha, 0);
        _panel.Put(Moves.Scale, 0.92f);
        _panel.Go(Moves.Y, 0, 300, 0.76f);
        _panel.Go(Moves.Alpha, 1, 500, 1);
        _panel.Go(Moves.Scale, 1, 300, 0.74f);
        if (!_circling) _surge.Rise();
        this.Buzz(FeedbackConstants.ContextClick);
    }

    public void Leave(Action done)
    {
        _leaving = true;
        _surge.Fall();
        _orb.SetThere(false);
        if (_growing)
        {
            // The app is behind it by now, and looks much the same.
            Circle.Go(Moves.Alpha, 0, 500, 1);
            _shade.Go(Moves.Alpha, 0, 500, 1);
            _panel.Go(Moves.Alpha, 0, 420, 1, done: done);
            return;
        }
        Circle.Fade();
        _shade.Go(Moves.Alpha, 0, 700, 1);
        _panel.Go(Moves.Scale, 0.95f, 600, 1);
        _panel.Go(Moves.Alpha, 0, _thrown > 0 ? 350 : 800, 1);
        // Thrown, it carries on at that speed.
        _panel.Go(Moves.Y, Math.Max(_panel.TranslationY, 0) + Context!.Dp(_thrown > 0 ? 260 : 90), 420, 1, speed: _thrown > 0 ? _thrown : null, done: done);
    }

    /// <summary>Keeps the panel above the on-screen keyboard and the navigation bar.</summary>
    public override WindowInsets? OnApplyWindowInsets(WindowInsets? insets)
    {
        // The keyboard is leaving too, and following it down would call the panel back.
        if (insets is null || _leaving) return insets;
        var kept = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout() | WindowInsets.Type.Ime());
        var wide = Math.Max(0, (Resources!.DisplayMetrics!.WidthPixels - kept.Left - kept.Right - Context!.Dp(520)) / 2);
        var place = (LayoutParams)_panel.LayoutParameters!;
        // Only the panel makes room for them. The rest has to fit the screen exactly.
        (place.LeftMargin, place.TopMargin, place.RightMargin, place.BottomMargin) = (kept.Left + wide, kept.Top, kept.Right + wide, kept.Bottom);
        _panel.LayoutParameters = place;
        var above = (LayoutParams)_orb.LayoutParameters!;
        above.TopMargin = kept.Top + Context!.Dp(8);
        above.Width = above.Height = Context!.Ball();
        _orb.LayoutParameters = above;
        var moved = kept.Bottom - _under;
        _under = kept.Bottom;
        // It rides up and down with the keyboard, rather than being somewhere else all of a sudden.
        if (moved != 0 && IsLaidOut && Motion.On)
        {
            _panel.TranslationY += moved;
            _panel.Go(Moves.Y, 0, 360, 0.9f);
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
        private bool _fill;
        /// <summary>Whether it takes all the space there is.</summary>
        public bool Fill
        {
            get => _fill;
            set
            {
                if (_fill == value) return;
                _fill = value;
                RequestLayout();
            }
        }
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
            if (_fill)
            {
                base.OnMeasure(widthMeasureSpec, MeasureSpec.MakeMeasureSpec(MeasureSpec.GetSize(heightMeasureSpec), MeasureSpecMode.Exactly));
                return;
            }
            // Turned sideways, what's above and below it takes up much of the screen.
            var screen = Context!.Resources!.DisplayMetrics!.HeightPixels;
            var most = Math.Max(Context!.Dp(72), Math.Min(screen * _share, screen - Context!.Dp(215)));
            base.OnMeasure(widthMeasureSpec, MeasureSpec.MakeMeasureSpec((int)most, MeasureSpecMode.AtMost));
        }
    }
}
