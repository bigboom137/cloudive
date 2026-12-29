using Cloudive.Agent;
using Cloudive.Native;

namespace Cloudive.Tests;

// What is different on a PC with Linux.
public partial class PcToolsTests
{
    [Fact]
    public async Task Says_where_the_window_went()
    {
        Assert.Contains("in front", await DoAsync(Open("spotify")));
        _pc.Arrival = Arrival.OtherMonitor;
        Assert.DoesNotContain("super+", await DoAsync(Open("spotify")));
        _pc.Arrival = Arrival.NotYet;
        Assert.Contains("no new window", await DoAsync(Visit("https://example.com")));
        // None of what the AI is told is about another kind of PC.
        Assert.All(PcTools.All, tool => Assert.DoesNotContain("Windows", tool.Description + string.Concat(tool.Inputs.Select(input => input.Description))));
        Assert.DoesNotContain("Start menu", Assert.Throws<ArgumentException>(() => PcTools.Find("/usr/bin/foot", Start)).Message);
    }

    /// <summary>Only looks, so it's safe on a PC that's in use. What there is to see differs, and a build server may have nothing.</summary>
    [LinuxFact]
    public async Task Reads_this_pc()
    {
        var pc = new LinuxPc(null!, _ => { });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var apps = await pc.AppsAsync(fresh: false);
        output.WriteLine($"{apps.Count} apps, in {clock.ElapsedMilliseconds} ms");
        Assert.All(apps, app => Assert.True(File.Exists(app.Id) && app.Name.Length > 0));
        Assert.Equal(apps, await pc.AppsAsync(fresh: true));
        if (pc.Volume is { } volume) Assert.InRange(volume.Percent, 0, 200);
        if (pc.Battery is { } battery) Assert.InRange(battery.Percent, 0, 100);
        output.WriteLine($"Has sound: {pc.Volume is not null}. Has a battery: {pc.Battery is not null}.");
    }
}
