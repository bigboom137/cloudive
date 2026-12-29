using System.Collections.Concurrent;
using System.Drawing;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Cloudive.Native;
using Monitor = Cloudive.Native.Monitor;

namespace Cloudive.Tests;

public class HyprlandTests
{
    /// <summary>Stands in for Hyprland: answers on the same two sockets, and keeps what it was asked.</summary>
    private sealed class FakeHyprland : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("hypr");
        private readonly Socket _asks = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified), _events = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        private readonly TaskCompletionSource<Socket> _listener = new();
        public ConcurrentQueue<string> Asked { get; } = new();
        public Func<string, string> Answer { get; set; }
        public string Folder => _folder.FullName;

        public FakeHyprland(Func<string, string> answer)
        {
            Answer = answer;
            _asks.Bind(new UnixDomainSocketEndPoint(Path.Combine(Folder, ".socket.sock")));
            _asks.Listen();
            _events.Bind(new UnixDomainSocketEndPoint(Path.Combine(Folder, ".socket2.sock")));
            _events.Listen();
            // Threads of their own, so that tests that keep the others busy can't hold up an answer.
            new Thread(AnswerAll) { IsBackground = true }.Start();
            new Thread(() => { try { _listener.SetResult(_events.Accept()); } catch (Exception e) when (e is SocketException or ObjectDisposedException) { } }) { IsBackground = true }.Start();
        }

        private void AnswerAll()
        {
            var buffer = new byte[4096];
            while (true)
            {
                Socket one;
                try { one = _asks.Accept(); }
                catch (Exception e) when (e is SocketException or ObjectDisposedException) { return; }
                using (one)
                {
                    var request = Encoding.UTF8.GetString(buffer, 0, one.Receive(buffer));
                    Asked.Enqueue(request);
                    var answer = Encoding.UTF8.GetBytes(Answer(request));
                    // In two pieces, as long answers come.
                    one.Send(answer, answer.Length / 2, SocketFlags.None);
                    Thread.Sleep(1);
                    one.Send(answer, answer.Length / 2, answer.Length - answer.Length / 2, SocketFlags.None);
                    // Windows sometimes doesn't tell the other side about this if it comes right after the last piece.
                    Thread.Sleep(5);
                    one.Shutdown(SocketShutdown.Send);
                }
            }
        }

        public async Task TellAsync(string happened) => await (await _listener.Task.WaitAsync(TimeSpan.FromSeconds(5))).SendAsync(Encoding.UTF8.GetBytes(happened));

        public void Dispose()
        {
            _asks.Dispose();
            _events.Dispose();
            if (_listener.Task.IsCompletedSuccessfully) _listener.Task.Result.Dispose();
            _folder.Delete(recursive: true);
        }
    }

    private static string Screen(string name, int x, int y, int width, int height, string scale = "1.00", int transform = 0, int workspace = 1, int special = 0) => $$"""
        {"id":0,"name":"{{name}}","description":"Dell Inc. DELL U2720Q","width":{{width}},"height":{{height}},"refreshRate":59.99700,"x":{{x}},"y":{{y}},
        "activeWorkspace":{"id":{{workspace}},"name":"{{workspace}}"},"specialWorkspace":{"id":{{special}},"name":""},"reserved":[0,30,0,0],"scale":{{scale}},"transform":{{transform}},"focused":true,"dpmsStatus":true}
        """;

    private static Monitor Read(string screen) => Hyprland.ReadMonitors(JsonNode.Parse($"[{screen}]")).Single();

    [Theory]
    [InlineData(3840, 2160, "1.50", 0, 2560, 1440)]
    [InlineData(1920, 1080, "1.00", 0, 1920, 1080)]
    // Hyprland rounds what it says about the scale, so this doesn't come out even.
    [InlineData(2880, 1800, "1.67", 0, 1725, 1078)]
    // Standing on its side, whichever side that is, it's as wide as it was tall.
    [InlineData(3840, 2160, "2.00", 1, 1080, 1920)]
    [InlineData(3840, 2160, "2.00", 2, 1920, 1080)]
    [InlineData(3840, 2160, "2.00", 3, 1080, 1920)]
    [InlineData(3840, 2160, "2.00", 4, 1920, 1080)]
    [InlineData(3840, 2160, "2.00", 5, 1080, 1920)]
    [InlineData(3840, 2160, "2.00", 7, 1080, 1920)]
    public void Monitors_are_as_large_as_windows_see_them(int width, int height, string scale, int transform, int wide, int tall)
    {
        var monitor = Read(Screen("DP-1", -100, 200, width, height, scale, transform));
        Assert.Equal(new Rectangle(-100, 200, wide, tall), monitor.Bounds);
        Assert.Equal(("DP-1", transform, true, "1", ""), (monitor.Name, monitor.Turned, monitor.Focused, monitor.Workspace, monitor.SpecialWorkspace));
    }

    /// <summary>Since 0.57, only ordinary workspaces have a number. Before that, all did, and 0 meant that there was none.</summary>
    [Theory]
    [InlineData("""{"id":2,"name":"mail"}""", """{"id":-98,"name":"special:music"}""", """{"id":-98,"name":"special:music"}""", "scratchpad")]
    [InlineData("""{"id":2,"name":"mail"}""", """{"id":0,"name":""}""", """{"id":-98,"name":"special:music"}""", "tiled")]
    // The one without a name of its own.
    [InlineData("""{"id":1,"name":"1"}""", """{"id":-99,"name":"special:special"}""", """{"id":-99,"name":"special:special"}""", "scratchpad")]
    [InlineData("""{"address":"2","id":2,"type":"normal","name":"2"}""", """{"address":"special:music","type":"special","name":"music"}""", """{"address":"special:music","type":"special","name":"music"}""", "scratchpad")]
    [InlineData("""{"address":"2","id":2,"type":"normal","name":"2"}""", """{"address":"","type":"","name":""}""", """{"address":"special:music","type":"special","name":"music"}""", "tiled")]
    public void Knows_which_workspaces_are_shown_in_any_version(string active, string special, string theirs, string expected)
    {
        static JsonObject Changed(string about, string part, string to)
        {
            var changed = JsonNode.Parse(about)!.AsObject();
            changed[part] = JsonNode.Parse(to);
            return changed;
        }
        var monitor = Hyprland.ReadMonitors(new JsonArray(Changed(Changed(Screen("DP-1", 0, 0, 1000, 1000), "activeWorkspace", active).ToJsonString(), "specialWorkspace", special))).Single();
        // Both are where the click is, but the scratchpad is only there to click while it's open.
        var tiled = Hyprland.ReadClient(Changed(Window("tiled"), "workspace", active)) with { Bounds = All, Floating = false };
        var scratchpad = Hyprland.ReadClient(Changed(Window("scratchpad", recent: 1), "workspace", theirs)) with { Bounds = Middle };
        Assert.Equal(expected, Hyprland.At(new Px(500, 500), [tiled, scratchpad], [monitor])!.Address);
    }

    [Fact]
    public void No_monitors_is_not_an_error()
    {
        Assert.Empty(Hyprland.ReadMonitors(null));
        Assert.Empty(Hyprland.ReadMonitors(JsonNode.Parse("[]")));
        Assert.Empty(Hyprland.ReadMonitors(JsonNode.Parse("{}")));
    }

    private static string Window(string address, int process = 4242, int fullscreen = 0, int recent = 0, string about = "") => $$"""
        {"address":"{{address}}","mapped":true,"hidden":false,"at":[12,-42],"size":[1200,800],"workspace":{"id":-98,"name":"special:music"},"floating":true,"pinned":false,"monitor":0,
        "class":"org.gnome.Nautilus","title":"Downloads – “new”","initialClass":"nautilus","initialTitle":"","pid":{{process}},"xwayland":false,"fullscreen":{{fullscreen}},"fullscreenClient":0,"grouped":[],"tags":[],"swallowing":"0x0","focusHistoryID":{{recent}}{{about}}}
        """;

    [Theory]
    [InlineData(0, false)]
    // Only filling the space between the bars, which doesn't cover windows that float.
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public void Reads_a_window(int fullscreen, bool fills)
    {
        var window = Hyprland.ReadClient(JsonNode.Parse(Window("0x5581a2", fullscreen: fullscreen, recent: 3))!.AsObject());
        Assert.Equal(new Client("0x5581a2", "org.gnome.Nautilus", "nautilus", "Downloads – “new”", 4242, new Rectangle(12, -42, 1200, 800), true, false, fills, "-98", 3, false), window);
        Assert.False(window.Ours);
    }

    private static Client At(string name, Rectangle bounds, bool floating = false, bool pinned = false, bool fullscreen = false, string workspace = "1", int recent = 0) =>
        new(name, name, name, name, 1, bounds, floating, pinned, fullscreen, workspace, recent, false);

    private static readonly Monitor Left = new("DP-1", new Rectangle(0, 0, 1000, 1000), 1, 0, true, "1", ""), Right = new("DP-2", new Rectangle(1000, 0, 1000, 1000), 1, 0, false, "2", "");
    private static readonly Rectangle All = new(0, 0, 1000, 1000), Middle = new(400, 400, 200, 200);

    private static string? Hit(int x, int y, IReadOnlyList<Monitor> monitors, params Client[] windows) => Hyprland.At(new Px(x, y), windows, monitors)?.Address;

    [Fact]
    public void A_click_lands_in_the_window_on_top()
    {
        Assert.Equal("floats", Hit(500, 500, [Left], At("tiled", All), At("floats", Middle, floating: true, recent: 4)));
        Assert.Equal("tiled", Hit(399, 500, [Left], At("tiled", All), At("floats", Middle, floating: true)));
        // The edge is the first pixel that's outside.
        Assert.Equal("tiled", Hit(600, 500, [Left], At("tiled", All), At("floats", Middle, floating: true)));
        Assert.Equal("game", Hit(500, 500, [Left], At("game", All, fullscreen: true, recent: 1), At("floats", Middle, floating: true)));
        Assert.Equal("video", Hit(500, 500, [Left], At("game", All, fullscreen: true), At("video", Middle, floating: true, pinned: true, recent: 9)));
        // Hyprland lists them from the bottom to the top. Having had the keyboard last, such as because the mouse went over it, doesn't raise one.
        Assert.Equal("top", Hit(500, 500, [Left], At("below", Middle, floating: true, recent: 0), At("top", Middle, floating: true, recent: 5)));
        Assert.Null(Hit(100, 100, [Left], At("floats", Middle, floating: true)));
        Assert.Null(Hit(5000, 100, [Left], At("tiled", All)));
    }

    [Fact]
    public void What_floats_over_a_full_screen_window_gets_the_click()
    {
        Client game = At("game", All, fullscreen: true), over = At("over", Middle, floating: true, recent: 3);
        Assert.Equal("over", Hit(500, 500, [Left], over with { OverFullscreen = true }, game));
        Assert.Equal("game", Hit(500, 500, [Left], over with { OverFullscreen = false }, game));
        // Before 0.57, Hyprland doesn't say. Then it's the one that mustn't be clicked.
        Assert.Equal("over", Hit(500, 500, [Left], over with { Process = Environment.ProcessId }, game));
        Assert.Equal("game", Hit(500, 500, [Left], over, game));
    }

    [Fact]
    public void Finds_what_is_on_top_of_the_windows()
    {
        var layers = JsonNode.Parse("""
            {"DP-1":{"levels":{"0":[{"x":0,"y":0,"w":1000,"h":1000,"namespace":"wallpaper","pid":5}],"1":[],
             "2":[{"x":0,"y":0,"w":1000,"h":30,"namespace":"waybar","pid":6}],
             "3":[{"x":200,"y":200,"w":600,"h":600,"namespace":"logout_dialog","pid":7},{"x":300,"y":0,"w":400,"h":400,"namespace":"cloudive-bar","pid":4711}]}}}
            """.Replace("4711", $"{Environment.ProcessId}"));
        string? Over(int x, int y) => Hyprland.ReadOver(layers, [Left, Right], new Px(x, y))?.Class;
        Assert.Equal("waybar", Over(10, 10));
        Assert.Equal("logout_dialog", Over(500, 500));
        // Cloudive's own lets clicks through while the AI is at work.
        Assert.Equal("logout_dialog", Over(350, 350));
        Assert.Null(Over(100, 100));
        Assert.Null(Over(1500, 10));
    }

    [Fact]
    public void Windows_on_other_workspaces_are_not_clicked()
    {
        Assert.Null(Hit(500, 500, [Left], At("elsewhere", All, workspace: "3")));
        // Shown on the monitor next to it, and reaching into this one.
        Assert.Equal("here", Hit(900, 500, [Left, Right], At("here", All), At("other", new Rectangle(800, 0, 900, 900), floating: true, workspace: "2")));
        // Pinned ones come along to every workspace.
        Assert.Equal("video", Hit(500, 500, [Left], At("video", All, floating: true, pinned: true, workspace: "7")));
    }

    [Fact]
    public void A_scratchpad_covers_what_is_under_it_while_its_open()
    {
        Client under = At("under", All, floating: true), music = At("music", Middle, workspace: "special:music", recent: 1);
        Assert.Equal("music", Hit(500, 500, [Left with { SpecialWorkspace = "special:music" }], under, music));
        Assert.Equal("under", Hit(100, 100, [Left with { SpecialWorkspace = "special:music" }], under, music));
        Assert.Equal("under", Hit(500, 500, [Left], under, music));
    }

    [Theory]
    [InlineData(false, LinuxKeys.Control, "space", false, "keyword bindd CTRL,space,Cloudive: talk,global,cloudive:talk")]
    [InlineData(false, LinuxKeys.Control | LinuxKeys.Shift, "space", false, "keyword bindd SHIFT CTRL,space,Cloudive: talk,global,cloudive:talk")]
    [InlineData(false, 0u, "Escape", true, "keyword bindnud ,Escape,Cloudive: talk,global,cloudive:talk")]
    [InlineData(true, LinuxKeys.Super | LinuxKeys.Alt, "j", false, """eval hl.bind("ALT + SUPER + j", hl.dsp.global("cloudive:talk"), { description = "Cloudive: talk" })""")]
    [InlineData(true, 0u, "Escape", true, """eval hl.bind("Escape", hl.dsp.global("cloudive:talk"), { description = "Cloudive: talk", non_consuming = true, submap_universal = true })""")]
    public void Asks_for_shortcuts_the_way_that_version_wants(bool lua, uint modifiers, string key, bool shares, string expected) =>
        Assert.Equal(expected, Hyprland.BindRequest(lua, modifiers, key, "talk", shares));

    private static string Usual(string request) => request switch { "j/activewindow" => "{}", "j/binds" => "[]", _ => "ok" };

    [Theory]
    [InlineData("ok", "eval hl.bind(\"CTRL + space\"", "eval hl.unbind(\"CTRL + space\")")]
    // What a version that has never heard of Lua says.
    [InlineData("unknown request", "keyword bindd CTRL,space,", "keyword unbind CTRL,space")]
    public void Finds_out_which_kind_of_settings_it_has(string toLua, string bind, string unbind)
    {
        using var server = new FakeHyprland(request => request.StartsWith("eval local") ? toLua : Usual(request));
        using var hyprland = new Hyprland(server.Folder);
        Assert.True(hyprland.Bind(LinuxKeys.Control, "space", "talk"));
        Assert.StartsWith(bind, server.Asked.Last());
        hyprland.Unbind(LinuxKeys.Control, "space");
        Assert.Equal(unbind, server.Asked.Last());
        // Once is enough.
        Assert.Single(server.Asked, request => request.StartsWith("eval local"));
    }

    [Theory]
    [InlineData("""{"modmask":4,"submap":"","key":"Space","description":"Open the launcher"}""", false, false)]
    // A bind doesn't have to say what it's for.
    [InlineData("""{"modmask":4,"submap":"","key":"space"}""", false, false)]
    // Left behind when Cloudive was ended by force.
    [InlineData("""{"modmask":4,"submap":"","key":"space","description":"Cloudive: talk"}""", true, true)]
    [InlineData("""{"modmask":5,"submap":"","key":"space","description":"Open the launcher"}""", true, false)]
    // Only counts while that set of shortcuts is on.
    [InlineData("""{"modmask":4,"submap":"resize","key":"space","description":""}""", true, false)]
    public void Leaves_shortcuts_the_person_already_has_alone(string there, bool works, bool replaces)
    {
        using var server = new FakeHyprland(request => request == "j/binds" ? $"[{there}]" : Usual(request));
        using var hyprland = new Hyprland(server.Folder);
        Assert.Equal(works, hyprland.Bind(LinuxKeys.Control, "space", "talk"));
        Assert.Equal(works, server.Asked.Any(request => request.StartsWith("eval hl.bind")));
        Assert.Equal(replaces, server.Asked.Any(request => request.StartsWith("eval hl.unbind")));
    }

    [Fact]
    public async Task Settings_that_are_read_again_can_be_of_the_other_kind()
    {
        var lua = false;
        using var server = new FakeHyprland(request => request.StartsWith("eval local") ? lua ? "ok" : "unknown request" : Usual(request));
        using var hyprland = new Hyprland(server.Folder);
        var reloaded = new TaskCompletionSource();
        hyprland.Reloaded += () => reloaded.TrySetResult();
        hyprland.Bind(LinuxKeys.Control, "space", "talk");
        Assert.StartsWith("keyword", server.Asked.Last());
        lua = true;
        // Together with something else, and in pieces.
        await server.TellAsync("workspace>>2\nconfigrel");
        await Task.Delay(20);
        await server.TellAsync("oaded>>\n");
        await reloaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
        hyprland.Bind(LinuxKeys.Control, "space", "talk");
        Assert.StartsWith("eval hl.bind", server.Asked.Last());
    }

    [Fact]
    public async Task Gives_the_keyboard_back_to_the_window_that_had_it()
    {
        const string Showing = """[{"name":"DP-1","x":0,"y":0,"width":1920,"height":1080,"scale":1,"transform":0,"focused":true,"activeWorkspace":{"id":-98},"specialWorkspace":{"id":0}}]""";
        var (active, clients, monitors) = (Window("0xaaa"), $"[{Window("0xaaa")},{Window("0xbbb")}]", Showing);
        using var server = new FakeHyprland(_ => "ok");
        server.Answer = request =>
        {
            // What was asked for has the keyboard from then on.
            if (request.Contains("address:")) active = Window(request.Split("address:")[1][..5]);
            return request switch { "j/activewindow" => active, "j/clients" => clients, "j/monitors" => monitors, _ => "ok" };
        };
        using var hyprland = new Hyprland(server.Folder);
        IEnumerable<string> Focused() => server.Asked.Where(request => request.StartsWith("dispatch"));
        // It never lost it.
        Assert.True(hyprland.Restore());
        Assert.Empty(Focused());

        active = Window("0xbbb");
        var before = server.Asked.Count;
        await server.TellAsync("activewindowv2>>bbb\n");
        for (var i = 0; i < 500 && server.Asked.Count == before; i++) await Task.Delay(10);
        // The answer to that still has to get there.
        await Task.Delay(300);
        active = Window("0xccc", Environment.ProcessId);
        Assert.True(hyprland.Restore());
        Assert.Equal("""dispatch hl.dsp.focus({ window = "address:0xbbb" })""", Assert.Single(Focused()));

        // That one has been closed, so it goes to another that's showing.
        (active, clients) = (Window("0xccc", Environment.ProcessId), $"[{Window("0xaaa")}]");
        Assert.True(hyprland.Restore());
        Assert.Contains("0xaaa", Focused().Last());

        // Hyprland would go to the workspace that one is on.
        (active, monitors) = (Window("0xccc", Environment.ProcessId), Showing.Replace("-98", "4"));
        Assert.False(hyprland.Restore());
        Assert.Equal(2, Focused().Count());
    }

    [Fact]
    public void Leaves_out_windows_that_cannot_be_seen()
    {
        using var server = new FakeHyprland(request => request switch
        {
            "j/activewindow" => "{}",
            _ => $"[{Window("0x1")},{Window("0x2").Replace("\"hidden\":false", "\"hidden\":true")},{Window("0x3").Replace("\"mapped\":true", "\"mapped\":false")}]",
        });
        using var hyprland = new Hyprland(server.Folder);
        Assert.Null(hyprland.Active());
        Assert.Equal("0x1", Assert.Single(hyprland.Clients()).Address);
    }

    [Fact]
    public void Trouble_says_so_in_one_way()
    {
        using var server = new FakeHyprland(_ => "{}");
        using var hyprland = new Hyprland(server.Folder);
        server.Answer = _ => "unknown request";
        Assert.Throws<InvalidOperationException>(hyprland.Monitors);
        Assert.Throws<InvalidOperationException>(() => new Hyprland(Path.Combine(server.Folder, "gone")));
    }
}
