using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using Android.Window;
using Cloudive.Agent;
using Cloudive.Phone;
using Cloudive.UI;

namespace Cloudive;

/// <summary>
/// The app itself: the whole of a chat, a place to go on with it, and the ones from the last 30 days. An answer in the
/// panel grows into this.
/// </summary>
[Activity(Name = "app.cloudive.android.ChatActivity", Label = "Cloudive", Exported = false, LaunchMode = LaunchMode.SingleTask, WindowSoftInputMode = SoftInput.AdjustResize | SoftInput.StateAlwaysHidden,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.KeyboardHidden)]
public sealed class ChatActivity : DressedActivity
{
    /// <summary>Whether the person is looking at it.</summary>
    internal static bool Visible { get; private set; }

    /// <summary>Asks for a new chat to write in.</summary>
    internal const string Fresh = "fresh";

    private LinearLayout _page = null!, _said = null!, _composer = null!, _list = null!, _hello = null!, _working = null!, _attached = null!;
    private ScrollView _scroll = null!;
    private TextView _title = null!, _status = null!;
    private EditText _input = null!, _search = null!;
    private ImageButton _send = null!, _live = null!, _stop = null!, _clear = null!, _shield = null!;
    private ImageView _picture = null!;
    private SkyIcon _icon = null!;
    private View _scrim = null!, _drawer = null!, _drawerTop = null!;
    private Chat? _shown;
    private int _count;
    private DateTime _day;
    private bool _open, _atEnd = true;
    private Turn? _aloud;
    private readonly List<(Turn Turn, ImageButton Button)> _listens = [];
    private readonly List<(Turn Turn, View Part)> _parts = [];
    private Backer? _backer;
    /// <summary>The one it's told what's going on by, which can come and go while this is open.</summary>
    private CloudiveService? _follows;

    private static CloudiveService? Service => CloudiveService.Current;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Window!.SetBackgroundDrawable(new Android.Graphics.Drawables.ColorDrawable(this.Paint(Resource.Color.surface)));

        var page = _page = new LinearLayout(this) { Orientation = Orientation.Vertical };
        page.SetBackgroundColor(this.Paint(Resource.Color.surface));

        var top = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        top.SetGravity(GravityFlags.CenterVertical);
        top.SetPadding(this.Dp(5), this.Dp(3), this.Dp(5), this.Dp(3));
        top.AddView(this.Round(Resource.Drawable.ic_menu, "Your chats", () => SetDrawer(true)).Roomy());
        _title = this.Words("Cloudive", 18, bold: true);
        _title.SetSingleLine(true);
        _title.Ellipsize = TextUtils.TruncateAt.End;
        _title.Gravity = GravityFlags.CenterVertical;
        _title.SetMinHeight(this.Dp(48));
        _title.SetPadding(this.Dp(8), 0, this.Dp(8), 0);
        _title.CompoundDrawablePadding = this.Dp(4);
        _title.CompoundDrawableTintList = Android.Content.Res.ColorStateList.ValueOf(this.Paint(Resource.Color.text_quiet));
        _title.Background = this.Pressable(this.Rounded(Resource.Color.surface, 16), 16);
        _title.Click += (_, _) => ShowMenu(_title, Chats.Current);
        // Only as wide as what it's called, so that the arrow is next to that.
        var titled = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        titled.AddView(_title);
        top.AddView(titled, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        top.AddView(this.Round(Resource.Drawable.ic_plus, "New chat", () => StartOver(null)).Roomy());
        top.AddView(this.Round(Resource.Drawable.ic_gear, "Settings", OpenSettings).Roomy());
        page.AddView(top, this.Wide());
        page.AddView(new UpdateLine(this));

        _said = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _said.SetPadding(this.Dp(18), this.Dp(6), this.Dp(18), this.Dp(20));
        _said.AddView(_hello = Hello(), this.Wide(top: 90));
        _working = new LinearLayout(this) { Orientation = Orientation.Vertical };
        var doing = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        doing.SetGravity(GravityFlags.CenterVertical);
        doing.AddView(_icon = new SkyIcon(this), new LinearLayout.LayoutParams(this.Dp(34), this.Dp(34)) { MarginEnd = this.Dp(8) });
        doing.AddView(_status = this.Words("", 14, Resource.Color.text_quiet, bold: true));
        _status.AccessibilityLiveRegion = AccessibilityLiveRegion.Polite;
        _working.AddView(doing);
        _working.AddView(new Shimmer(this), this.Wide(top: 10));
        _said.AddView(_working, this.Wide(top: 18));
        _scroll = new ScrollView(this) { FillViewport = true };
        _scroll.AddView(_said);
        _scroll.ScrollChange += (_, _) => _atEnd = _said.Height - _scroll.Height - _scroll.ScrollY < this.Dp(40);
        // The keyboard takes away the space from below, which is where the latest is.
        _scroll.LayoutChange += (_, e) => { if (_atEnd && e.Bottom - e.Top != e.OldBottom - e.OldTop) ToEnd(smooth: false); };
        page.AddView(_scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1));
        page.AddView(_composer = Composer(), new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { LeftMargin = this.Dp(12), RightMargin = this.Dp(12), BottomMargin = this.Dp(10) });

        var whole = new FrameLayout(this);
        var fill = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent);
        whole.AddView(page, fill);
        _scrim = new View(this) { Alpha = 0, Visibility = ViewStates.Gone, ContentDescription = "Close the list" };
        _scrim.SetBackgroundColor(Color.Argb(120, 6, 18, 32));
        _scrim.Click += (_, _) => SetDrawer(false);
        whole.AddView(_scrim, new FrameLayout.LayoutParams(fill));
        whole.AddView(_drawer = Drawer(), new FrameLayout.LayoutParams(DrawerWidth, ViewGroup.LayoutParams.MatchParent));
        if (!OperatingSystem.IsAndroidVersionAtLeast(35)) Window!.SetDecorFitsSystemWindows(false);
        whole.SetOnApplyWindowInsetsListener(new Insetter(page, _drawer));
        SetContentView(whole);

        _input.Text = savedInstanceState?.GetString("draft") ?? "";
        // Android may have ended all of Cloudive in the meantime, and then the chat that was open has to be looked up again.
        if (Chats.Current.Turns.Count == 0 && savedInstanceState?.GetString("chat") is { } was && Chats.All().Find(c => c.Id == was) is { } chat)
        {
            Chats.Open(chat);
            Service?.OnOtherChat();
        }
        Chats.Changed += Render;
        Render();
        if (savedInstanceState is null) StartIfAsked(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        StartIfAsked(intent);
    }

    private void StartIfAsked(Intent? intent)
    {
        if (intent?.GetBooleanExtra(Fresh, false) != true) return;
        intent.RemoveExtra(Fresh);
        SetDrawer(false);
        // One that nothing has been said in will do.
        if (Chats.Current.Turns.Count > 0) StartOver(null);
        _input.RequestFocus();
        OpenKeyboard();
    }

    /// <summary>The window has to have come to the front first, which takes a moment.</summary>
    private void OpenKeyboard(int tries = 0) => _input.PostDelayed(() =>
    {
        if (IsDestroyed || _open || tries > 12) return;
        if (!_input.HasWindowFocus || !((InputMethodManager)GetSystemService(InputMethodService)!).ShowSoftInput(_input, ShowFlags.Implicit)) OpenKeyboard(tries + 1);
    }, 150);

    private int DrawerWidth => Math.Min(this.Dp(330), (int)(Resources!.DisplayMetrics!.WidthPixels * 0.86));

    public override void OnConfigurationChanged(Android.Content.Res.Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        // Folded up, there may be less space than there was.
        _drawer.LayoutParameters!.Width = DrawerWidth;
        _drawer.RequestLayout();
    }

    protected override void OnSaveInstanceState(Bundle outState)
    {
        base.OnSaveInstanceState(outState);
        outState.PutString("draft", _input.Text);
        outState.PutString("chat", Chats.Current.Id);
    }

    protected override void OnDestroy()
    {
        Chats.Changed -= Render;
        base.OnDestroy();
    }

    protected override void OnResume()
    {
        base.OnResume();
        if (Restyle()) return;
        Visible = true;
        Follow();
        Chats.Tidy(again: false);
        ShowProgress();
        ToEnd(smooth: false);
        // Once it's drawn, whatever grew into it can go.
        _said.Post(() => Service?.OnChatDrawn());
    }

    protected override void OnPause()
    {
        Visible = false;
        if (_follows is { } service)
        {
            _follows = null;
            service.Progress -= ShowProgress;
            if (service == Service) service.OnChat(false);
        }
        base.OnPause();
    }

    /// <summary>Android can still be starting the service when this opens, such as after an update.</summary>
    private void Follow(int tries = 0)
    {
        if (!Visible || _follows is not null) return;
        if (Service is not { } service)
        {
            if (tries < 30) _said.PostDelayed(() => Follow(tries + 1), 300);
            return;
        }
        _follows = service;
        service.Progress += ShowProgress;
        service.OnChat(true);
        ShowProgress();
    }

    private void OpenSettings() => StartActivity(new Intent(this, typeof(SettingsActivity)));

    // ----- what was said

    private LinearLayout Hello()
    {
        var hello = new LinearLayout(this) { Orientation = Orientation.Vertical };
        hello.SetGravity(GravityFlags.CenterHorizontal);
        hello.AddView(new SkyIcon(this), new LinearLayout.LayoutParams(this.Dp(110), this.Dp(110)));
        var words = this.Words("What can I do for you?", 24, bold: true);
        words.Gravity = GravityFlags.CenterHorizontal;
        hello.AddView(words, this.Wide(top: 8));
        var note = this.Words("Ask something, or say what to do on your phone.", 15, Resource.Color.text_quiet);
        note.Gravity = GravityFlags.CenterHorizontal;
        hello.AddView(note, this.Wide(top: 6));
        return hello;
    }

    private void Render()
    {
        var chat = Chats.Current;
        var fresh = _shown != chat || _count > chat.Turns.Count;
        if (fresh)
        {
            (_shown, _count, _day) = (chat, 0, default);
            _listens.Clear();
            _parts.Clear();
            // Everything but the greeting at the top and what it's doing at the bottom.
            while (_said.ChildCount > 2) _said.RemoveViewAt(1);
        }
        _hello.Show(chat.Turns.Count == 0);
        var title = chat.Title;
        _title.Text = title.Length > 0 ? title : "Cloudive";
        // There's nothing to do with one that hasn't begun.
        _title.Clickable = _title.Focusable = title.Length > 0;
        _title.ContentDescription = title.Length > 0 ? $"{title}. Options for this chat" : null;
        _title.SetCompoundDrawablesRelativeWithIntrinsicBounds(0, 0, title.Length > 0 ? Resource.Drawable.ic_down : 0, 0);
        View? answer = null;
        for (; _count < chat.Turns.Count; _count++)
        {
            var turn = chat.Turns[_count];
            if (turn.At.LocalDateTime.Date is var day && day != _day)
            {
                _day = day;
                var when = this.Words(day == DateTime.Today ? "Today" : day == DateTime.Today.AddDays(-1) ? "Yesterday" : Android.Text.Format.DateUtils.FormatDateTime(this, turn.At.ToUnixTimeMilliseconds(), Android.Text.Format.FormatStyleFlags.ShowDate)!, 13, Resource.Color.text_quiet, bold: true);
                when.Gravity = GravityFlags.CenterHorizontal;
                _said.AddView(when, _said.ChildCount - 1, this.Wide(top: 14, bottom: 2));
            }
            var said = Said(turn, reveal: !fresh);
            _said.AddView(said, _said.ChildCount - 1);
            _parts.Add((turn, said));
            answer = turn.From == From.Person ? null : said;
            if (fresh) continue;
            said.Arrive();
#pragma warning disable CA1422 // Nothing else has a screen reader say something that was only just added.
            if (answer is not null && Visible) said.AnnounceForAccessibility(AnswerText.Plain(turn.Text));
#pragma warning restore CA1422
        }
        ShowProgress();
        // One that's longer than the screen is read from its beginning.
        ToEnd(smooth: !fresh, from: fresh ? null : answer);
        if (_open) FillList();
    }

    private View Said(Turn turn, bool reveal)
    {
        var part = new LinearLayout(this) { Orientation = Orientation.Vertical, LayoutParameters = this.Wide(top: 16) };
        if (turn.From == From.Person)
        {
            part.SetGravity(GravityFlags.End);
            if (turn.Picture is { } data && BitmapFactory.DecodeByteArray(data, 0, data.Length) is { } picture)
            {
                var shown = new ImageView(this) { ContentDescription = "The picture that went with it", ClipToOutline = true, Background = this.Rounded(Resource.Color.haze, 26), OutlineProvider = ViewOutlineProvider.Background };
                shown.SetAdjustViewBounds(true);
                shown.SetMaxWidth(this.Dp(220));
                shown.SetMaxHeight(this.Dp(220));
                shown.SetImageBitmap(picture);
                part.AddView(shown, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = this.Dp(6) });
            }
            var bubble = this.Words(turn.Text, this.Reads(16));
            bubble.Background = this.Rounded(Resource.Color.haze, 28);
            bubble.SetPadding(this.Dp(18), this.Dp(11), this.Dp(18), this.Dp(12));
            bubble.SetMaxWidth((int)(Resources!.DisplayMetrics!.WidthPixels * 0.78));
            bubble.SetTextIsSelectable(true);
            part.AddView(bubble, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent));
            return part;
        }
        var words = this.Words("", this.Reads(16), turn.From == From.Trouble ? Resource.Color.coral : 0);
        if (turn.From == From.Trouble) words.Text = turn.Text;
        else words.TextFormatted = this.Written(turn.Text);
        words.SetTextIsSelectable(true);
        part.AddView(words, this.Wide());
        if (turn.From == From.Trouble) return part;
        if (reveal) words.Reveal();

        var actions = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        actions.SetGravity(GravityFlags.CenterVertical);
        actions.AddView(this.Round(Resource.Drawable.ic_copy, "Copy", () => Copy(AnswerText.Plain(turn.Text)), Resource.Color.text_quiet));
        var listen = this.Round(Resource.Drawable.ic_volume, "Listen", () => { }, Resource.Color.text_quiet);
        listen.Click += (_, _) =>
        {
            if (Service is null)
            {
                OpenSettings();
                return;
            }
            var stop = _aloud == turn;
            Service?.ReadAloud(stop ? null : Speaker.Words(turn.Text));
            _aloud = stop || Service is null ? null : turn;
            ShowProgress();
        };
        _listens.Add((turn, listen));
        actions.AddView(listen);
        if (turn.Look is { } look)
            actions.AddView(this.Round(Resource.Drawable.ic_search, $"Search for {look}", () =>
            {
                try { StartActivity(new Intent(Intent.ActionView, Android.Net.Uri.Parse("https://www.google.com/search?q=" + Uri.EscapeDataString(look)))); }
                catch (ActivityNotFoundException) { }
            }, Resource.Color.text_quiet));
        part.AddView(actions, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { TopMargin = this.Dp(2), MarginStart = -this.Dp(12) });
        // Close together as they are, they can each have some of the space around them.
        for (var i = 0; i < actions.ChildCount; i++) ((ImageButton)actions.GetChildAt(i)!).Roomy();
        return part;
    }

    // Not in the same go as what was added, which has no height yet.
    /// <param name="from">What has to stay in view, if not everything fits.</param>
    private void ToEnd(bool smooth, View? from = null) => _scroll.PostDelayed(() =>
    {
        var end = Math.Max(0, _said.Height - _scroll.Height);
        var to = from is null ? end : Math.Clamp(from.Top - this.Dp(8), 0, end);
        _atEnd = to == end;
        if (smooth && Motion.On) _scroll.SmoothScrollTo(0, to);
        else _scroll.ScrollTo(0, to);
    }, smooth ? 60 : 0);

    /// <summary>What it's doing, what it's reading out loud, and which picture is waiting.</summary>
    private void ShowProgress()
    {
        var working = Service?.Working == true;
        var began = working && _working.Visibility != ViewStates.Visible;
        _working.Show(working);
        _status.Text = Service?.Doing ?? "";
        _icon.Show(working ? Weather.Windy : Weather.Calm);
        if (began)
        {
            _working.Arrive();
            ToEnd(smooth: true);
        }
        if (Service?.Reading != true) _aloud = null;
        foreach (var (turn, button) in _listens)
        {
            button.SetImageResource(_aloud == turn ? Resource.Drawable.ic_stop : Resource.Drawable.ic_volume);
            button.ContentDescription = _aloud == turn ? "Stop reading" : "Listen";
        }
        _shield.Guards(Service?.Unrestricted != true, Resource.Color.haze, inset: 3);
        var picture = Service?.Picture;
        _attached.Show(picture is not null);
        _picture.SetImageBitmap(picture);
        _input.Hint = picture is not null ? "Ask about this picture" : Service?.Unrestricted == true ? "Tell me, and I won't ask first" : "Ask or tell Cloudive";
        ShowButtons();
    }

    // ----- saying something

    private LinearLayout Composer()
    {
        var composer = new LinearLayout(this) { Orientation = Orientation.Vertical, Background = this.Rounded(Resource.Color.haze, 32, Resource.Color.line) };
        composer.SetPadding(this.Dp(3), this.Dp(2), this.Dp(3), this.Dp(2));
        _attached = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        _picture = new ImageView(this) { ContentDescription = "The picture that goes with your message", ClipToOutline = true, Background = this.Rounded(Resource.Color.surface, 16), OutlineProvider = ViewOutlineProvider.Background };
        _picture.SetScaleType(ImageView.ScaleType.CenterCrop);
        _attached.AddView(_picture, new LinearLayout.LayoutParams(this.Dp(72), this.Dp(72)) { MarginStart = this.Dp(11), TopMargin = this.Dp(9), BottomMargin = this.Dp(4) });
        _attached.AddView(this.Round(Resource.Drawable.ic_close, "Take the picture away", () => Service?.DropPicture(), back: Resource.Color.haze).Roomy());
        composer.AddView(_attached, this.Wide());

        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.Bottom);
        var add = this.Round(Resource.Drawable.ic_plus, "Add a picture", () => { }, back: Resource.Color.haze).Roomy();
        add.Click += (_, _) =>
        {
            var menu = new PopupMenu(this, add);
            menu.Menu!.Add(0, 1, 0, "Photo");
            menu.Menu!.Add(0, 2, 1, "Camera");
            menu.MenuItemClick += (_, e) =>
            {
                if (Service is { } service) service.FetchPicture(camera: e.Item!.ItemId == 2, forChat: true);
                else OpenSettings();
            };
            menu.Show();
        };
        row.AddView(add);
        _input = new EditText(this) { Background = null };
        _input.SetTextSize(Android.Util.ComplexUnitType.Sp, this.Reads(16));
        _input.Matching();
        _input.SetTextColor(this.Paint(Resource.Color.text));
        _input.SetHintTextColor(this.Paint(Resource.Color.text_quiet));
        _input.InputType = InputTypes.ClassText | InputTypes.TextFlagCapSentences | InputTypes.TextFlagAutoCorrect | InputTypes.TextFlagMultiLine;
        _input.SetMaxLines(6);
        _input.SetMinHeight(this.Dp(48));
        _input.Gravity = GravityFlags.CenterVertical;
        _input.SetPadding(this.Dp(4), this.Dp(10), this.Dp(4), this.Dp(10));
        _input.TextChanged += (_, _) => ShowButtons();
        row.AddView(_input, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        row.AddView(_shield = this.Round(Resource.Drawable.ic_shield, "", () =>
        {
            if (Service is null) OpenSettings();
            else if (Service.Unrestricted) Service.TurnUnrestrictedOff();
            else StartActivity(new Intent(this, typeof(ProofActivity)));
        }, back: Resource.Color.haze).Roomy());
        row.AddView(_live = this.Round(Resource.Drawable.ic_live, "Live: talk out loud", () => { if (Service is { } service) service.GoLive(); else OpenSettings(); }, back: Resource.Color.haze).Roomy());
        row.AddView(_stop = this.Round(Resource.Drawable.ic_stop, "Stop", () => Service?.StopWork(), Resource.Color.coral, Resource.Color.haze).Roomy());
        row.AddView(_send = this.Round(Resource.Drawable.ic_send, "Send", Send, Resource.Color.on_sky, Resource.Color.sky).Roomy());
        composer.AddView(row, this.Wide());
        return composer;
    }

    private void ShowButtons()
    {
        var typed = _input.Text?.Trim().Length > 0;
        var working = Service?.Working == true;
        if (typed && _send.Visibility != ViewStates.Visible)
        {
            _send.Put(Moves.Scale, 0.4f);
            _send.Go(Moves.Scale, 1, 480, 0.55f);
        }
        _send.Show(typed);
        _stop.Show(working && !typed);
        _live.Show(!working && !typed);
    }

    private void Send()
    {
        var text = _input.Text?.Trim() ?? "";
        if (text.Length == 0) return;
        if (Service is not { } service || !service.Ready)
        {
            // It says what's still missing.
            OpenSettings();
            return;
        }
        _input.Text = "";
        service.SubmitFromChat(text);
    }

    // ----- the other chats

    private LinearLayout Drawer()
    {
        var drawer = new LinearLayout(this) { Orientation = Orientation.Vertical, Clickable = true, Focusable = false, Visibility = ViewStates.Gone, Elevation = this.Dp(12), AccessibilityPaneTitle = "Your chats" };
        drawer.SetBackgroundColor(this.Paint(Resource.Color.surface));
        var top = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        top.SetGravity(GravityFlags.CenterVertical);
        top.SetPaddingRelative(this.Dp(20), this.Dp(7), this.Dp(8), this.Dp(3));
        top.AddView(this.Words("Chats", 22, bold: true), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        top.AddView(this.Round(Resource.Drawable.ic_close, "Close the list", () => SetDrawer(false)).Roomy());
        drawer.AddView(_drawerTop = top, this.Wide());

        var look = new LinearLayout(this) { Orientation = Orientation.Horizontal, Background = this.Rounded(Resource.Color.haze, 24) };
        look.SetGravity(GravityFlags.CenterVertical);
        _search = new EditText(this) { Hint = "Search", Background = null };
        _search.SetTextSize(Android.Util.ComplexUnitType.Sp, 15);
        _search.Matching();
        _search.SetTextColor(this.Paint(Resource.Color.text));
        _search.SetHintTextColor(this.Paint(Resource.Color.text_quiet));
        _search.InputType = InputTypes.ClassText;
        _search.ImeOptions = ImeAction.Search | (ImeAction)(int)(ImeFlags.NoExtractUi | ImeFlags.NoFullscreen);
        _search.SetMinHeight(this.Dp(48));
        _search.SetPaddingRelative(this.Dp(14), 0, this.Dp(4), 0);
        var glass = GetDrawable(Resource.Drawable.ic_search)!.Mutate();
        glass.SetTint(this.Paint(Resource.Color.text_quiet));
        glass.SetBounds(0, 0, this.Dp(20), this.Dp(20));
        _search.SetCompoundDrawablesRelative(glass, null, null, null);
        _search.CompoundDrawablePadding = this.Dp(8);
        // It's looking all along, so there's only the keyboard left to get out of the way.
        _search.EditorAction += (_, e) => { e.Handled = true; HideKeyboard(_search); };
        _search.TextChanged += (_, _) => Search();
        look.AddView(_search, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        look.AddView(_clear = this.Round(Resource.Drawable.ic_close, "Clear the search", () => _search.Text = "", Resource.Color.text_quiet, Resource.Color.haze).Roomy());
        _clear.Show(false);
        drawer.AddView(look, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { MarginStart = this.Dp(12), MarginEnd = this.Dp(12), BottomMargin = this.Dp(4) });
        var scroll = new ScrollView(this);
        _list = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _list.SetPadding(this.Dp(10), 0, this.Dp(10), this.Dp(16));
        scroll.AddView(_list);
        drawer.AddView(scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1));
        return drawer;
    }

    private void HideKeyboard(View from) => ((InputMethodManager)GetSystemService(InputMethodService)!).HideSoftInputFromWindow(from.WindowToken, HideSoftInputFlags.None);

    private void SetDrawer(bool open)
    {
        if (_open == open) return;
        _open = open;
        HideKeyboard(_input);
        // Where text goes from right to left, it's on the right.
        var away = Resources!.Configuration!.LayoutDirection == Android.Views.LayoutDirection.Rtl ? DrawerWidth : -DrawerWidth;
        if (open)
        {
            (_most, _search.Text) = (Many, "");
            FillList();
            _scrim.Show(true);
            if (_drawer.Visibility != ViewStates.Visible) _drawer.Put(Moves.X, away);
            _drawer.Show(true);
        }
        // Screen readers shouldn't wander off to what's behind it.
        _page.ImportantForAccessibility = open ? ImportantForAccessibility.NoHideDescendants : ImportantForAccessibility.Auto;
        _scrim.Go(Moves.Alpha, open ? 1 : 0, 300, 1);
        _drawer.Go(Moves.X, open ? 0 : away, 360, open ? 0.86f : 1, done: () =>
        {
            if (_open) return;
            _scrim.Show(false);
            _drawer.Show(false);
        });
        // Going back closes it first.
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return;
        if (open) OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(0, _backer = new Backer(this));
        else if (_backer is not null) OnBackInvokedDispatcher.UnregisterOnBackInvokedCallback(_backer);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android33.0")]
    private sealed class Backer(ChatActivity chat) : Java.Lang.Object, IOnBackInvokedCallback
    {
        public void OnBackInvoked() => chat.SetDrawer(false);
    }

#pragma warning disable CA1422, CS0672 // Before Android 13 there's no other way.
    public override void OnBackPressed()
    {
        if (_open) SetDrawer(false);
        else base.OnBackPressed();
    }
#pragma warning restore CA1422, CS0672

    /// <summary>How many chats are listed at first. Each takes a moment to draw, and somebody who keeps all of them can have thousands.</summary>
    private const int Many = 60;
    private int _most = Many, _searches;
    private List<Chat> _chats = [];
    /// <summary>What was found, or null while nothing is looked for.</summary>
    private List<Found>? _found;

    private void FillList()
    {
        _chats = Chats.All();
        if (_found is null) ShowList();
        else Search();
    }

    /// <summary>Looks for what's been typed. It can take longer than there is between two letters.</summary>
    private async void Search()
    {
        var (words, search) = (_search.Text?.Trim() ?? "", ++_searches);
        _clear.Show(words.Length > 0);
        // Turned sideways, the keyboard leaves no space for what's found otherwise.
        _drawerTop.Show(words.Length == 0 || Resources!.Configuration!.ScreenHeightDp > 480);
        List<Found>? found = null;
        if (words.Length > 0)
        {
            var chats = _chats;
            found = await Task.Run(() => ChatSearch.Find(chats, words));
            if (search != _searches || IsDestroyed) return;
        }
        // Nothing was looked for before either.
        else if (_found is null) return;
        (_found, _most) = (found, Many);
        ShowList();
    }

    private void ShowList()
    {
        _list.RemoveAllViews();
        if (_found is { } found)
        {
            foreach (var one in found.Take(_most)) _list.AddView(Row(one.Chat, one), this.Wide(top: 2));
            if (found.Count == 0) Below($"Nothing found for “{_search.Text?.Trim()}”.");
            More(found.Count);
            return;
        }
        var group = "";
        foreach (var chat in _chats.Take(_most))
        {
            if ((chat.Pinned ? "Pinned" : ChatLog.Group(chat.Last, DateTimeOffset.Now)) is var g && g != group)
            {
                var heading = this.Words(group = g, 13, Resource.Color.text_quiet, bold: true);
                heading.SetPaddingRelative(this.Dp(10), this.Dp(14), 0, this.Dp(4));
                heading.AccessibilityHeading = true;
                _list.AddView(heading);
            }
            _list.AddView(Row(chat), this.Wide(top: 2));
        }
        More(_chats.Count);
        Below(!PhoneSettings.Current.KeepsChats ? "Chats aren't being saved. You can change that in Cloudive's settings."
            : $"{(_chats.Count == 0 ? "Your chats will be here. They're saved on this phone" : "Saved on this phone")}{(PhoneSettings.Current.KeepChatsDays is > 0 and var days ? $", and each message is deleted after {days} days, except in chats you pin." : " until you delete them.")}");
        if (_chats.Count > 0) _list.AddView(this.Push("Delete all chats", () => Confirm("Delete all chats?", $"This can't be undone.{(_chats.Exists(c => c.Pinned) ? " The pinned ones go too." : "")}", "Delete", () =>
        {
            Service?.StopWork();
            Chats.Clear();
            Service?.OnOtherChat();
        })), this.Wide());
    }

    private void Below(string text)
    {
        var note = this.Words(text, 13, Resource.Color.text_quiet);
        note.SetPadding(this.Dp(10), this.Dp(18), this.Dp(10), this.Dp(8));
        _list.AddView(note);
    }

    private void More(int all)
    {
        if (all > _most) _list.AddView(this.Push("Show more", () => { _most += Many; ShowList(); }), this.Wide(top: 10));
    }

    /// <param name="found">What was found in it, if that's why it's listed.</param>
    private LinearLayout Row(Chat chat, Found? found = null)
    {
        var open = chat.Id == Chats.Current.Id;
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal, Clickable = true, Focusable = true, Selected = open };
        row.SetGravity(GravityFlags.CenterVertical);
        row.Background = this.Pressable(this.Rounded(open ? Resource.Color.haze : Resource.Color.surface, 16), 16);
        row.SetPaddingRelative(this.Dp(12), 0, 0, 0);
        var words = new LinearLayout(this) { Orientation = Orientation.Vertical };
        words.SetPadding(0, this.Dp(6), 0, this.Dp(7));
        var title = this.Words(chat.Title, 15);
        title.SetMaxLines(2);
        title.Ellipsize = TextUtils.TruncateAt.End;
        words.AddView(title);
        if (found is { Around.Length: > 0 })
        {
            var text = new SpannableString(found.Around);
            foreach (var (from, length) in found.Marks)
            {
                text.SetSpan(new Android.Text.Style.StyleSpan(TypefaceStyle.Bold), from, from + length, SpanTypes.ExclusiveExclusive);
                text.SetSpan(new Android.Text.Style.ForegroundColorSpan(this.Paint(Resource.Color.text)), from, from + length, SpanTypes.ExclusiveExclusive);
            }
            var around = this.Words("", 13, Resource.Color.text_quiet);
            around.TextFormatted = text;
            around.SetMaxLines(3);
            around.Ellipsize = TextUtils.TruncateAt.End;
            words.AddView(around, this.Wide(top: 2));
        }
        row.AddView(words, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        ImageButton more = null!;
        more = this.Round(Resource.Drawable.ic_more, $"Options for {chat.Title}", () => ShowMenu(more, chat), Resource.Color.text_quiet, open ? Resource.Color.haze : 0).Roomy();
        row.AddView(more);
        row.Click += (_, _) =>
        {
            StartOver(chat);
            SetDrawer(false);
            if (found?.Turn is { } turn) GoTo(turn);
        };
        row.LongClick += (_, _) => ShowMenu(more, chat);
        return row;
    }

    /// <summary>Scrolls to where something was said.</summary>
    private void GoTo(Turn turn) => _scroll.Post(() =>
    {
        // The chat that's open is another copy of the one that was looked through.
        if (_parts.Find(p => p.Turn.At == turn.At && p.Turn.Text == turn.Text).Part is not { } part) return;
        _atEnd = false;
        _scroll.ScrollTo(0, Math.Max(0, part.Top - this.Dp(8)));
    });

    // ----- what can be done with one

    private void ShowMenu(View at, Chat chat)
    {
        HideKeyboard(at);
        var menu = new PopupMenu(this, at, at == _title ? GravityFlags.Start : GravityFlags.End);
        void Add(string what, Action does) => menu.Menu!.Add(what)!.SetOnMenuItemClickListener(new Picked(does));
        Add(chat.Pinned ? "Unpin" : "Pin", () => Pin(chat));
        Add("Rename", () => Rename(chat));
        Add("Share as text", () => Share(chat));
        Add("Copy as text", () => Copy(TextOf(chat)));
        Add("Delete", () => Confirm("Delete this chat?", chat.Title, "Delete", () => Delete(chat)));
        menu.Show();
    }

    private sealed class Picked(Action does) : Java.Lang.Object, IMenuItemOnMenuItemClickListener
    {
        public bool OnMenuItemClick(IMenuItem item)
        {
            does();
            return true;
        }
    }

    private void Pin(Chat chat)
    {
        if (!chat.Pinned)
        {
            Chats.Change(chat, c => c.Pinned = true);
            Toast.MakeText(this, PhoneSettings.Current is { KeepsChats: true, KeepChatsDays: > 0 } ? "Pinned. It's kept until you delete it." : "Pinned", ToastLength.Short)!.Show();
        }
        // Being pinned is all that has kept some of it.
        else if (Chats.HasOld(chat)) Confirm("Unpin this chat?", $"What was said in it more than {PhoneSettings.Current.KeepChatsDays} days ago will be deleted.", "Unpin", () => Chats.Change(chat, c => c.Pinned = false));
        else Chats.Change(chat, c => c.Pinned = false);
    }

    private void Rename(Chat chat)
    {
        var name = new EditText(this) { Text = chat.Title, Hint = "Its first message", InputType = InputTypes.ClassText | InputTypes.TextFlagCapSentences };
        name.SetFilters([new InputFilterLengthFilter(80)]);
        name.SetSelectAllOnFocus(true);
        var room = new FrameLayout(this);
        room.SetPadding(this.Dp(20), this.Dp(8), this.Dp(20), 0);
        room.AddView(name);
        var asks = new AlertDialog.Builder(this).SetTitle("Rename this chat")!.SetView(room)!.SetNegativeButton("Cancel", (_, _) => { })!
            .SetPositiveButton("Rename", (_, _) => Chats.Change(chat, c =>
            {
                // Without a name, or with the one it has by itself, it goes by what was first asked.
                c.Name = null;
                if (name.Text?.Trim() is { Length: > 0 } given && given != c.Title) c.Name = given;
            }))!.Create()!;
        asks.Window!.SetSoftInputMode(SoftInput.StateVisible | SoftInput.AdjustResize);
        name.EditorAction += (_, e) => { e.Handled = true; asks.GetButton((int)DialogButtonType.Positive)!.PerformClick(); };
        asks.Show();
        name.RequestFocus();
    }

    private string TextOf(Chat chat) => ChatText.Of(chat, at => Android.Text.Format.DateUtils.FormatDateTime(this, at.ToUnixTimeMilliseconds(), Android.Text.Format.FormatStyleFlags.ShowDate | Android.Text.Format.FormatStyleFlags.ShowYear)!);

    private void Share(Chat chat)
    {
        var share = Intent.CreateChooser(new Intent(Intent.ActionSend).SetType("text/plain")!.PutExtra(Intent.ExtraSubject, chat.Title).PutExtra(Intent.ExtraText, TextOf(chat)), "Share this chat")!;
        // It would only end up where it came from.
        share.PutExtra(Intent.ExtraExcludeComponents, new IParcelable[] { new ComponentName(this, "app.cloudive.android.HandoffActivity") });
        StartActivity(share);
    }

    private void Copy(string text)
    {
        ((Android.Content.ClipboardManager)GetSystemService(ClipboardService)!).PrimaryClip = ClipData.NewPlainText("Cloudive", text);
        // From Android 13 on, the phone says so itself.
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) Toast.MakeText(this, "Copied", ToastLength.Short)!.Show();
    }

    private void Confirm(string question, string about, string does, Action yes) =>
        new AlertDialog.Builder(this).SetTitle(question)!.SetMessage(about)!.SetPositiveButton(does, (_, _) => yes())!.SetNegativeButton("Cancel", (_, _) => { })!.Show();

    private void Delete(Chat chat)
    {
        var current = chat.Id == Chats.Current.Id;
        if (current) Service?.StopWork();
        Chats.Delete(chat);
        if (current) Service?.OnOtherChat();
        else FillList();
    }

    /// <param name="chat">The one to go on with, or null for a new one.</param>
    private void StartOver(Chat? chat)
    {
        if (chat?.Id == Chats.Current.Id) return;
        if (Service?.Working == true)
        {
            Toast.MakeText(this, "Cloudive is still working on this one. Stop it first.", ToastLength.Short)!.Show();
            return;
        }
        Chats.Open(chat ?? new Chat());
        Service?.OnOtherChat();
    }

    private sealed class Insetter(View page, View drawer) : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        public WindowInsets OnApplyWindowInsets(View v, WindowInsets insets)
        {
            var kept = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout() | WindowInsets.Type.Ime());
            page.SetPadding(kept.Left, kept.Top, kept.Right, kept.Bottom);
            if (v.LayoutDirection == Android.Views.LayoutDirection.Rtl) drawer.SetPadding(0, kept.Top, kept.Right, kept.Bottom);
            else drawer.SetPadding(kept.Left, kept.Top, 0, kept.Bottom);
            return WindowInsets.Consumed!;
        }
    }
}
