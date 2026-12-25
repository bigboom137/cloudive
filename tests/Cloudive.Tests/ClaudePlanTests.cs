using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Cloudive.Agent;
using Cloudive.Native;
using Cloudive.Providers;
using Xunit.Abstractions;

namespace Cloudive.Tests;

public class ClaudePlanTests(ITestOutputHelper output)
{
    private readonly FakeUi _ui = new();

    /// <summary>Stands in for Claude Code: a scripted reaction to each line it's sent, and real calls to Cloudive's tools.</summary>
    internal sealed class FakeClaudeCode : ILineProcess
    {
        private static readonly HttpClient Http = new();
        private readonly Channel<string?> _output = Channel.CreateUnbounded<string?>();
        public List<JsonNode> Input { get; } = [];
        public string[] Arguments { get; private set; } = [];
        public IReadOnlyDictionary<string, string> Environment { get; private set; } = null!;
        public Func<FakeClaudeCode, JsonNode, Task> OnInput { get; set; } = (_, _) => Task.CompletedTask;
        public bool Disposed { get; private set; }
        public string LastError => "boom";

        public ILineProcess Start(IEnumerable<string> arguments, IReadOnlyDictionary<string, string> environment)
        {
            (Arguments, Environment) = ([.. arguments], environment);
            return this;
        }

        public string Url => JsonNode.Parse(Arguments[Array.IndexOf(Arguments, "--mcp-config") + 1])!["mcpServers"]!["cloudive"]!["url"]!.ToString();

        public Task WriteLineAsync(string line)
        {
            var message = JsonNode.Parse(line)!;
            Input.Add(message);
            _ = Task.Run(() => OnInput(this, message));
            return Task.CompletedTask;
        }

        public Task<string?> ReadLineAsync() => _output.Reader.ReadAsync().AsTask();
        public void Emit(string? line) => _output.Writer.TryWrite(line);
        public void Say(string text) => Emit($$$"""{"type":"assistant","message":{"id":"m","content":[{"type":"text","text":"{{{text}}}"}]}}""");
        public void Plan(string message, string id) => Emit($$$"""{"type":"assistant","message":{"id":"{{{message}}}","content":[{"type":"tool_use","id":"{{{id}}}","name":"x","input":{}}]}}""");
        public void End(string result = "", bool error = false) => Emit($$"""{"type":"result","subtype":"success","is_error":{{(error ? "true" : "false")}},"result":"{{result}}"}""");

        public async Task<HttpResponseMessage> SendAsync(string body, string? token = null, string? origin = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + (token ?? Environment["CLOUDIVE_TOKEN"]));
            if (origin is not null) request.Headers.Add("Origin", origin);
            return await Http.SendAsync(request);
        }

        public async Task<JsonNode> CallAsync(string tool, string arguments, string id = "t1")
        {
            var response = await SendAsync($$$"""{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"{{{tool}}}","arguments":{{{arguments}}},"_meta":{"claudecode/toolUseId":"{{{id}}}"} } }""");
            return JsonNode.Parse(await response.Content.ReadAsStringAsync())!["result"]!;
        }

        public void Dispose() => Disposed = true;
    }

    private const string ClickAt = """{"actions":[{"action":"click","x":20,"y":30}]}""";

    private static bool IsUser(JsonNode message) => message["type"]!.ToString() == "user";
    private static ClaudePlanConversation Conversation(FakeClaudeCode claude) => new("sonnet", "sys", Speed.Fast, claude.Start);

    [Fact]
    public async Task Carries_out_tool_calls_and_returns_a_screenshot()
    {
        var desktop = new FakeDesktop();
        JsonNode? result = null;
        var claude = new FakeClaudeCode
        {
            OnInput = async (c, _) =>
            {
                c.Say("Clicking it.");
                await Task.Delay(50);
                result = await c.CallAsync("computer", ClickAt);
                c.Say("Done.");
                c.End();
            },
        };
        using var conversation = Conversation(claude);
        await new AgentSession(desktop, _ui, new AgentOptions(), () => conversation).SubmitAsync("go").WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Empty(_ui.Failures);
        Assert.Equal(["Clicking it."], _ui.Said);
        Assert.Equal(["Done."], _ui.Answers);
        Assert.Equal(new Px(20, 30), Assert.Single(desktop.Performed).At);
        Assert.False((bool)result!["isError"]!);
        Assert.Equal("image", result["content"]![1]!["type"]!.ToString());
        Assert.Equal("image", claude.Input[0]["message"]!["content"]![0]!["type"]!.ToString());
    }

    [Fact]
    public async Task Gives_claude_only_cloudives_tools_and_web_search_and_hides_the_token()
    {
        var claude = new FakeClaudeCode { OnInput = (c, _) => { c.End(); return Task.CompletedTask; } };
        using var conversation = Conversation(claude);
        conversation.AddUser("hi", null);
        await conversation.NextAsync(default);

        // Nothing that could read or change this PC, or reach its network.
        Assert.Equal("WebSearch", claude.Arguments[Array.IndexOf(claude.Arguments, "--tools") + 1]);
        Assert.Equal(["mcp__cloudive__computer", "mcp__cloudive__point_at", "mcp__cloudive__wait_for_user", "mcp__cloudive__confirm", .. PcTools.All.Select(t => $"mcp__cloudive__{t.Name}"), "WebSearch"],
            claude.Arguments[Array.IndexOf(claude.Arguments, "--allowedTools") + 1].Split(','));
        Assert.Contains("--strict-mcp-config", claude.Arguments);
        Assert.Contains("--no-session-persistence", claude.Arguments);
        Assert.DoesNotContain(claude.Arguments, a => a.Contains(claude.Environment["CLOUDIVE_TOKEN"]));
    }

    [Fact]
    public async Task Leaves_what_it_said_before_searching_out_of_the_answer()
    {
        var claude = new FakeClaudeCode
        {
            OnInput = (c, _) =>
            {
                c.Say("Let me look that up.");
                c.Emit("""{"type":"assistant","message":{"id":"m","content":[{"type":"tool_use","id":"s1","name":"WebSearch","input":{"query":"q"}}]}}""");
                c.Emit("""{"type":"user","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"s1","content":"results"}]}}""");
                c.Say("It opens at nine.");
                c.End();
                return Task.CompletedTask;
            },
        };
        using var conversation = Conversation(claude);
        var desktop = new FakeDesktop();
        await new AgentSession(desktop, _ui, new AgentOptions(), () => conversation).SubmitAsync("when does it open?").WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("It opens at nine.", Assert.Single(_ui.Answers));
        Assert.Empty(desktop.Performed);
    }

    [Theory]
    [InlineData("claude.ai", "pro", "Claude Pro plan")]
    [InlineData("api_key", null, "billed to that key")]
    [InlineData("api_key_helper", null, "billed to that key")]
    [InlineData("third_party", null, "cloud provider")]
    [InlineData("something_new", null, "Signed in")]
    public void Accepts_every_way_of_signing_in(string method, string? plan, string expected) => Assert.Contains(expected, ClaudeCode.Describe(method, plan));

    [Fact]
    public async Task Tool_server_turns_away_strangers()
    {
        var claude = new FakeClaudeCode { OnInput = (c, _) => { c.End(); return Task.CompletedTask; } };
        using var conversation = Conversation(claude);
        conversation.AddUser("hi", null);
        await conversation.NextAsync(default);

        const string list = """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""";
        Assert.Equal(401, (int)(await claude.SendAsync(list, token: "wrong")).StatusCode);
        Assert.Equal(401, (int)(await claude.SendAsync(list, origin: "https://example.com")).StatusCode);
        var tools = JsonNode.Parse(await (await claude.SendAsync(list)).Content.ReadAsStringAsync())!["result"]!["tools"]!.AsArray();
        Assert.Equal(["computer", "point_at", "wait_for_user", "confirm", "open_app", "open_link", "change_volume", "control_music", "pc_status"], tools.Select(t => t!["name"]!.ToString()));
    }

    [Fact]
    public async Task A_failed_call_cancels_others_planned_with_it()
    {
        var desktop = new FakeDesktop { OnPerform = (_, _) => throw new ArgumentException("missed") };
        JsonNode? second = null;
        var claude = new FakeClaudeCode
        {
            OnInput = async (c, _) =>
            {
                c.Plan("m1", "t1");
                c.Plan("m1", "t2");
                await Task.Delay(50);
                await c.CallAsync("computer", ClickAt, "t1");
                second = await c.CallAsync("computer", ClickAt, "t2");
                c.End();
            },
        };
        using var conversation = Conversation(claude);
        await new AgentSession(desktop, _ui, new AgentOptions(), () => conversation).SubmitAsync("go").WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True((bool)second!["isError"]!);
        Assert.Contains("earlier computer action", second["content"]![0]!["text"]!.ToString());
    }

    [Fact]
    public async Task A_new_message_interrupts_first_and_ignores_the_old_turn()
    {
        var claude = new FakeClaudeCode
        {
            OnInput = (c, message) =>
            {
                if (!IsUser(message))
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
        using var conversation = Conversation(claude);
        var session = new AgentSession(new FakeDesktop(), _ui, new AgentOptions(), () => conversation);
        var run = session.SubmitAsync("first");
        await _ui.WaitForAsync(AgentPhase.Thinking);
        await Task.Delay(150);
        _ = session.SubmitAsync("second");
        await run.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Empty(_ui.Failures);
        Assert.Equal("New plan.", Assert.Single(_ui.Answers));
        Assert.Equal(["user", "control_request", "user"], claude.Input.Select(i => i["type"]!.ToString()));
    }

    [Fact]
    public async Task Says_when_the_plan_limit_is_reached()
    {
        var claude = new FakeClaudeCode { OnInput = (c, _) => { c.End("You've hit your limit. It resets at 3pm.", error: true); return Task.CompletedTask; } };
        using var conversation = Conversation(claude);
        await new AgentSession(new FakeDesktop(), _ui, new AgentOptions(), () => conversation).SubmitAsync("go").WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("You've hit your limit. It resets at 3pm.", Assert.Single(_ui.Failures));
    }

    [Fact]
    public async Task Recovers_after_claude_code_crashes()
    {
        var first = new FakeClaudeCode { OnInput = (c, _) => { c.Emit(null); return Task.CompletedTask; } };
        var second = new FakeClaudeCode { OnInput = (c, _) => { c.Say("Back."); c.End(); return Task.CompletedTask; } };
        var starts = 0;
        using var conversation = new ClaudePlanConversation("sonnet", "sys", Speed.Fast, (a, e) => (starts++ == 0 ? first : second).Start(a, e));
        var session = new AgentSession(new FakeDesktop(), _ui, new AgentOptions(), () => conversation);
        await session.SubmitAsync("go").WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("boom", Assert.Single(_ui.Failures));
        Assert.True(first.Disposed);
        await session.SubmitAsync("again").WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("Back.", Assert.Single(_ui.Answers));
    }

    [Fact]
    public async Task Never_starts_on_something_already_called_off()
    {
        var starts = 0;
        var conversation = new ClaudePlanConversation("sonnet", "sys", Speed.Fast, (a, e) => { starts++; return new FakeClaudeCode().Start(a, e); });
        conversation.AddUser("hi", null);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => conversation.NextAsync(new CancellationToken(canceled: true)));
        Assert.Equal(0, starts);

        // Forgotten while it was starting.
        var late = new FakeClaudeCode();
        conversation = new ClaudePlanConversation("sonnet", "sys", Speed.Fast, (a, e) => { conversation.Dispose(); return late.Start(a, e); });
        conversation.AddUser("hi", null);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => conversation.NextAsync(default));
        Assert.True(late.Disposed);
    }

    /// <summary>A pipe that has broken, and whose other end is only noticed to be gone a moment later.</summary>
    private sealed class Broken : ILineProcess
    {
        private readonly TaskCompletionSource<string?> _gone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string LastError => "";
        public Task WriteLineAsync(string line) => throw new IOException("The pipe is being closed.");
        public Task<string?> ReadLineAsync() => _gone.Task;
        public void Dispose() => _gone.TrySetResult(null);
    }

    [Fact]
    public async Task The_end_of_one_run_isnt_taken_for_the_end_of_the_next()
    {
        var second = new FakeClaudeCode { OnInput = async (c, _) => { await Task.Delay(100); c.Say("Back."); c.End(); } };
        var starts = 0;
        using var conversation = new ClaudePlanConversation("sonnet", "sys", Speed.Fast, (a, e) => starts++ == 0 ? new Broken() : second.Start(a, e));
        var session = new AgentSession(new FakeDesktop(), _ui, new AgentOptions(), () => conversation);
        await session.SubmitAsync("go").WaitAsync(TimeSpan.FromSeconds(10));
        await session.SubmitAsync("again").WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("Lost contact", Assert.Single(_ui.Failures));
        Assert.Equal("Back.", Assert.Single(_ui.Answers));
    }

    [Theory]
    [InlineData("Invalid API key · Please run /login", "sign in there")]
    [InlineData("Prompt is too long", "New task")]
    [InlineData("You've hit your limit. It resets at 3pm.", "You've hit your limit. It resets at 3pm.")]
    public void Puts_claude_codes_errors_in_words_that_help_here(string error, string expected) => Assert.Contains(expected, ClaudePlanConversation.Explain(error));

    /// <summary>
    /// A real run on the plan Claude Code is signed in with, set off by CLOUDIVE_PLAN=1. It uses a little of the
    /// plan's limits. The screen is a drawing, so nothing touches the real desktop.
    /// </summary>
    [Fact]
    public async Task Real_claude_fills_in_a_drawn_form()
    {
        if (Environment.GetEnvironmentVariable("CLOUDIVE_PLAN") != "1") return;
        output.WriteLine(await ClaudeCode.CheckAsync(default));

        var desktop = new DrawnDesktop(output);
        using var conversation = new ClaudePlanConversation("sonnet", Prompts.System(""), Speed.Fast);
        var session = new AgentSession(desktop, _ui, new AgentOptions { MaxSteps = 12 }, () => conversation);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        await session.SubmitAsync("Put Ada in the first name field, tick the newsletter box, then save the form.").WaitAsync(TimeSpan.FromMinutes(3));
        output.WriteLine($"Task: {clock.Elapsed.TotalSeconds:F1}s. Said: {string.Join(" / ", _ui.Said)} Answer: {string.Join(" / ", _ui.Answers)} Failures: {string.Join(" / ", _ui.Failures)}");
        Assert.Empty(_ui.Failures);
        Assert.Equal(("Ada", true, true), (desktop.Name, desktop.Ticked, desktop.Saved));

        // Interrupt a real reply, then check that it still knows what happened earlier.
        clock.Restart();
        _ui.Said.Clear();
        _ui.Answers.Clear();
        var run = session.SubmitAsync("Describe everything on the screen in detail.");
        await Task.Delay(1500);
        _ = session.SubmitAsync("Never mind that. Without using any tools, which first name did you type earlier? One word.");
        await run.WaitAsync(TimeSpan.FromMinutes(2));
        output.WriteLine($"Redirect: {clock.Elapsed.TotalSeconds:F1}s. Said: {string.Join(" / ", _ui.Said)} Answer: {string.Join(" / ", _ui.Answers)} Failures: {string.Join(" / ", _ui.Failures)}");
        Assert.Empty(_ui.Failures);
        Assert.Contains("Ada", Assert.Single(_ui.Answers));
    }

    /// <summary>A pretend screen with a small form on it, which reacts to clicks and typing.</summary>
    private sealed class DrawnDesktop(ITestOutputHelper output) : IDesktop
    {
        private static readonly Rectangle Box = new(640, 330, 260, 30), Tick = new(640, 392, 16, 16), Save = new(812, 440, 88, 32);
        private bool _focused;
        public string Name { get; private set; } = "";
        public bool Ticked { get; private set; }
        public bool Saved { get; private set; }

        public ScreenView View { get; } = new(new Rectangle(0, 0, 1568, 882), 1568);
        public Px Cursor => new(0, 0);
        public void SelectScreen() { }
        public void ReleaseAll() { }
        public Task<Shot> CaptureAsync(CancellationToken ct) => Task.FromResult(Capture());
        public Task<Shot> CaptureSettledAsync(CancellationToken ct) => CaptureAsync(ct);
        public Task<Shot> CaptureCloseUpAsync(Px a, Px b, CancellationToken ct) => throw new ArgumentException("There's no zoom here.");
        public Task<ActionTarget> InspectAsync(ComputerAction action) => Task.FromResult(new ActionTarget("form", ""));

        public Task PerformAsync(ComputerAction action, Speed speed, CancellationToken ct)
        {
            output.WriteLine($"{action.Kind} {action.At} {action.Text}");
            if (action is { Kind: ActionKind.Click, At: { } p })
            {
                _focused = Box.Contains(p.X, p.Y);
                if (Rectangle.Inflate(Tick, 4, 4).Contains(p.X, p.Y) || new Rectangle(Tick.Right, Tick.Y - 4, 170, 24).Contains(p.X, p.Y)) Ticked = !Ticked;
                if (Save.Contains(p.X, p.Y)) Saved = true;
            }
            if (action.Kind == ActionKind.Type && _focused) Name += action.Text;
            return Task.CompletedTask;
        }

        public Shot Capture()
        {
            using var bitmap = new Bitmap(1568, 882, PixelFormat.Format24bppRgb);
            using var g = Graphics.FromImage(bitmap);
            using var font = new Font("Segoe UI", 11);
            g.Clear(Color.SteelBlue);
            g.FillRectangle(Brushes.White, 600, 250, 340, 260);
            g.DrawString("Sign-up form", font, Brushes.Black, 612, 262);
            g.DrawString("First name", font, Brushes.Black, 636, 306);
            g.DrawRectangle(_focused ? Pens.Blue : Pens.Gray, Box);
            g.DrawString(Name, font, Brushes.Black, Box.X + 4, Box.Y + 4);
            g.DrawRectangle(Pens.Black, Tick);
            if (Ticked) g.DrawString("✓", font, Brushes.Black, Tick.X - 2, Tick.Y - 4);
            g.DrawString("Send me the newsletter", font, Brushes.Black, Tick.Right + 6, Tick.Y - 3);
            g.FillRectangle(Brushes.LightGray, Save);
            g.DrawString("Save", font, Brushes.Black, Save.X + 24, Save.Y + 5);
            if (Saved) g.DrawString("Saved!", font, Brushes.Green, 640, 446);
            using var stream = new MemoryStream();
            bitmap.Save(stream, ImageFormat.Png);
            return new Shot(stream.ToArray(), "image/png", 1568, 882);
        }
    }
}
