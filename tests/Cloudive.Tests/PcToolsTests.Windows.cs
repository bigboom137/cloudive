using Cloudive.Agent;
using Cloudive.Native;

namespace Cloudive.Tests;

// What is different on a PC with Windows.
public partial class PcToolsTests
{
    [Fact]
    public async Task Says_where_the_window_went()
    {
        Assert.Contains("in front", await DoAsync(Open("spotify")));
        _pc.Arrival = Arrival.OtherMonitor;
        Assert.Contains("super+shift+left", await DoAsync(Open("spotify")));
        _pc.Arrival = Arrival.NotYet;
        Assert.Contains("no new window", await DoAsync(Visit("https://example.com")));
    }

    /// <summary>Only looks, so it's safe on a PC that's in use. What there is to see differs, and a build server may have nothing.</summary>
    [Fact]
    public async Task Reads_this_pc()
    {
        var pc = new WindowsPc(new InputSender(_ => throw new InvalidOperationException("It touched something.")), () => default);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var apps = await pc.AppsAsync(fresh: false);
        output.WriteLine($"{apps.Count} things, {apps.Count(app => app.IsApp)} of them apps, in {clock.ElapsedMilliseconds} ms");
        Assert.All(apps, app => Assert.False(app.IsApp && app.Id.Contains("://") && !PcTools.IsGame(app.Id)));
        if (apps.Count > 0) Assert.Contains(apps, app => app.IsApp);
        Assert.Same(apps, await pc.AppsAsync(fresh: true));
        if (pc.Volume is { } volume) Assert.InRange(volume.Percent, 0, 100);
        if (pc.Battery is { } battery) Assert.InRange(battery.Percent, 0, 100);
        output.WriteLine($"Has sound: {pc.Volume is not null}. Has a battery: {pc.Battery is not null}. Players: {(await pc.PlayersAsync()).Count}");
    }
}
