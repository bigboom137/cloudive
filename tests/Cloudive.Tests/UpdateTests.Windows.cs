using System.Windows.Forms;
using Cloudive.UI;

namespace Cloudive.Tests;

// How Windows is told about it.
public partial class UpdateTests
{
    [Fact]
    public async Task Says_so_once_per_version_and_not_during_a_task()
    {
        var (settings, web, saves, opened, busy) = (new AppSettings(), Web(Release()), 0, new List<string>(), true);
        // Never shown.
        using var tray = new NotifyIcon { ContextMenuStrip = new ContextMenuStrip() };
        tray.ContextMenuStrip.Items.Add("Open");
        UpdateNotice Notice(string running) => new(settings, tray, () => busy, () => saves++) { Web = web, Running = running, Browse = opened.Add };

        using (var notice = Notice("0.12.0"))
        {
            await notice.LookAsync();
            Assert.Empty(web.Requests);
            busy = false;
            settings.CheckForUpdates = false;
            await notice.LookAsync();
            Assert.Empty(web.Requests);
            settings.CheckForUpdates = true;
            await notice.LookAsync();
            await notice.LookAsync();
        }
        Assert.Single(web.Requests);
        Assert.Equal(("0.13.0", 1), (settings.UpdateAnnounced, saves));
        Assert.Equal("Cloudive 0.13.0 is out", tray.BalloonTipTitle);
        Assert.Equal(["Version 0.13.0 is out", "", "Open"], tray.ContextMenuStrip.Items.Cast<ToolStripItem>().Select(i => i.Text));
        tray.ContextMenuStrip.Items[0].PerformClick();
        Assert.Equal([Page], opened);

        // Opened again another day: still in the menu, but it has been said.
        tray.ContextMenuStrip.Items.Clear();
        tray.BalloonTipTitle = "";
        using (var notice = Notice("0.12.0")) await notice.LookAsync();
        Assert.Equal(("", 1, 2), (tray.BalloonTipTitle, saves, tray.ContextMenuStrip.Items.Count));

        // Updated.
        tray.ContextMenuStrip.Items.Clear();
        using (var notice = Notice("0.13.0")) await notice.LookAsync();
        Assert.Empty(tray.ContextMenuStrip.Items);
    }
}
