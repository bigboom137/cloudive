using Android.Content;
using Android.Views;
using Android.Widget;

namespace Cloudive.UI;

/// <summary>
/// A line in the app that says there's a newer version. Tapping it opens that version's page in the browser, and the
/// rest is up to the person. It looks for one when the app is opened, once a day at most.
/// </summary>
internal sealed class UpdateLine : LinearLayout
{
    private static bool _looking;
    private readonly TextView _words;
    private Update? _update;

    private static PhoneSettings Settings => PhoneSettings.Current;

    public UpdateLine(Context context) : base(context)
    {
        Visibility = ViewStates.Gone;
        SetGravity(GravityFlags.CenterVertical);
        LayoutParameters = new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { LeftMargin = context.Dp(12), RightMargin = context.Dp(12), BottomMargin = context.Dp(4) };
        Background = context.Rounded(Resource.Color.haze, 26);
        _words = context.Words("", 14, bold: true);
        _words.Background = context.Pressable(context.Rounded(Resource.Color.haze, 26), 26);
        _words.SetPadding(context.Dp(16), context.Dp(10), context.Dp(8), context.Dp(10));
        _words.Click += (_, _) =>
        {
            if (_update is not { } update) return;
            try { Context!.StartActivity(new Intent(Intent.ActionView, Android.Net.Uri.Parse(update.Page))); }
            catch (ActivityNotFoundException) { }
        };
        AddView(_words, new LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        AddView(context.Round(Resource.Drawable.ic_close, "Hide this", () =>
        {
            Settings.UpdateHidden = _update?.Version ?? "";
            Save();
            ShowWhatIsKnown();
        }, Resource.Color.text_quiet, Resource.Color.haze));
    }

    protected override void OnWindowVisibilityChanged(ViewStates visibility)
    {
        base.OnWindowVisibilityChanged(visibility);
        if (visibility == ViewStates.Visible) Look();
    }

    private async void Look()
    {
        ShowWhatIsKnown();
        if (_looking || !Settings.CheckForUpdates || !Updates.IsDue(Settings.UpdateLooked, DateTimeOffset.UtcNow)) return;
        _looking = true;
        var latest = await Updates.CheckAsync("Cloudive-Android.apk");
        _looking = false;
        Settings.UpdateLooked = Updates.Looked(latest, DateTimeOffset.UtcNow);
        if (latest is not null) (Settings.UpdateVersion, Settings.UpdatePage) = (latest.Version, latest.Page);
        Save();
        ShowWhatIsKnown();
    }

    /// <summary>What was found earlier counts too, until the person has that version or hides it.</summary>
    private void ShowWhatIsKnown()
    {
        var mine = Context!.PackageManager!.GetPackageInfo(Context.PackageName!, 0)!.VersionName ?? "";
        _update = Settings.CheckForUpdates && Settings.UpdateHidden != Settings.UpdateVersion && Updates.IsNewer(Settings.UpdateVersion, mine)
            ? new Update(Settings.UpdateVersion, Settings.UpdatePage) : null;
        _words.Text = _update is null ? "" : $"Version {_update.Version} is out. See what's new";
        this.Show(_update is not null);
    }

    private static void Save()
    {
        try { Settings.Save(); }
        // Such as a full phone. Then it only gets said again.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
