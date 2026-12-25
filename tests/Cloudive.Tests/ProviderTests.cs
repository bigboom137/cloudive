using System.Text.Json.Nodes;
using Cloudive.Agent;
using Cloudive.Native;
using Cloudive.Providers;

namespace Cloudive.Tests;

/// <summary>Runs whole tasks against a local stand-in for each API and checks what went over the wire.</summary>
public class ProviderTests
{
    private readonly FakeDesktop _desktop = new();
    private readonly FakeUi _ui = new();

    private Task RunAsync(IConversation conversation, string text = "go") =>
        new AgentSession(_desktop, _ui, new AgentOptions(), () => conversation).SubmitAsync(text).WaitAsync(TimeSpan.FromSeconds(20));

    private static ProviderSettings Settings(FakeServer server, Protocol protocol, CoordinateStyle style = CoordinateStyle.Pixels) =>
        new() { Id = "custom", Name = "Test", Protocol = protocol, BaseUrl = server.Url + "/v1", Model = "m", Coordinates = style };

    private static string Claude(string content, string stop = "tool_use") =>
        $$$"""{"id":"msg_1","type":"message","role":"assistant","model":"claude-opus-5-5","content":[{{{content}}}],"stop_reason":"{{{stop}}}","stop_sequence":null,"usage":{"input_tokens":1,"output_tokens":1}}""";

    [Fact]
    public async Task Claude_uses_the_computer_toolset_and_echoes_blocks_unchanged()
    {
        const string thinking = """{"type":"thinking","thinking":"Opening it.","signature":"sig=="}""";
        using var server = new FakeServer(
            Claude(thinking + """
                ,{"type":"tool_use","id":"t1","name":"left_click","toolset_name":"computer","input":{"coordinate":[20,30],"text":"ctrl"}}
                ,{"type":"tool_use","id":"t2","name":"type","toolset_name":"computer","input":{"text":"hello"}}
                """),
            Claude("""{"type":"text","text":"All done."}""", "end_turn"));
        await RunAsync(new AnthropicConversation(server.Url, "k", "claude-opus-5-5", "sys", Speed.Fast));

        Assert.Empty(_ui.Failures);
        Assert.Equal(["Opening it."], _ui.Said);
        Assert.Equal(["All done."], _ui.Answers);
        Assert.Equal(new Px(20, 30), _desktop.Performed[0].At);
        Assert.Equal("ctrl", _desktop.Performed[0].Modifiers);

        var (path, first, headers) = server.Requests[0];
        Assert.Equal("/v1/messages", path);
        Assert.Equal("Bearer k", headers["Authorization"]);
        Assert.Contains("server-side-fallback-2026-07-01", headers["anthropic-beta"]);
        Assert.Equal("default", first!["fallbacks"]!.ToString());
        Assert.Equal("low", first["output_config"]!["effort"]!.ToString());
        Assert.Equal("updates", first["thinking"]!["display"]!.ToString());
        Assert.Equal("""{"type":"computer_toolset_20260801"}""", first["tools"]![0]!.ToJsonString());
        Assert.Equal("image", first["messages"]![0]!["content"]![0]!["type"]!.ToString());

        var messages = server.Requests[1].Body!["messages"]!.AsArray();
        Assert.Equal(3, messages.Count);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(thinking), messages[1]!["content"]![0]));
        Assert.Equal("computer", messages[1]!["content"]![1]!["toolset_name"]!.ToString());
        // The earlier message must be sent again byte for byte, or Claude's reasoning is thrown out.
        Assert.Equal(first["messages"]![0]!.ToJsonString(), messages[0]!.ToJsonString());

        var results = messages[2]!["content"]!.AsArray();
        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.Equal("computer", r!["toolset_name"]!.ToString()));
        Assert.Equal("image", results[1]!["content"]![0]!["type"]!.ToString());
    }

    [Fact]
    public async Task Claude_errors_keep_images_out_of_error_results()
    {
        using var server = new FakeServer(
            Claude("""{"type":"tool_use","id":"t1","name":"left_click","toolset_name":"computer","input":{"coordinate":"oops"}}"""),
            Claude("""{"type":"text","text":"ok"}""", "end_turn"));
        await RunAsync(new AnthropicConversation(server.Url, "k", "claude-opus-5-5", "sys", Speed.Fast));

        Assert.Empty(_ui.Failures);
        var content = server.Requests[1].Body!["messages"]![2]!["content"]!.AsArray();
        Assert.True((bool)content[0]!["is_error"]!);
        Assert.Equal("text", content[0]!["content"]![0]!["type"]!.ToString());
        Assert.Equal("image", content[^1]!["type"]!.ToString());
    }

    [Fact]
    public async Task Claude_drops_optional_features_a_model_rejects()
    {
        using var server = new FakeServer();
        server.Reply("""{"type":"error","error":{"type":"invalid_request_error","message":"fallbacks: not supported"}}""", 400);
        server.Reply(Claude("""{"type":"text","text":"ok"}""", "end_turn"));
        await RunAsync(new AnthropicConversation(server.Url, "k", "claude-opus-5-5", "sys", Speed.Fast));

        Assert.Equal("ok", Assert.Single(_ui.Answers));
        Assert.Null(server.Requests[1].Body!["fallbacks"]);
    }

    [Fact]
    public async Task Claude_refusals_run_nothing()
    {
        using var server = new FakeServer(Claude("""{"type":"tool_use","id":"t1","name":"left_click","toolset_name":"computer","input":{}}""", "refusal"));
        await RunAsync(new AnthropicConversation(server.Url, "k", "claude-opus-5-5", "sys", Speed.Fast));
        Assert.Empty(_desktop.Performed);
        Assert.Contains("declined", Assert.Single(_ui.Failures));
    }

    [Theory]
    [InlineData("claude-opus-5-5", true, true, true)]
    [InlineData("claude-opus-5", true, false, true)]
    [InlineData("claude-sonnet-5", true, false, false)]
    [InlineData("claude-haiku-5-5", true, false, false)]
    [InlineData("claude-haiku-4-5", false, false, false)]
    [InlineData("claude-opus-4-8", true, false, false)]
    [InlineData("something-else", true, false, false)]
    public void Claude_features_by_model(string model, bool effort, bool updates, bool fallbacks) =>
        Assert.Equal(new AnthropicConversation.Features(effort, updates, fallbacks), AnthropicConversation.Features.For(model) with { Binds = false });

    [Fact]
    public async Task OpenAi_sends_reasoning_back_and_attaches_screenshots()
    {
        const string reasoning = """{"type":"reasoning","id":"rs_1","summary":[],"encrypted_content":"abc"}""";
        using var server = new FakeServer(
            $$"""{"status":"completed","output":[{{reasoning}},{"type":"function_call","id":"fc_1","call_id":"c1","name":"computer","arguments":"{\"actions\":[{\"action\":\"click\",\"x\":20,\"y\":30},{\"action\":\"key\",\"text\":\"ctrl+s\"}]}"}]}""",
            """{"status":"completed","output":[{"type":"message","role":"assistant","content":[{"type":"output_text","text":"Saved."}]}]}""");
        await RunAsync(new ResponsesConversation(Settings(server, Protocol.OpenAiResponses), "k", "sys", Speed.Balanced));

        Assert.Empty(_ui.Failures);
        Assert.Equal("Saved.", Assert.Single(_ui.Answers));
        Assert.Equal([ActionKind.Click, ActionKind.Key], _desktop.Performed.Select(a => a.Kind));
        Assert.Equal("Bearer k", server.Requests[0].Headers["Authorization"]);

        var second = server.Requests[1].Body!;
        Assert.False((bool)second["store"]!);
        var input = second["input"]!.AsArray();
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(reasoning), input[1]));
        Assert.Equal("function_call_output", input[3]!["type"]!.ToString());
        Assert.Equal("c1", input[3]!["call_id"]!.ToString());
        Assert.Equal("original", input[4]!["content"]![1]!["detail"]!.ToString());
    }

    [Fact]
    public async Task Chat_completions_maps_the_1000_grid_and_keeps_gemini_signatures()
    {
        using var server = new FakeServer(
            """{"choices":[{"finish_reason":"tool_calls","message":{"role":"assistant","content":null,"tool_calls":[{"id":"c1","type":"function","extra_content":{"google":{"thought_signature":"SIG"}},"function":{"name":"computer","arguments":"{\"actions\":[{\"action\":\"click\",\"x\":500,\"y\":\"250\"},{\"action\":\"screenshot\"}]}"}}]}}]}""",
            """{"choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"Done."}}]}""");
        await RunAsync(new ChatCompletionsConversation(Settings(server, Protocol.ChatCompletions, CoordinateStyle.Grid1000), "", "sys"));

        Assert.Empty(_ui.Failures);
        Assert.Equal(new Px(100, 25), _desktop.Performed[0].At);
        Assert.Null(server.Requests[0].Headers["Authorization"]);

        var messages = server.Requests[1].Body!["messages"]!.AsArray();
        Assert.Equal(["system", "user", "assistant", "tool", "user"], messages.Select(m => m!["role"]!.ToString()));
        Assert.Equal("SIG", messages[2]!["tool_calls"]![0]!["extra_content"]!["google"]!["thought_signature"]!.ToString());
        Assert.Equal("image_url", messages[4]!["content"]![1]!["type"]!.ToString());
    }

    [Fact]
    public async Task Bad_arguments_go_back_to_the_model_instead_of_crashing()
    {
        using var server = new FakeServer(
            """{"choices":[{"message":{"role":"assistant","tool_calls":[{"id":"","function":{"name":"computer","arguments":"{oops"}}]}}]}""",
            """{"choices":[{"message":{"role":"assistant","content":"Sorry."}}]}""");
        await RunAsync(new ChatCompletionsConversation(Settings(server, Protocol.ChatCompletions), "", "sys"));

        var messages = server.Requests[1].Body!["messages"]!.AsArray();
        Assert.Contains("valid JSON", messages[3]!["content"]!.ToString());
        Assert.Equal(messages[2]!["tool_calls"]![0]!["id"]!.ToString(), messages[3]!["tool_call_id"]!.ToString());
        Assert.NotEmpty(messages[3]!["tool_call_id"]!.ToString());
    }

    [Fact]
    public async Task Old_screenshots_are_dropped_on_long_tasks()
    {
        const string click = """{"choices":[{"message":{"role":"assistant","tool_calls":[{"id":"c","function":{"name":"computer","arguments":"{\"actions\":[{\"action\":\"click\",\"x\":1,\"y\":1}]}"}}]}}]}""";
        using var server = new FakeServer([.. Enumerable.Repeat(click, 40), """{"choices":[{"message":{"role":"assistant","content":"ok"}}]}"""]);
        await RunAsync(new ChatCompletionsConversation(Settings(server, Protocol.ChatCompletions), "", "sys"));

        Assert.Empty(_ui.Failures);
        Assert.All(server.Requests, r => Assert.InRange(r.Body!["messages"]!.ToJsonString().Split("\"image_url\":{").Length - 1, 1, 16));
    }

    [Theory]
    [InlineData(401, "rejected the API key")]
    [InlineData(404, "doesn't have that model")]
    [InlineData(400, "bad thing")]
    public async Task Errors_say_what_to_do(int status, string expected)
    {
        using var server = new FakeServer();
        server.Reply("""{"error":{"message":"bad thing"}}""", status);
        await RunAsync(new ChatCompletionsConversation(Settings(server, Protocol.ChatCompletions), "k", "sys"));
        Assert.Contains(expected, Assert.Single(_ui.Failures));
    }

    [Theory]
    [InlineData(400, """{"error":{"message":"This model's maximum context length is 128000 tokens."}}""", "New task")]
    [InlineData(413, "", "New task")]
    [InlineData(429, """{"error":{"code":"insufficient_quota","message":"You exceeded your current quota"}}""", "out of credit. (You")]
    [InlineData(429, """[{"error":{"message":"slow down","details":[{"retryDelay":"300s"}]}}]""", "Try again in 5 minutes")]
    [InlineData(200, """{"error":{"code":401,"message":"No auth"}}""", "rejected the API key")]
    [InlineData(200, """{"choices":[{"finish_reason":"content_filter","message":{"role":"assistant","content":null}}]}""", "declined")]
    public async Task Other_errors_say_what_to_do(int status, string body, string expected)
    {
        using var server = new FakeServer();
        server.Reply(body, status);
        await RunAsync(new ChatCompletionsConversation(Settings(server, Protocol.ChatCompletions), "k", "sys"));
        Assert.Contains(expected, Assert.Single(_ui.Failures));
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task Waits_as_long_as_its_asked_to()
    {
        using var server = new FakeServer();
        server.Reply("""{"error":{"message":"slow down","details":[{"retryDelay":"0.2s"}]}}""", 429);
        server.Reply("""{"choices":[{"message":{"role":"assistant","content":[{"type":"text","text":"In"},{"type":"text","text":"parts."}]}}]}""");
        await RunAsync(new ChatCompletionsConversation(Settings(server, Protocol.ChatCompletions), "k", "sys"));
        Assert.Equal("In\nparts.", Assert.Single(_ui.Answers));
    }

    [Fact]
    public async Task Openai_failures_inside_a_reply_are_failures()
    {
        using var server = new FakeServer("""{"status":"failed","error":{"code":"server_error","message":"It broke."},"output":[]}""");
        await RunAsync(new ResponsesConversation(Settings(server, Protocol.OpenAiResponses), "k", "sys", Speed.Balanced));
        Assert.Contains("It broke.", Assert.Single(_ui.Failures));
    }

    [Fact]
    public async Task An_empty_reply_isnt_sent_back()
    {
        using var server = new FakeServer("""{"choices":[{"finish_reason":"stop","message":{"role":"assistant","content":""}}]}""", """{"choices":[{"message":{"role":"assistant","content":"ok"}}]}""");
        var chat = new ChatCompletionsConversation(Settings(server, Protocol.ChatCompletions), "k", "sys");
        await RunAsync(chat);
        await RunAsync(chat, "again");
        Assert.Equal(["system", "user", "user"], server.Requests[1].Body!["messages"]!.AsArray().Select(m => m!["role"]!.ToString()));

        using var other = new FakeServer(Claude("", "end_turn"), Claude("""{"type":"text","text":"ok"}""", "end_turn"));
        var claude = new AnthropicConversation(other.Url, "k", "claude-opus-5-6", "sys", Speed.Fast);
        await RunAsync(claude);
        await RunAsync(claude, "again");
        Assert.Empty(_ui.Failures);
        Assert.Equal(["user", "user"], other.Requests[1].Body!["messages"]!.AsArray().Select(m => m!["role"]!.ToString()));
    }

    [Fact]
    public async Task Claude_asks_again_when_a_reply_breaks_off()
    {
        const string half = """{"type":"tool_use","id":"t1","name":"open_app","input":{}}""";
        using var server = new FakeServer(Claude(half, "schema_enforcement_failed"), Claude("""{"type":"text","text":"ok"}""", "end_turn"));
        await RunAsync(new AnthropicConversation(server.Url, "k", "claude-opus-5-6", "sys", Speed.Fast));
        Assert.Equal("ok", Assert.Single(_ui.Answers));
        Assert.Equal(server.Requests[0].Body!["messages"]!.ToJsonString(), server.Requests[1].Body!["messages"]!.ToJsonString());

        using var worse = new FakeServer(Claude(half, "schema_enforcement_failed"), Claude(half, "schema_enforcement_failed"));
        await RunAsync(new AnthropicConversation(worse.Url, "k", "claude-opus-5-6", "sys", Speed.Fast));
        Assert.Single(_ui.Failures);
        Assert.Empty(_desktop.Performed);
    }

    [Theory]
    [InlineData("claude-opus-5-6", true)]
    [InlineData("claude-haiku-4-5", false)]
    public async Task Claude_long_tasks_shed_old_screenshots(string model, bool binds)
    {
        const string click = """{"type":"tool_use","id":"t","name":"left_click","toolset_name":"computer","input":{"coordinate":[1,1]}}""";
        using var server = new FakeServer([.. Enumerable.Repeat(Claude(click), 95), Claude("""{"type":"text","text":"ok"}""", "end_turn")]);
        await RunAsync(new AnthropicConversation(server.Url, "k", model, "sys", Speed.Fast));

        Assert.Empty(_ui.Failures);
        static int Images(JsonNode? body) => body!["messages"]!.ToJsonString().Split("\"type\":\"image\"").Length - 1;
        Assert.Equal(90, server.Requests.Max(r => Images(r.Body)));
        var pruned = server.Requests.First(r => r.Body!["messages"]!.ToJsonString().Contains("Old screenshot removed"));
        Assert.Equal(5, Images(pruned.Body));
        // The last message has the newest one.
        Assert.Equal("image", pruned.Body!["messages"]!.AsArray()[^1]!["content"]![0]!["content"]![0]!["type"]!.ToString());
        Assert.Equal("t", pruned.Body["messages"]![2]!["content"]![0]!["tool_use_id"]!.ToString());
        // Newer models turn down reasoning from before a change like this unless they're told to let it go.
        Assert.Equal(binds ? "drop_block" : null, server.Requests[^1].Body!["thinking"]?["block_binding"]?["prefix_mismatch_behavior"]?.ToString());
        Assert.Equal(binds, server.Requests[^1].Headers["anthropic-beta"]!.Contains("thinking-binding-controls-2026-08-01"));
        Assert.Null(server.Requests[0].Body!["thinking"]?["block_binding"]);
    }

    [Theory]
    [InlineData("http://localhost:11434", true)]
    [InlineData("http://192.168.1.20:11434", true)]
    [InlineData("http://100.101.102.103:1234", true)]
    [InlineData("http://mypc:11434", true)]
    [InlineData("https://api.openai.com", false)]
    [InlineData("http://8.8.8.8", false)]
    public void Knows_whats_on_this_network(string address, bool near) => Assert.Equal(near, JsonApi.IsNear(new Uri(address)));

    [Fact]
    public async Task Claude_errors_say_what_to_do_too()
    {
        using var server = new FakeServer();
        server.Reply("""{"type":"error","error":{"type":"authentication_error","message":"invalid x-api-key"}}""", 401);
        await RunAsync(new AnthropicConversation(server.Url, "k", "claude-opus-5-5", "sys", Speed.Fast));
        Assert.Contains("rejected the API key", Assert.Single(_ui.Failures));
    }

    [Fact]
    public async Task Finds_the_ollama_models_that_can_do_the_job()
    {
        using var server = new FakeServer(
            """{"models":[{"name":"llama3.2:3b"},{"name":"qwen3-vl:8b"},{"name":"big:cloud","remote_host":"https://ollama.com:443"},{"name":"broken:latest"},{"name":"old:latest"}]}""",
            """{"capabilities":["completion","tools"]}""", """{"capabilities":["completion","vision","tools","thinking"]}""");
        server.Reply("""{"error":"model not found"}""", 404);
        server.Reply("""{"details":{}}""");
        var ollama = new ProviderSettings { Id = "ollama", Name = "Ollama", Protocol = Protocol.ChatCompletions, BaseUrl = server.Url + "/v1/" };

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var found = await ModelCatalog.ScanOllamaAsync(ollama, "", default);
        // Windows takes two seconds to give up on localhost over IPv6.
        Assert.InRange(clock.ElapsedMilliseconds, 0, 1900);
        Assert.Equal(["qwen3-vl:8b", "old:latest"], found.Usable);
        Assert.Equal(["llama3.2:3b", "broken:latest"], found.Unsuited);
        Assert.Equal(["big:cloud"], found.Online);
        Assert.Equal(["/api/tags", "/api/show", "/api/show", "/api/show", "/api/show"], server.Requests.Select(r => r.Path));
        Assert.Equal("llama3.2:3b", server.Requests[1].Body!["model"]!.ToString());
        Assert.True(found.Has("old") && found.Has("big:cloud"));
        Assert.False(found.Has("qwen3-vl"));
    }

    [Fact]
    public async Task Says_when_ollama_isnt_running()
    {
        string url;
        using (var server = new FakeServer()) url = server.Url;
        var ollama = new ProviderSettings { Id = "ollama", Name = "Ollama", Protocol = Protocol.ChatCompletions, BaseUrl = url + "/v1" };
        Assert.Contains("Is it running?", (await Assert.ThrowsAsync<ProviderException>(() => ModelCatalog.ScanOllamaAsync(ollama, "", default))).Message);
    }

    [Fact]
    public async Task Lists_models()
    {
        using var server = new FakeServer("""{"data":[{"id":"models/b"},{"id":"a"}]}""");
        Assert.Equal(["a", "b"], await ModelCatalog.ListAsync(Settings(server, Protocol.ChatCompletions), "k", default));

        server.Reply("""{"data":[{"type":"model","id":"claude-opus-5-5","display_name":"x","created_at":"2026-01-01T00:00:00Z"}],"has_more":false,"first_id":"a","last_id":"a"}""");
        var claude = new ProviderSettings { Id = "claude", Name = "Claude", Protocol = Protocol.Anthropic, BaseUrl = server.Url };
        Assert.Equal(["claude-opus-5-5"], await ModelCatalog.ListAsync(claude, "k", default));
    }
}
