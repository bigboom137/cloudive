using System.Net;
using System.Net.Http;
using System.Windows.Forms;
using Cloudive.UI;

namespace Cloudive.Tests;

/// <summary>Finding out about a newer version, from a GitHub that's made up.</summary>
public class UpdateTests
{
    private sealed class FakeWeb(Func<HttpResponseMessage> reply) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(reply());
        }
    }

    private const string Page = "https://github.com/bigboom137/cloudive/releases/tag/v0.13.0";
    private static string Release(string tag = "v0.13.0", string page = Page, string file = "CloudiveSetup.exe", string more = "") =>
        $$"""{"tag_name":"{{tag}}","html_url":"{{page}}","draft":false,"prerelease":false,"assets":[{"name":"{{file}}"}]{{more}}}""";
    private static FakeWeb Web(string body, HttpStatusCode status = HttpStatusCode.OK) => new(() => new HttpResponseMessage(status) { Content = new StringContent(body) });
    private static Task<Update?> CheckAsync(HttpMessageHandler web) => Updates.CheckAsync("CloudiveSetup.exe", web);

    [Fact]
    public async Task Finds_the_latest_version_and_says_nothing_about_the_person()
    {
        var web = Web(Release());
        Assert.Equal(new Update("0.13.0", Page), await CheckAsync(web));
        var request = Assert.Single(web.Requests);
        Assert.Equal("https://api.github.com/repos/bigboom137/cloudive/releases/latest", request.RequestUri!.ToString());
        Assert.Equal(["Accept: application/vnd.github+json", "User-Agent: Cloudive"], request.Headers.Select(h => $"{h.Key}: {string.Join(' ', h.Value)}").Order());
        Assert.Null(request.Content);
    }

    [Theory]
    [InlineData("nightly")]
    [InlineData("0.13.0")]
    [InlineData("v0.13")]
    [InlineData("v0.13.0-beta")]
    [InlineData("v0.13.0\\n")]
    [InlineData("v99999999999.0.0")]
    public async Task Ignores_odd_tags(string tag) => Assert.Null(await CheckAsync(Web(Release(tag))));

    [Theory]
    [InlineData("https://example.com/bigboom137/cloudive/")]
    [InlineData("https://github.com.example.com/bigboom137/cloudive/")]
    [InlineData("https://github.com/bigboom137/cloudive/../../someone/else")]
    [InlineData("https://github.com/bigboom137/cloudive-other/releases")]
    [InlineData("http://github.com/bigboom137/cloudive/releases")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("calc.exe")]
    public async Task Only_opens_its_own_page(string page) => Assert.Null(await CheckAsync(Web(Release(page: page))));

    [Fact]
    public async Task Waits_until_there_is_something_to_install()
    {
        Assert.Null(await CheckAsync(Web(Release(file: "Cloudive-Android.apk"))));
        Assert.Null(await CheckAsync(Web(Release().Replace("\"draft\":false", "\"draft\":true"))));
        Assert.Null(await CheckAsync(Web(Release().Replace("\"prerelease\":false", "\"prerelease\":true"))));
    }

    [Fact]
    public async Task Trouble_is_not_an_error()
    {
        foreach (var body in new[] { "", "[]", "null", "{}", "<html>", """{"tag_name":5}""", """{"tag_name":"v1.0.0","assets":{}}""", Release(more: ",\"body\":\"" + new string('x', 2_000_000) + "\"") })
            Assert.Null(await CheckAsync(Web(body)));
        Assert.Null(await CheckAsync(Web("""{"message":"API rate limit exceeded"}""", HttpStatusCode.Forbidden)));
        Assert.Null(await CheckAsync(new FakeWeb(() => throw new HttpRequestException("No such host is known."))));
        Assert.Null(await CheckAsync(new FakeWeb(() => throw new TaskCanceledException("Too slow."))));
    }

    [Theory]
    [InlineData("0.10.0", "0.9.3", true)]
    [InlineData("1.0.0", "0.99.99", true)]
    [InlineData("0.12.1", "0.12.0", true)]
    [InlineData("0.12.0", "0.12.0", false)]
    [InlineData("0.9.3", "0.10.0", false)]
    [InlineData("0.13.0", "", false)]
    [InlineData("", "0.12.0", false)]
    public void Compares_versions_by_number(string version, string than, bool newer) => Assert.Equal(newer, Updates.IsNewer(version, than));

    [Fact]
    public void Looks_once_a_day()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.True(Updates.IsDue(null, now));
        Assert.False(Updates.IsDue(now.AddHours(-23), now));
        Assert.True(Updates.IsDue(now.AddHours(-24), now));
        Assert.True(Updates.IsDue(now.AddDays(40), now));
        // Sooner if there was no answer.
        Assert.False(Updates.IsDue(Updates.Looked(new Update("1.0.0", Page), now), now.AddMinutes(61)));
        Assert.False(Updates.IsDue(Updates.Looked(null, now), now.AddMinutes(59)));
        Assert.True(Updates.IsDue(Updates.Looked(null, now), now.AddMinutes(61)));
    }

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
