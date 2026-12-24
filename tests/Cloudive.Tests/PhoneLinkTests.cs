using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Cloudive.Agent;
using Cloudive.Link;
using Cloudive.Native;
using Cloudive.Providers;
using Xunit.Abstractions;

namespace Cloudive.Tests;

/// <summary>Both ends of the link between a phone and this PC, talking to each other. Nothing here is open to the network.</summary>
public sealed class PhoneLinkTests(ITestOutputHelper output) : IDisposable
{
    private readonly FakeUi _ui = new();
    private readonly PhoneLinkSettings _settings = new() { Port = 0 };
    private readonly List<PhoneLink> _links = [];

    private PhoneLink Pc(Func<IEnumerable<string>, IReadOnlyDictionary<string, string>, ILineProcess>? claude = null, PhoneLinkSettings? settings = null)
    {
        var link = new PhoneLink(settings ?? _settings, () => { }) { ListenOn = IPAddress.Loopback, StartClaude = claude, CheckClaude = _ => Task.FromResult("Signed in.") };
        _links.Add(link);
        return link;
    }

    public void Dispose() => _links.ForEach(l => l.Dispose());

    private async Task<PcLink> PairAsync(PhoneLink pc, string name = "Test phone")
    {
        var code = pc.Invite();
        // Only this PC itself, whatever else it says it can be reached at.
        return (await PcLink.PairAsync($"127.0.0.1:{_settings.Port}", code, name, default)) with { Addresses = ["127.0.0.1"] };
    }

    private static PcConversation Conversation(PcLink pc) => new(pc, "sonnet", "sys", Speed.Fast);
    private Task RunAsync(IDesktop desktop, IConversation conversation, string text = "go") =>
        new AgentSession(desktop, _ui, new AgentOptions(), () => conversation).SubmitAsync(text).WaitAsync(TimeSpan.FromSeconds(20));

    [Fact]
    public async Task A_paired_phone_works_through_the_pc()
    {
        var desktop = new FakeDesktop();
        JsonNode? result = null;
        var claude = new ClaudePlanTests.FakeClaudeCode
        {
            OnInput = async (c, _) =>
            {
                c.Say("Tapping it.");
                await Task.Delay(50);
                result = await c.CallAsync("computer", """{"actions":[{"action":"click","x":20,"y":30}]}""");
                c.Say("Done.");
                c.End();
            },
        };
        using var pc = Pc(claude.Start);
        var link = await PairAsync(pc);
        Assert.Equal("Test phone", Assert.Single(_settings.Phones).Name);
        Assert.DoesNotContain(link.Token, _settings.Phones[0].TokenHash);
        // Kept on the phone and read back, as it is there.
        link = PcLink.Read(link.Write())!;
        Assert.Equal(["sonnet", "opus", "haiku", "fable"], (await link.CheckAsync(default)).Models);

        using var conversation = Conversation(link);
        await RunAsync(desktop, conversation);
        Assert.Empty(_ui.Failures);
        Assert.Equal(["Tapping it."], _ui.Said);
        Assert.Equal(["Done."], _ui.Answers);
        Assert.Equal(new Px(20, 30), Assert.Single(desktop.Performed).At);
        Assert.False((bool)result!["isError"]!);
        Assert.Equal("image", result["content"]![1]!["type"]!.ToString());
        Assert.Equal("image", claude.Input[0]["message"]!["content"]![0]!["type"]!.ToString());
        Assert.Equal("WebSearch", claude.Arguments[Array.IndexOf(claude.Arguments, "--tools") + 1]);
        Assert.Equal("sonnet", claude.Arguments[Array.IndexOf(claude.Arguments, "--model") + 1]);
    }

    [Fact]
    public async Task A_code_works_once_and_not_after_wrong_guesses()
    {
        using var pc = Pc();
        var code = pc.Invite();
        var at = $"127.0.0.1:{_settings.Port}";
        await PcLink.PairAsync(at, code.ToLowerInvariant().Replace("-", " "), "One", default);
        Assert.Contains("run out", (await Assert.ThrowsAsync<ProviderException>(() => PcLink.PairAsync(at, code, "Two", default))).Message);

        code = pc.Invite();
        var wrong = code[0] == '2' ? "3" + code[1..] : "2" + code[1..];
        for (var guess = 0; guess < 5; guess++)
            Assert.Contains("isn't the code", (await Assert.ThrowsAsync<ProviderException>(() => PcLink.PairAsync(at, wrong, "Guess", default))).Message);
        Assert.Contains("run out", (await Assert.ThrowsAsync<ProviderException>(() => PcLink.PairAsync(at, code, "Late", default))).Message);
        Assert.Equal("One", Assert.Single(_settings.Phones).Name);
    }

    [Fact]
    public async Task Strangers_and_removed_phones_are_turned_away()
    {
        using var pc = Pc();
        var link = await PairAsync(pc);
        await PairAsync(pc, "Another");
        Assert.Contains("doesn't know this phone", (await Assert.ThrowsAsync<ProviderException>(() => (link with { Token = new string('0', 64) }).CheckAsync(default))).Message);
        // A PC with another certificate never gets to see the token.
        Assert.Contains("Couldn't reach", (await Assert.ThrowsAsync<ProviderException>(() => (link with { Fingerprint = new string('0', 64) }).CheckAsync(default))).Message);

        await link.CheckAsync(default);
        pc.Remove(_settings.Phones[0]);
        Assert.Contains("doesn't know this phone", (await Assert.ThrowsAsync<ProviderException>(() => link.CheckAsync(default))).Message);
    }

    [Fact]
    public async Task Removing_a_phone_ends_what_it_is_doing_and_closes_the_door()
    {
        var claude = new ClaudePlanTests.FakeClaudeCode();
        using var pc = Pc(claude.Start);
        using var conversation = Conversation(await PairAsync(pc));
        var run = RunAsync(new FakeDesktop(), conversation);
        await WaitAsync(() => claude.Input.Count > 0);
        pc.Remove(_settings.Phones[0]);
        await run;
        Assert.Contains("Lost contact", Assert.Single(_ui.Failures));
        await WaitAsync(() => claude.Disposed);
        using var knock = new TcpClient();
        await Assert.ThrowsAnyAsync<SocketException>(() => knock.ConnectAsync(IPAddress.Loopback, _settings.Port));
    }

    [Fact]
    public async Task Only_listens_when_there_is_a_phone_to_listen_for()
    {
        using var pc = Pc();
        pc.Start();
        Assert.Equal(0, _settings.Port);
        pc.Invite();
        var port = _settings.Port;
        Assert.NotEqual(0, port);
        pc.CancelInvitation();
        using var knock = new TcpClient();
        await Assert.ThrowsAnyAsync<SocketException>(() => knock.ConnectAsync(IPAddress.Loopback, port));
    }

    [Fact]
    public async Task Pairing_survives_a_restart_of_the_pc()
    {
        var first = Pc();
        var link = await PairAsync(first);
        first.Dispose();
        Assert.Contains("Couldn't reach", (await Assert.ThrowsAsync<ProviderException>(() => link.CheckAsync(default))).Message);
        using var second = Pc();
        second.Start();
        Assert.Equal("Signed in.", (await link.CheckAsync(default)).Account);
    }

    [Fact]
    public async Task A_new_message_interrupts_claude_on_the_pc()
    {
        var claude = new ClaudePlanTests.FakeClaudeCode
        {
            OnInput = (c, message) =>
            {
                if (message["type"]!.ToString() != "user")
                {
                    c.Say("old news");
                    c.End("interrupted", error: true);
                }
                else if (c.Input.Count > 1)
                {
                    c.Say("New plan.");
                    c.End();
                }
                return Task.CompletedTask;
            },
        };
        using var pc = Pc(claude.Start);
        using var conversation = Conversation(await PairAsync(pc));
        var session = new AgentSession(new FakeDesktop(), _ui, new AgentOptions(), () => conversation);
        var run = session.SubmitAsync("first");
        await WaitAsync(() => claude.Input.Count > 0);
        _ = session.SubmitAsync("second");
        await run.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Empty(_ui.Failures);
        Assert.Equal("New plan.", Assert.Single(_ui.Answers));
        Assert.Equal(["user", "control_request", "user"], claude.Input.Select(i => i["type"]!.ToString()));
    }

    [Fact]
    public async Task Says_what_went_wrong_on_the_pc_and_recovers_from_losing_it()
    {
        var limited = new ClaudePlanTests.FakeClaudeCode { OnInput = (c, _) => { c.End("You've hit your limit. It resets at 3pm.", error: true); return Task.CompletedTask; } };
        var fine = new ClaudePlanTests.FakeClaudeCode { OnInput = (c, _) => { c.Say("Back."); c.End(); return Task.CompletedTask; } };
        var starts = 0;
        var first = Pc((a, e) => (starts++ == 0 ? limited : fine).Start(a, e));
        using var conversation = Conversation(await PairAsync(first));
        await RunAsync(new FakeDesktop(), conversation);
        Assert.Equal("You've hit your limit. It resets at 3pm.", Assert.Single(_ui.Failures));

        first.Dispose();
        _ui.Failures.Clear();
        await RunAsync(new FakeDesktop(), conversation, "hello?");
        Assert.Contains("your PC", Assert.Single(_ui.Failures));
        using var second = Pc(fine.Start);
        second.Start();
        await RunAsync(new FakeDesktop(), conversation, "again");
        Assert.Equal("Back.", Assert.Single(_ui.Answers));
    }

    [Theory]
    [InlineData("--dangerously-skip-permissions", "sys", "computer")]
    [InlineData("sonnet", "--add-dir=C:/", "computer")]
    [InlineData("sonnet", "sys", "Bash,computer")]
    public async Task A_phone_cannot_add_options_to_claude_code(string model, string system, string tool)
    {
        var started = false;
        using var pc = Pc((_, _) => { started = true; throw new IOException(); });
        using var connection = await (await PairAsync(pc)).OpenAsync(default);
        await connection.Link.SendAsync(new JsonObject
        {
            ["do"] = "start", ["model"] = model, ["system"] = system, ["speed"] = "Fast",
            ["tools"] = new JsonArray(new JsonObject { ["name"] = tool, ["description"] = "", ["parameters"] = new JsonObject() }),
        });
        Exception? hungUp = null;
        try { Assert.Null(await connection.Link.ReceiveAsync(1000, default).WaitAsync(TimeSpan.FromSeconds(10))); }
        catch (IOException e) { hungUp = e; }
        output.WriteLine(hungUp?.Message ?? "Hung up.");
        Assert.False(started);
    }

    [Theory]
    [InlineData("k7qm 2xpa", "K7QM2XPA")]
    [InlineData("K7QM-2XP", null)]
    [InlineData("K7QM-2XP0", null)]
    public void Reads_codes_however_they_are_typed(string typed, string? code) => Assert.Equal(code, LinkProtocol.ReadCode(typed));

    private static async Task WaitAsync(Func<bool> until)
    {
        for (var i = 0; !until(); i++)
        {
            Assert.True(i < 200, "Waited too long.");
            await Task.Delay(50);
        }
    }
}
