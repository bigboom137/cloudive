using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Cloudive.Agent;
using Cloudive.Native;

namespace Cloudive.Providers;

/// <summary>
/// Claude, through the person's own Claude Code and however they're signed in to it. Claude Code runs its own loop and
/// calls Cloudive's tools, so this turns that inside out: each tool call it makes becomes the next turn here, and
/// the call is left waiting until the result is ready.
/// </summary>
internal sealed class ClaudePlanConversation : IConversation, IDisposable
{
    private const string Server = "cloudive";
    /// <summary>The one tool of Claude Code's own that it gets. The search happens at Anthropic, so it can't get at this PC or its network, which opening pages from here could.</summary>
    private const string Search = "WebSearch";
    private const string SkippedAfterFailure = "Not executed: an earlier computer action in this turn failed.";

    private abstract record Event;
    private sealed record Said(string Text) : Event;
    /// <summary>It's looking something up, and what it said about that isn't part of the answer.</summary>
    private sealed record Searched : Event;
    private sealed record Called(ToolServer.Call Call) : Event;
    private sealed record Ended(string? Error) : Event;
    private sealed record Exited : Event;

    private readonly string _model, _system;
    private readonly Speed _speed;
    private readonly Func<IEnumerable<string>, IReadOnlyDictionary<string, string>, ILineProcess> _start;
    /// <summary>Each run of Claude Code gets a new one, so that nothing is taken to come from the next when an earlier one ends.</summary>
    private Channel<Event> _events = Channel.CreateUnbounded<Event>();
    private readonly ConcurrentDictionary<string, string> _messageOfCall = new();
    private readonly Dictionary<string, ToolServer.Call> _open = [];
    private readonly List<(ToolServer.Call Call, ToolOutcome Outcome, Shot? Image)> _results = [];
    private readonly List<JsonArray> _outbox = [];
    private ToolServer? _tools;
    private ILineProcess? _process;
    private (int Width, int Height) _shot = (1, 1);
    private bool _busy, _interrupted;
    private readonly object _ending = new();
    private bool _disposed;
    private string? _failedMessage;

    public ClaudePlanConversation(string model, string system, Speed speed, Func<IEnumerable<string>, IReadOnlyDictionary<string, string>, ILineProcess>? start = null) =>
        (_model, _system, _speed, _start) = (model, system, speed, start ?? ClaudeCode.Start);

    /// <summary>What Claude can use, and how to read its calls. A phone that's using this PC's Claude Code has its own.</summary>
    public List<(string Name, string Description, JsonObject Parameters)> Tools { get; init; } = OpenAiTools.Definitions(CoordinateStyle.Pixels);
    public Func<string, string, string, (int Width, int Height), ToolCall> ReadCall { get; init; } =
        (id, name, arguments, shot) => OpenAiTools.Parse(id, name, arguments, CoordinateStyle.Pixels, shot);

    public void AddUser(string text, Shot? screenshot)
    {
        var content = new JsonArray();
        if (screenshot is not null)
        {
            _shot = (screenshot.Width, screenshot.Height);
            content.Add(new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = screenshot.MediaType, ["data"] = screenshot.Base64 },
            });
        }
        content.Add(new JsonObject { ["type"] = "text", ["text"] = text });
        _outbox.Add(content);
    }

    // Results wait here until the next turn is wanted. After Stop that means Claude waits too, rather than using up
    // the plan on steps nobody will carry out.
    public void AddResults(IReadOnlyList<ToolOutcome> outcomes, Shot? current)
    {
        for (var i = 0; i < outcomes.Count; i++)
        {
            if (!_open.Remove(outcomes[i].Call.Id, out var call)) continue;
            var image = outcomes[i].Image ?? (i == outcomes.Count - 1 ? current : null);
            if (image is not null && !JsonConversation.IsZoom(outcomes[i])) _shot = (image.Width, image.Height);
            _results.Add((call, outcomes[i], image));
        }
    }

    public async Task<ModelTurn> NextAsync(CancellationToken ct)
    {
        // Otherwise it would start working on something that has already been called off.
        ct.ThrowIfCancellationRequested();
        try
        {
            if (_process is null) Launch();
            await FlushAsync(ct);

            var said = new List<string>();
            while (true)
            {
                switch (await _events.Reader.ReadAsync(ct))
                {
                    case Said s:
                        said.Add(s.Text);
                        break;

                    case Searched:
                        said.Clear();
                        break;

                    case Called { Call: var call }:
                        if (IsStale(call))
                        {
                            call.Answer(SkippedAfterFailure, isError: true);
                            break;
                        }
                        _open[call.Id] = call;
                        return new ModelTurn(string.Join("\n", said), [ReadCall(call.Id, call.Name, call.Arguments.ToJsonString(), _shot)]);

                    case Ended { Error: null }:
                        _busy = false;
                        return new ModelTurn(string.Join("\n", said), []);

                    case Ended { Error: { } error }:
                        _busy = false;
                        throw new ProviderException(error);

                    case Exited:
                        var reason = _process!.LastError;
                        Close();
                        throw new ProviderException(reason.Length > 0 ? $"Claude Code stopped. ({reason})" : "Claude Code stopped unexpectedly. Try again.");
                }
            }
        }
        catch (OperationCanceledException) when (_busy)
        {
            Interrupt();
            throw;
        }
        catch (IOException e)
        {
            Close();
            throw new ProviderException("Lost contact with Claude Code. Try again.", e);
        }
    }

    private void Launch()
    {
        var events = _events = Channel.CreateUnbounded<Event>();
        var tools = new ToolServer(Tools, call => events.Writer.TryWrite(new Called(call)));
        ILineProcess process;
        try { process = _start(Arguments(tools), Surroundings(tools)); }
        catch
        {
            tools.Dispose();
            throw;
        }
        bool late;
        lock (_ending) (_tools, _process, late) = (tools, process, _disposed);
        if (late)
        {
            Dispose();
            throw new OperationCanceledException();
        }
        _ = ReadAsync(process, events.Writer);
    }

    private string[] Arguments(ToolServer tools) =>
        [
            "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
            "--model", _model,
            "--effort", _speed switch { Speed.Deliberate => "high", Speed.Balanced => "medium", _ => "low" },
            "--system-prompt", _system,
            // Only Cloudive's tools and web search: no shell, no files, and none of the person's own Claude Code add-ons. Their
            // settings file still has to load, because it can hold how they sign in.
            "--tools", Search,
            "--strict-mcp-config",
            "--mcp-config", new JsonObject
            {
                ["mcpServers"] = new JsonObject
                {
                    [Server] = new JsonObject
                    {
                        ["type"] = "http",
                        ["url"] = tools.Url,
                        // Passed in the environment, because other programs can read a command line.
                        ["headers"] = new JsonObject { ["Authorization"] = "Bearer ${CLOUDIVE_TOKEN}" },
                    },
                },
            }.ToJsonString(),
            "--allowedTools", string.Join(',', Tools.Select(t => $"mcp__{Server}__{t.Name}").Append(Search)),
            "--setting-sources", "user",
            "--settings", """{"disableAllHooks":true}""",
            "--disable-slash-commands",
            // Otherwise every screenshot would be saved in Claude Code's history.
            "--no-session-persistence",
        ];

    private static Dictionary<string, string> Surroundings(ToolServer tools) => new()
    {
        ["CLOUDIVE_TOKEN"] = tools.Token,
        // Waiting for an approval, or for someone to finish with the mouse, can take a while.
        ["MCP_TOOL_TIMEOUT"] = "86400000",
        ["CLAUDE_CODE_MCP_TOOL_IDLE_TIMEOUT"] = "86400000",
        ["MAX_MCP_OUTPUT_TOKENS"] = "200000",
        ["CLAUDE_CODE_DISABLE_AUTO_MEMORY"] = "1",
        ["CLAUDE_CODE_DISABLE_CLAUDE_MDS"] = "1",
    };

    private async Task FlushAsync(CancellationToken ct)
    {
        foreach (var (call, outcome, image) in _results)
        {
            if (outcome.IsError && call.ToolUseId is { } id && _messageOfCall.TryGetValue(id, out var message)) _failedMessage = message;
            call.Answer(outcome.Text, outcome.IsError, image);
        }
        _results.Clear();
        if (_outbox.Count == 0) return;

        // A new message replaces whatever Claude was in the middle of.
        if (_busy)
        {
            Interrupt();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                while (_busy)
                {
                    switch (await _events.Reader.ReadAsync(limit.Token))
                    {
                        case Called { Call: var call }: call.Answer("Not executed: the user sent a new message.", isError: true); break;
                        case Ended: _busy = false; break;
                        case Exited: throw new IOException("Claude Code ended.");
                    }
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException("Claude Code didn't stop."); }
        }
        _interrupted = false;
        _failedMessage = null;

        var content = new JsonArray(_outbox.SelectMany(parts => parts.Select(p => p!.DeepClone())).ToArray());
        await _process!.WriteLineAsync(new JsonObject
        {
            ["type"] = "user",
            ["message"] = new JsonObject { ["role"] = "user", ["content"] = content },
            ["parent_tool_use_id"] = null,
        }.ToJsonString());
        _outbox.Clear();
        _busy = true;
    }

    private void Interrupt()
    {
        if (_interrupted) return;
        _interrupted = true;
        _ = SendAsync(_process!, new JsonObject
        {
            ["type"] = "control_request",
            ["request_id"] = Guid.NewGuid().ToString("N"),
            ["request"] = new JsonObject { ["subtype"] = "interrupt" },
        });

        static async Task SendAsync(ILineProcess process, JsonObject message)
        {
            try { await process.WriteLineAsync(message.ToJsonString()); }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
        }
    }

    /// <summary>Whether Claude planned this call before learning that an earlier one in the same reply failed.</summary>
    private bool IsStale(ToolServer.Call call) =>
        _failedMessage is not null && call.ToolUseId is { } id && _messageOfCall.TryGetValue(id, out var message) && message == _failedMessage;

    private static readonly string[] SignInTrouble = ["/login", "Invalid API key", "OAuth token", "authentication_error"];

    /// <summary>Claude Code words these for people sitting at its own prompt.</summary>
    internal static string Explain(string error) =>
        SignInTrouble.Any(sign => error.Contains(sign, StringComparison.OrdinalIgnoreCase)) ? $"Claude Code couldn't sign in. Open a terminal, run claude, and sign in there. ({error})"
        : ProviderException.IsTooLong(error) ? ProviderException.TooLong("Claude")
        : error;

    private async Task ReadAsync(ILineProcess process, ChannelWriter<Event> events)
    {
        try
        {
            while (await process.ReadLineAsync() is { } line)
            {
                JsonNode? message;
                try { message = JsonNode.Parse(line); }
                catch (JsonException) { continue; }

                switch (message?["type"]?.ToString())
                {
                    case "assistant":
                        foreach (var block in message["message"]?["content"] as JsonArray ?? [])
                        {
                            if (block?["type"]?.ToString() == "text" && block["text"]!.ToString().Trim() is { Length: > 0 } text) events.TryWrite(new Said(text));
                            if (block?["type"]?.ToString() == "tool_use") _messageOfCall[block["id"]!.ToString()] = message["message"]!["id"]?.ToString() ?? "";
                            if (block?["type"]?.ToString() == "tool_use" && block["name"]?.ToString() == Search) events.TryWrite(new Searched());
                        }
                        break;

                    case "result":
                        // Hitting the plan's limit arrives here too, with a message saying when it resets.
                        var failed = (bool?)message["is_error"] == true;
                        var detail = message["result"]?.ToString() is { Length: > 0 } r ? r : (message["errors"] as JsonArray)?.FirstOrDefault()?.ToString();
                        events.TryWrite(new Ended(failed ? Explain(detail ?? "Claude Code couldn't finish that.") : null));
                        break;
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
        events.TryWrite(new Exited());
    }

    /// <summary>Ends Claude Code. The next message starts a new one, without the earlier conversation.</summary>
    private void Close()
    {
        _process?.Dispose();
        _tools?.Dispose();
        (_process, _tools, _busy, _interrupted) = (null, null, false, false);
        _open.Clear();
        _results.Clear();
        _messageOfCall.Clear();
    }

    public void Dispose()
    {
        lock (_ending) _disposed = true;
        _process?.Dispose();
        _tools?.Dispose();
    }
}
