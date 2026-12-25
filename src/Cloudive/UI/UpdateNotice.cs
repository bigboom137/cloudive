using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows.Forms;
using System.Windows.Threading;

namespace Cloudive.UI;

/// <summary>
/// Says when there's a newer version: once in a notification, and from then on at the top of the tray icon's menu. Both
/// open its page in the browser, and the rest is up to the person.
/// </summary>
internal sealed class UpdateNotice : IDisposable
{
    private readonly AppSettings _settings;
    private readonly NotifyIcon _tray;
    private readonly Func<bool> _busy;
    private readonly Action _save;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(1) };
    private ToolStripMenuItem? _item;
    private DateTimeOffset? _looked;
    private Update? _found;

    // Tests swap these.
    internal HttpMessageHandler? Web { get; init; }
    internal string Running { get; init; } = typeof(UpdateNotice).Assembly.GetName().Version!.ToString(3);
    internal Action<string> Browse { get; init; } = page => Process.Start(new ProcessStartInfo(page) { UseShellExecute = true });

    /// <param name="busy">Whether a task is going on, which is no time for this.</param>
    public UpdateNotice(AppSettings settings, NotifyIcon tray, Func<bool> busy, Action save)
    {
        (_settings, _tray, _busy, _save) = (settings, tray, busy, save);
        _tray.BalloonTipClicked += (_, _) => Open();
        _timer.Tick += async (_, _) => await LookAsync();
        _timer.Start();
    }

    /// <summary>Looks if it's time to, and says what it found. The timer comes by often, because the PC may have been asleep or without a network.</summary>
    internal async Task LookAsync()
    {
        if (!_settings.CheckForUpdates || _busy()) return;
        if (Updates.IsDue(_looked, DateTimeOffset.UtcNow))
        {
            // While it's waiting for an answer, the timer mustn't start another.
            _timer.Stop();
            var latest = await Updates.CheckAsync("CloudiveSetup.exe", Web);
            _looked = Updates.Looked(latest, DateTimeOffset.UtcNow);
            _timer.Interval = TimeSpan.FromMinutes(10);
            _timer.Start();
            if (latest is not null) _found = Updates.IsNewer(latest.Version, Running) ? latest : null;
        }
        // Either can have changed in the meantime.
        if (_found is not { } update || !_settings.CheckForUpdates || _busy()) return;

        if (_item is null)
        {
            _tray.ContextMenuStrip!.Items.Insert(0, _item = new ToolStripMenuItem("", null, (_, _) => Open()));
            _tray.ContextMenuStrip.Items.Insert(1, new ToolStripSeparator());
        }
        _item.Text = $"Version {update.Version} is out";
        if (_settings.UpdateAnnounced == update.Version) return;
        _settings.UpdateAnnounced = update.Version;
        try { _save(); }
        // Such as a full disk. Then it's only said again the next time.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        (_tray.BalloonTipTitle, _tray.BalloonTipText) = ($"Cloudive {update.Version} is out", "Click here to see what's new and download it.");
        _tray.ShowBalloonTip(10_000);
    }

    private void Open()
    {
        if (_found is not { } update) return;
        try { Browse(update.Page); }
        // There's no browser, or it didn't open.
        catch (System.ComponentModel.Win32Exception) { }
    }

    public void Dispose() => _timer.Stop();
}
