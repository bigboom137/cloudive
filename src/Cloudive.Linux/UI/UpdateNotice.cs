using System.Runtime.InteropServices;

namespace Cloudive.UI;

/// <summary>
/// Says when there's a newer version: once in a notification, and from then on in the bar's menu, because not every Hyprland desktop
/// shows notifications. Both open its page in the browser, and the rest is up to the person.
/// </summary>
internal sealed class UpdateNotice
{
    /// <summary>What a release has for this kind of PC.</summary>
    public static string File => $"Cloudive-Linux-{(RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "amd64")}.deb";

    private readonly AppSettings _settings;
    private readonly Gio.Application _app;
    private readonly Func<bool> _busy;
    private readonly Timer _timer;
    private DateTimeOffset? _looked;

    /// <summary>A newer version, if there is one.</summary>
    public Update? Found { get; private set; }

    /// <param name="busy">Whether a task is going on, which is no time for this.</param>
    public UpdateNotice(AppSettings settings, Gio.Application app, Func<bool> busy)
    {
        (_settings, _app, _busy) = (settings, app, busy);
        var open = Gio.SimpleAction.New("open-update", null);
        open.OnActivate += (_, _) => Open();
        app.AddAction(open);
        _timer = new Timer(() => _ = LookAsync());
        _timer.Start(TimeSpan.FromMinutes(1));
    }

    public void Open()
    {
        if (Found is { } update) Browser.Open(new Uri(update.Page));
    }

    /// <summary>Looks if it's time to, and says what it found. The timer comes by often, because the PC may have been asleep or without a network.</summary>
    private async Task LookAsync()
    {
        try
        {
            if (!_settings.CheckForUpdates || _busy()) return;
            if (Updates.IsDue(_looked, DateTimeOffset.UtcNow))
            {
                var latest = await Updates.CheckAsync(File);
                _looked = Updates.Looked(latest, DateTimeOffset.UtcNow);
                if (latest is not null) Found = Updates.IsNewer(latest.Version, typeof(UpdateNotice).Assembly.GetName().Version!.ToString(3)) ? latest : null;
            }
            // Either can have changed in the meantime.
            if (Found is not { } update || !_settings.CheckForUpdates || _busy() || _settings.UpdateAnnounced == update.Version) return;
            _settings.UpdateAnnounced = update.Version;
            _settings.Save();
            var notice = Gio.Notification.New($"Cloudive {update.Version} is out");
            notice.SetBody("Click here to see what's new and download it.");
            notice.SetDefaultAction("app.open-update");
            _app.SendNotification("update", notice);
        }
        finally { _timer.Start(TimeSpan.FromMinutes(10)); }
    }
}
