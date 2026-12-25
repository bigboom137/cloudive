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
public sealed class ChatActivity : Activity
{
    /// <summary>Whether the person is looking at it.</summary>
    internal static bool Visible { get; private set; }

    private LinearLayout _said = null!, _composer = null!, _list = null!, _hello = null!, _working = null!, _attached = null!;
    private ScrollView _scroll = null!;
    private TextView _title = null!, _status = null!;
    private EditText _input = null!;
    private ImageButton _send = null!, _live = null!, _stop = null!;
    private ImageView _picture = null!;
    private SkyIcon _icon = null!;
    private View _scrim = null!, _drawer = null!;
    private Chat? _shown;
    private int _count;
    private DateTime _day;
    private bool _open, _atEnd = true;
    private Turn? _aloud;
    private readonly List<(Turn Turn, ImageButton Button)> _listens = [];
    private Backer? _backer;

    private static CloudiveService? Service => CloudiveService.Current;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Window!.SetBackgroundDrawable(new Android.Graphics.Drawables.ColorDrawable(this.Paint(Resource.Color.surface)));

        var page = new LinearLayout(this) { Orientation = Orientation.Vertical };
        page.SetBackgroundColor(this.Paint(Resource.Color.surface));

        var top = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        top.SetGravity(GravityFlags.CenterVertical);
        top.SetPadding(this.Dp(8), this.Dp(6), this.Dp(8), this.Dp(6));
        top.AddView(this.Round(Resource.Drawable.ic_menu, "Your chats", () => SetDrawer(true)));
        _title = this.Words("Cloudive", 18, bold: true);
        _title.SetSingleLine(true);
        _title.Ellipsize = TextUtils.TruncateAt.End;
        top.AddView(_title, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { LeftMargin = this.Dp(8), RightMargin = this.Dp(8) });
        top.AddView(this.Round(Resource.Drawable.ic_plus, "New chat", () => StartOver(null)));
        top.AddView(this.Round(Resource.Drawable.ic_gear, "Settings", OpenSettings));
        page.AddView(top, this.Wide());
        page.AddView(new UpdateLine(this));

        _said = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _said.SetPadding(this.Dp(18), this.Dp(6), this.Dp(18), this.Dp(20));
        _said.AddView(_hello = Hello(), this.Wide(top: 90));
        _working = new LinearLayout(this) { Orientation = Orientation.Vertical };
        var doing = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        doing.SetGravity(GravityFlags.CenterVertical);
        doing.AddView(_icon = new SkyIcon(this), new LinearLayout.LayoutParams(this.Dp(34), this.Dp(34)) { RightMargin = this.Dp(8) });
        doing.AddView(_status = this.Words("", 14, Resource.Color.text_quiet, bold: true));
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
        whole.AddView(_drawer = Drawer(), new FrameLayout.LayoutParams(Math.Min(this.Dp(330), (int)(Resources!.DisplayMetrics!.WidthPixels * 0.86)), ViewGroup.LayoutParams.MatchParent));
        if (!OperatingSystem.IsAndroidVersionAtLeast(35)) Window!.SetDecorFitsSystemWindows(false);
        whole.SetOnApplyWindowInsetsListener(new Insetter(page, _drawer));
        SetContentView(whole);

        _input.Text = savedInstanceState?.GetString("draft") ?? "";
        Chats.Changed += Render;
        Render();
    }

    protected override void OnSaveInstanceState(Bundle outState)
    {
        base.OnSaveInstanceState(outState);
        outState.PutString("draft", _input.Text);
    }

    protected override void OnDestroy()
    {
        Chats.Changed -= Render;
        base.OnDestroy();
    }

    protected override void OnResume()
    {
        base.OnResume();
        Visible = true;
        if (Service is { } service)
        {
            service.Progress += ShowProgress;
            service.OnChat(true);
        }
        Chats.Tidy();
        ShowProgress();
        ToEnd(smooth: false);
        // Once it's drawn, whatever grew into it can go.
        _said.Post(() => Service?.OnChatDrawn());
    }

    protected override void OnPause()
    {
        Visible = false;
        if (Service is { } service)
        {
            service.Progress -= ShowProgress;
            service.OnChat(false);
        }
        base.OnPause();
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
            // Everything but the greeting at the top and what it's doing at the bottom.
            while (_said.ChildCount > 2) _said.RemoveViewAt(1);
        }
        _hello.Show(chat.Turns.Count == 0);
        _title.Text = chat.Title is { Length: > 0 } title ? title : "Cloudive";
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
            if (!fresh) said.Arrive();
        }
        ShowProgress();
        ToEnd(smooth: !fresh);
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
                var shown = new ImageView(this) { ContentDescription = "The picture that went with it", ClipToOutline = true, Background = this.Rounded(Resource.Color.haze, 20), OutlineProvider = ViewOutlineProvider.Background };
                shown.SetAdjustViewBounds(true);
                shown.SetMaxWidth(this.Dp(220));
                shown.SetMaxHeight(this.Dp(220));
                shown.SetImageBitmap(picture);
                part.AddView(shown, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = this.Dp(6) });
            }
            var bubble = this.Words(turn.Text, 16);
            bubble.Background = this.Rounded(Resource.Color.haze, 22);
            bubble.SetPadding(this.Dp(16), this.Dp(10), this.Dp(16), this.Dp(11));
            bubble.SetMaxWidth((int)(Resources!.DisplayMetrics!.WidthPixels * 0.78));
            bubble.SetTextIsSelectable(true);
            part.AddView(bubble, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent));
            return part;
        }
        var words = this.Words("", 16, turn.From == From.Trouble ? Resource.Color.coral : 0);
        if (turn.From == From.Trouble) words.Text = turn.Text;
        else words.TextFormatted = this.Written(turn.Text);
        words.SetTextIsSelectable(true);
        part.AddView(words, this.Wide());
        if (turn.From == From.Trouble) return part;
        if (reveal) words.Reveal();

        var actions = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        actions.SetGravity(GravityFlags.CenterVertical);
        actions.AddView(this.Round(Resource.Drawable.ic_copy, "Copy", () =>
        {
            ((Android.Content.ClipboardManager)GetSystemService(ClipboardService)!).PrimaryClip = ClipData.NewPlainText("Cloudive", AnswerText.Plain(turn.Text));
            // From Android 13 on, the phone says so itself.
            if (!OperatingSystem.IsAndroidVersionAtLeast(33)) Toast.MakeText(this, "Copied", ToastLength.Short)!.Show();
        }, Resource.Color.text_quiet));
        var listen = this.Round(Resource.Drawable.ic_volume, "Listen", () => { }, Resource.Color.text_quiet);
        listen.Click += (_, _) =>
        {
            var stop = _aloud == turn;
            Service?.ReadAloud(stop ? null : AnswerText.Plain(turn.Text));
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
        part.AddView(actions, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { TopMargin = this.Dp(2), LeftMargin = -this.Dp(9) });
        return part;
    }

    // Not in the same go as what was added, which has no height yet.
    private void ToEnd(bool smooth) => _scroll.PostDelayed(() =>
    {
        var end = Math.Max(0, _said.Height - _scroll.Height);
        _atEnd = true;
        if (smooth && Motion.On) _scroll.SmoothScrollTo(0, end);
        else _scroll.ScrollTo(0, end);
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
        var picture = Service?.Picture;
        _attached.Show(picture is not null);
        _picture.SetImageBitmap(picture);
        _input.Hint = picture is not null ? "Ask about this picture" : "Ask or tell Cloudive";
        ShowButtons();
    }

    // ----- saying something

    private LinearLayout Composer()
    {
        var composer = new LinearLayout(this) { Orientation = Orientation.Vertical, Background = this.Rounded(Resource.Color.haze, 28, Resource.Color.line) };
        composer.SetPadding(this.Dp(6), this.Dp(5), this.Dp(6), this.Dp(5));
        _attached = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        _picture = new ImageView(this) { ContentDescription = "The picture that goes with your message", ClipToOutline = true, Background = this.Rounded(Resource.Color.surface, 16), OutlineProvider = ViewOutlineProvider.Background };
        _picture.SetScaleType(ImageView.ScaleType.CenterCrop);
        _attached.AddView(_picture, new LinearLayout.LayoutParams(this.Dp(72), this.Dp(72)) { LeftMargin = this.Dp(8), TopMargin = this.Dp(6), BottomMargin = this.Dp(4) });
        _attached.AddView(this.Round(Resource.Drawable.ic_close, "Take the picture away", () => Service?.DropPicture(), back: Resource.Color.haze));
        composer.AddView(_attached, this.Wide());

        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.Bottom);
        var add = this.Round(Resource.Drawable.ic_plus, "Add a picture", () => { }, back: Resource.Color.haze);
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
        _input.SetTextSize(Android.Util.ComplexUnitType.Sp, 16);
        _input.SetTextColor(this.Paint(Resource.Color.text));
        _input.SetHintTextColor(this.Paint(Resource.Color.text_quiet));
        _input.InputType = InputTypes.ClassText | InputTypes.TextFlagCapSentences | InputTypes.TextFlagAutoCorrect | InputTypes.TextFlagMultiLine;
        _input.SetMaxLines(6);
        _input.SetPadding(this.Dp(4), this.Dp(10), this.Dp(4), this.Dp(10));
        _input.TextChanged += (_, _) => ShowButtons();
        row.AddView(_input, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        row.AddView(_live = this.Round(Resource.Drawable.ic_live, "Live: talk out loud", () => { if (Service is { } service) service.GoLive(); else OpenSettings(); }, back: Resource.Color.haze));
        row.AddView(_stop = this.Round(Resource.Drawable.ic_stop, "Stop", () => Service?.StopWork(), Resource.Color.coral, Resource.Color.haze));
        row.AddView(_send = this.Round(Resource.Drawable.ic_send, "Send", Send, Resource.Color.on_sky, Resource.Color.sky));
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
        var drawer = new LinearLayout(this) { Orientation = Orientation.Vertical, Clickable = true, Focusable = false, Visibility = ViewStates.Gone, Elevation = this.Dp(12) };
        drawer.SetBackgroundColor(this.Paint(Resource.Color.surface));
        var top = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        top.SetGravity(GravityFlags.CenterVertical);
        top.SetPadding(this.Dp(20), this.Dp(10), this.Dp(8), this.Dp(6));
        top.AddView(this.Words("Chats", 22, bold: true), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        top.AddView(this.Round(Resource.Drawable.ic_close, "Close the list", () => SetDrawer(false)));
        drawer.AddView(top, this.Wide());
        var scroll = new ScrollView(this);
        _list = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _list.SetPadding(this.Dp(10), 0, this.Dp(10), this.Dp(16));
        scroll.AddView(_list);
        drawer.AddView(scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1));
        return drawer;
    }

    private void SetDrawer(bool open)
    {
        if (_open == open) return;
        _open = open;
        if (open)
        {
            ((InputMethodManager)GetSystemService(InputMethodService)!).HideSoftInputFromWindow(_input.WindowToken, HideSoftInputFlags.None);
            FillList();
            _scrim.Show(true);
            if (_drawer.Visibility != ViewStates.Visible) _drawer.Put(Moves.X, -_drawer.LayoutParameters!.Width);
            _drawer.Show(true);
        }
        _scrim.Go(Moves.Alpha, open ? 1 : 0, 300, 1);
        _drawer.Go(Moves.X, open ? 0 : -_drawer.LayoutParameters!.Width, 360, open ? 0.86f : 1, done: () =>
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

    private void FillList()
    {
        _list.RemoveAllViews();
        var chats = Chats.All();
        var group = "";
        foreach (var chat in chats)
        {
            if (ChatLog.Group(chat.Last, DateTimeOffset.Now) is var g && g != group)
            {
                var heading = this.Words(group = g, 13, Resource.Color.text_quiet, bold: true);
                heading.SetPadding(this.Dp(10), this.Dp(14), 0, this.Dp(4));
                _list.AddView(heading);
            }
            var row = new LinearLayout(this) { Orientation = Orientation.Horizontal, Clickable = true, Focusable = true };
            row.SetGravity(GravityFlags.CenterVertical);
            row.Background = this.Pressable(this.Rounded(chat.Id == Chats.Current.Id ? Resource.Color.haze : Resource.Color.surface, 16), 16);
            row.SetPadding(this.Dp(12), this.Dp(3), this.Dp(2), this.Dp(3));
            var title = this.Words(chat.Title, 15);
            title.SetMaxLines(2);
            title.Ellipsize = TextUtils.TruncateAt.End;
            row.AddView(title, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
            row.AddView(this.Round(Resource.Drawable.ic_trash, $"Delete {chat.Title}", () => Confirm("Delete this chat?", chat.Title, () => Delete(chat)), Resource.Color.text_quiet, chat.Id == Chats.Current.Id ? Resource.Color.haze : 0));
            row.Click += (_, _) => { StartOver(chat); SetDrawer(false); };
            _list.AddView(row, this.Wide(top: 2));
        }
        var note = this.Words(!PhoneSettings.Current.KeepsChats ? "Chats aren't being saved. You can change that in Cloudive's settings."
            : $"{(chats.Count == 0 ? "Your chats will be here. They're saved on this phone" : "Saved on this phone")}{(PhoneSettings.Current.KeepChatsDays is > 0 and var days ? $", and each message is deleted after {days} days." : " until you delete them.")}", 13, Resource.Color.text_quiet);
        note.SetPadding(this.Dp(10), this.Dp(18), this.Dp(10), this.Dp(8));
        _list.AddView(note);
        if (chats.Count > 0) _list.AddView(this.Push("Delete all chats", () => Confirm("Delete all chats?", "This can't be undone.", () =>
        {
            Service?.StopWork();
            Chats.Clear();
            Service?.OnOtherChat();
        })), this.Wide());
    }

    private void Confirm(string question, string about, Action yes) =>
        new AlertDialog.Builder(this).SetTitle(question)!.SetMessage(about)!.SetPositiveButton("Delete", (_, _) => yes())!.SetNegativeButton("Cancel", (_, _) => { })!.Show();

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
            drawer.SetPadding(kept.Left, kept.Top, 0, kept.Bottom);
            return WindowInsets.Consumed!;
        }
    }
}
