using System.Text.Json;
using Cloudive.Agent;
using Cloudive.Native;
using Cloudive.Providers;
using Xunit.Abstractions;
using static Cloudive.Tests.FakeConversation;

namespace Cloudive.Tests;

/// <summary>What Windows can be asked to do without the screen. Nothing here opens, plays or changes anything on this PC.</summary>
public class PcToolsTests(ITestOutputHelper output)
{
    private sealed class FakePlayer(string app, bool playing, bool obeys = true) : IPlayer
    {
        public List<string> Asked { get; } = [];
        public string App => app;
        public bool Playing { get; private set; } = playing;
        public Task<string> TitleAsync() => Task.FromResult("A song\nwith a line break");
        public Task<bool> DoAsync(string action)
        {
            Asked.Add(action);
            if (obeys) Playing = action != "pause";
            return Task.FromResult(obeys);
        }
    }

    private sealed class FakePc : IPc
    {
        public List<PcApp> Installed { get; } = [.. Start];
        public List<PcApp> JustInstalled { get; } = [];
        public List<string> Opened { get; } = [];
        public Arrival Arrival { get; set; } = Arrival.Here;
        public List<FakePlayer> Players { get; } = [];
        public (int Percent, bool Muted)? Volume { get; set; } = (40, false);
        public (int Percent, bool Charging)? Battery { get; set; } = (80, true);

        public Task<IReadOnlyList<PcApp>> AppsAsync(bool fresh) => Task.FromResult<IReadOnlyList<PcApp>>(fresh ? [.. Installed, .. JustInstalled] : Installed);
        public Task<Arrival> OpenAsync(PcApp app, CancellationToken ct) { Opened.Add(app.Name); return Task.FromResult(Arrival); }
        public Task<Arrival> OpenAsync(Uri link, CancellationToken ct) { Opened.Add(link.AbsoluteUri); return Task.FromResult(Arrival); }
        public Task<IReadOnlyList<IPlayer>> PlayersAsync() => Task.FromResult<IReadOnlyList<IPlayer>>(Players);
    }

    private static PcApp Exe(string name, string program) => new(name, $"id of {name}", program);

    private static readonly PcApp[] Start =
    [
        new("Spotify", "Spotify!App"), new("Calculator", "Calculator!App"), new("Terminal", "Terminal!App"), new("Settings", "Settings!App"),
        Exe("Google Chrome", "chrome"), Exe("Visual Studio Code", "Code"), Exe("Visual Studio 2022", "devenv"), Exe("Visual Studio Installer", "setup"),
        Exe("Command Prompt", "cmd"), Exe("Git Bash", "git-bash"), Exe("Visualizer Settings", "powershell"), Exe("Notepad++", "notepad++"), Exe("Notepad", "notepad"),
        Exe("Excel", "EXCEL"), Exe("Uninstall Foo", "unins000"), Exe("Foo", "foo"), Exe("Python 3.12 (64-bit)", "python"),
        Exe("Microsoft Teams", "ms-teams"), Exe("Microsoft Teams (work or school)", "ms-teams"),
        new("VLC media player - reset preferences and cache files", "vlc-reset", "vlc"), Exe("VLC media player", "vlc"),
        new("Terraria", "steam://rungameid/105600"), new("Node.js documentation", "https://nodejs.org/docs", IsApp: false),
    ];

    private readonly FakePc _pc = new();
    private readonly FakeDesktop _desktop = new();
    private readonly FakeUi _ui = new();
    private readonly AgentOptions _options = new() { Guard = new RiskGuard(RiskGuard.DefaultAskBefore.Split(',')) };

    private static ComputerAction Use(SystemTool tool, string input = "{}") => ActionParser.Shared(tool.Name, JsonDocument.Parse(input).RootElement, (_, _) => default);
    private static ComputerAction Open(string name) => Use(PcTools.App, JsonSerializer.Serialize(new { name }));
    private static ComputerAction Visit(string address) => Use(PcTools.Link, JsonSerializer.Serialize(new { address }));
    private static ComputerAction Volume(string level) => Use(PcTools.Volume, JsonSerializer.Serialize(new { level }));
    private static ComputerAction Music(string action) => Use(PcTools.Music, JsonSerializer.Serialize(new { action }));

    private Task<string> DoAsync(ComputerAction action) => new PcSystem(_pc).UseAsync(action, default);

    /// <summary>A whole task, with everything the session puts in between.</summary>
    private async Task<FakeConversation> RunAsync(params ComputerAction[] actions)
    {
        var system = new PcSystem(_pc);
        var model = new FakeConversation(Calls(actions), Says("Done."));
        await new AgentSession(new Pc(_desktop, system), _ui, _options, () => model).SubmitAsync("x").WaitAsync(TimeSpan.FromSeconds(5));
        return model;
    }

    /// <summary>Goes about it the way the real one does.</summary>
    private sealed class Pc(IDesktop screen, PcSystem system) : IDesktop
    {
        public ScreenView View => screen.View;
        public Px Cursor => screen.Cursor;
        public void SelectScreen() { }
        public void ReleaseAll() { }
        public Task<Shot> CaptureAsync(CancellationToken ct) => screen.CaptureAsync(ct);
        public Task<Shot> CaptureSettledAsync(CancellationToken ct) => screen.CaptureSettledAsync(ct);
        public Task<Shot> CaptureCloseUpAsync(Px a, Px b, CancellationToken ct) => screen.CaptureCloseUpAsync(a, b, ct);
        public Task PerformAsync(ComputerAction action, Speed speed, CancellationToken ct) => screen.PerformAsync(action, speed, ct);
        public Task<ActionTarget> InspectAsync(ComputerAction action) => action.Kind == ActionKind.System ? system.InspectAsync(action) : screen.InspectAsync(action);
        public Task<string> UseSystemAsync(ComputerAction action, CancellationToken ct) => system.UseAsync(action, ct);
    }

    [Theory]
    [InlineData("spotify", "Spotify")]
    [InlineData("Spotify Music", "Spotify")]
    [InlineData("chrome", "Google Chrome")]
    [InlineData("vs code", "Visual Studio Code")]
    [InlineData("vscode", "Visual Studio Code")]
    [InlineData("code", "Visual Studio Code")]
    [InlineData("cmd", "Command Prompt")]
    [InlineData("note pad", "Notepad")]
    [InlineData("notepad++", "Notepad++")]
    [InlineData("calc", "Calculator")]
    [InlineData("foo", "Foo")]
    [InlineData("uninstall foo", "Uninstall Foo")]
    [InlineData("python", "Python 3.12 (64-bit)")]
    [InlineData("settings", "Settings")]
    [InlineData("VLC media player", "VLC media player")]
    public void Finds_the_app_thats_meant(string name, string expected) => Assert.Equal(expected, PcTools.Find(name, Start).Name);

    [Theory]
    [InlineData("visual studio", "Several apps", "Visual Studio 2022")]
    [InlineData("teams", "Several apps", "Microsoft Teams (work or school)")]
    [InlineData("spotfy", "no app called", "Spotify")]
    [InlineData("zzzzzz", "no app called", "ask the user")]
    [InlineData("node.js documentation", "Windows key", "Node.js documentation")]
    [InlineData("  ", "Give", "name")]
    [InlineData("cmd /c del x", "just the app's name", "commands")]
    [InlineData("C:\\Windows\\notepad.exe", "just the app's name", "Files")]
    [InlineData("steam://rungameid/105600", "just the app's name", "addresses")]
    public void Says_what_comes_close(string name, string expected, string also)
    {
        var said = Assert.Throws<ArgumentException>(() => PcTools.Find(name, Start)).Message;
        Assert.Contains(expected, said);
        Assert.Contains(also, said);
    }

    [Theory]
    [InlineData("steam://rungameid/105600", true)]
    [InlineData("steam://rungameid/105600/extra", false)]
    [InlineData("steam://rungameid/105600\n", false)]
    [InlineData("steam://run/105600//-dev", false)]
    [InlineData("steam://uninstall/105600", false)]
    [InlineData("https://store.steampowered.com/app/105600", false)]
    public void Only_starting_a_game_counts_as_one(string target, bool game) => Assert.Equal(game, PcTools.IsGame(target));

    [Theory]
    [InlineData("https://example.com/a?b=c", true)]
    [InlineData("HTTP://example.com", true)]
    [InlineData("example.com", false)]
    [InlineData("file:///C:/Windows/notepad.exe", false)]
    [InlineData("C:\\Windows\\notepad.exe", false)]
    [InlineData("\\\\server\\share\\a.exe", false)]
    [InlineData("ms-settings:display", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("steam://rungameid/1", false)]
    [InlineData("https://google.com@evil.example/", false)]
    public void Only_web_pages_count_as_links(string address, bool fine)
    {
        if (fine) Assert.StartsWith("http", PcTools.ReadLink(address).AbsoluteUri);
        else Assert.Throws<ArgumentException>(() => PcTools.ReadLink(address));
    }

    [Theory]
    [InlineData("30", 40, false, 30, false)]
    [InlineData("+10", 40, false, 50, false)]
    [InlineData("-15%", 10, false, 0, false)]
    [InlineData("mute", 40, false, 40, true)]
    [InlineData("Unmute", 40, true, 40, false)]
    // Turning it up is asking to hear it, and turning it down isn't.
    [InlineData("+10", 40, true, 50, false)]
    [InlineData("-10", 40, true, 30, true)]
    [InlineData("20", 40, true, 20, false)]
    [InlineData("0", 40, true, 0, true)]
    public void Reads_volumes(string level, int now, bool muted, int percent, bool quiet) => Assert.Equal((percent, quiet), PcTools.ReadVolume(level, now, muted));

    [Fact]
    public async Task Changes_the_volume_and_says_what_it_was()
    {
        Assert.Equal("The volume is 30%. Before, it was 40%.", await DoAsync(Volume("-10")));
        Assert.Equal((30, false), _pc.Volume);
        await Assert.ThrowsAsync<ArgumentException>(() => DoAsync(Volume("loud")));
        _pc.Volume = null;
        Assert.Contains("nothing to play sound on", (await Assert.ThrowsAsync<ArgumentException>(() => DoAsync(Volume("50")))).Message);
    }

    [Fact]
    public async Task Controls_the_one_thats_playing()
    {
        Assert.Contains("Open one", (await Assert.ThrowsAsync<ArgumentException>(() => DoAsync(Music("play")))).Message);

        var (browser, spotify) = (new FakePlayer("Chrome", false), new FakePlayer("Spotify", true));
        _pc.Players.AddRange([browser, spotify]);
        Assert.Contains("already playing", await DoAsync(Music("play")));
        Assert.Contains("\"A song with a line break\"", await DoAsync(Music("next")));
        Assert.Equal("Paused Spotify.", await DoAsync(Music("pause")));
        Assert.Equal("Nothing is playing.", await DoAsync(Music("pause")));
        Assert.Equal(["next", "pause"], spotify.Asked);
        // With nothing playing, it's the one Windows would pick.
        await DoAsync(Music("play"));
        Assert.Equal(["play"], browser.Asked);

        _pc.Players.Clear();
        _pc.Players.Add(new FakePlayer("Stubborn", true, obeys: false));
        await Assert.ThrowsAsync<ArgumentException>(() => DoAsync(Music("pause")));
    }

    [Fact]
    public async Task Tells_how_the_pc_is()
    {
        _pc.Players.Add(new FakePlayer("Spotify", true));
        var status = await DoAsync(Use(PcTools.Status));
        Assert.Contains(DateTime.Now.Year.ToString(), status);
        Assert.Contains("Battery: 80%, plugged in", status);
        Assert.Contains("The volume is 40%.", status);
        Assert.Contains("Spotify: playing \"A song", status);
        (_pc.Battery, _pc.Volume) = (null, null);
        _pc.Players.Clear();
        Assert.Contains("Nothing is playing.", await DoAsync(Use(PcTools.Status)));
    }

    [Fact]
    public async Task Finds_what_was_installed_just_now()
    {
        _pc.JustInstalled.Add(new PcApp("Blender", "b", "blender"));
        await DoAsync(Open("blender"));
        Assert.Equal(["Blender"], _pc.Opened);
    }

    [Fact]
    public async Task Says_where_the_window_went()
    {
        Assert.Contains("in front", await DoAsync(Open("spotify")));
        _pc.Arrival = Arrival.OtherMonitor;
        Assert.Contains("super+shift+left", await DoAsync(Open("spotify")));
        _pc.Arrival = Arrival.NotYet;
        Assert.Contains("no new window", await DoAsync(Visit("https://example.com")));
    }

    [Theory]
    [InlineData("spotify", null)]
    [InlineData("terminal", "Open Terminal? It can run commands.")]
    // By what it really is, whatever the model called it.
    [InlineData("cmd", "Open Command Prompt? It can run commands.")]
    [InlineData("git bash", "Open Git Bash? It can run commands.")]
    // A shortcut that starts a shell behind another name.
    [InlineData("visualizer settings", "Open Visualizer Settings? It can run commands.")]
    [InlineData("python", "Open Python 3.12 (64-bit)? It can run commands.")]
    [InlineData("uninstall foo", "Open Uninstall Foo?")]
    [InlineData("VLC media player - reset preferences and cache files", "Open VLC media player - reset preferences and cache files?")]
    public async Task Asks_before_opening_what_it_would_ask_about_clicking(string name, string? question)
    {
        _ui.Approve = false;
        var model = await RunAsync(Open(name));
        Assert.Equal(question is null ? [] : [question], _ui.Questions);
        Assert.Equal(question is null ? 1 : 0, _pc.Opened.Count);
        Assert.Equal(question is not null, model.Results[0][0].IsError);
    }

    [Fact]
    public async Task One_yes_is_enough_and_only_for_that_app()
    {
        ComputerAction Confirm() => new(ActionKind.Confirm) { Text = "Open Terminal?", Control = "Terminal" };
        await RunAsync(Confirm(), Open("terminal"));
        Assert.Single(_ui.Questions);
        await RunAsync(Confirm(), Open("git bash"));
        Assert.Equal(3, _ui.Questions.Count);
        Assert.Equal(["Terminal", "Git Bash"], _pc.Opened);
    }

    [Theory]
    [InlineData("https://example.com/how-to-delete-a-page", false)]
    [InlineData("https://www.google.com/search?q=buy+a+book", false)]
    [InlineData("https://example.com/report?format=pdf", false)]
    [InlineData("https://example.com/account/delete", true)]
    [InlineData("https://example.com/list?do=unsubscribe&id=4", true)]
    [InlineData("https://example.com/list?q=delete&id=4", false)]
    [InlineData("https://example.com/unsubscribe?u=9", true)]
    [InlineData("https://example.com/me/delete-account", true)]
    [InlineData("https://bsky.app/profile/someone/post/3k", false)]
    [InlineData("https://www.goodreads.com/book/show/5907", false)]
    [InlineData("https://en.wikipedia.org/wiki/Restart", false)]
    [InlineData("https://example.com/list?action=sign-out", true)]
    [InlineData("https://example.com/oauth/authorize?client=1", true)]
    public async Task Asks_before_pages_that_do_something(string address, bool asks)
    {
        await RunAsync(Visit(address));
        Assert.Equal(asks ? 1 : 0, _ui.Questions.Count);
        if (asks) Assert.Contains(address, _ui.Questions[0]);
        Assert.Equal([address], _pc.Opened);
        Assert.Contains(_ui.Statuses, s => s.Text == $"Opening {new Uri(address).Host}");
    }

    [Fact]
    public async Task Show_me_mode_only_lets_it_find_things_out()
    {
        _options.ShowMe = true;
        _pc.Players.Add(new FakePlayer("Spotify", true));
        foreach (var action in new[] { Open("spotify"), Visit("https://example.com"), Volume("10"), Music("pause") })
        {
            Assert.True(action.ChangesThings);
            Assert.True((await RunAsync(action)).Results[0][0].IsError);
        }
        Assert.Empty(_pc.Opened);
        Assert.Equal((40, false), _pc.Volume);
        Assert.Empty(_pc.Players[0].Asked);
        Assert.False((await RunAsync(Use(PcTools.Status))).Results[0][0].IsError);
    }

    [Fact]
    public async Task Waits_while_the_person_has_control()
    {
        var gate = new TaskCompletionSource();
        var model = new FakeConversation(async _ => { await gate.Task; return await Calls(Volume("10"), Open("spotify"))(default); }, Says("ok"));
        var session = new AgentSession(new Pc(_desktop, new PcSystem(_pc)), _ui, _options, () => model);
        var run = session.SubmitAsync("x");
        await _ui.WaitForAsync(AgentPhase.Thinking);
        session.OnUserActivity(UserActivity.Click);
        gate.SetResult();
        await Task.Delay(150);
        Assert.False(run.IsCompleted);
        session.Resume();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.All(model.Results[0], r => Assert.Contains("the user took control", r.Text));
        Assert.Equal((40, false), _pc.Volume);
        Assert.Empty(_pc.Opened);
    }

    [Fact]
    public async Task Leaves_the_screen_alone_unless_something_opened()
    {
        Assert.Null((await RunAsync(Volume("10"))).Screens[0]);
        Assert.NotNull((await RunAsync(Open("spotify"))).Screens[0]);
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
