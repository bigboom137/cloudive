using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Anthropic;
using Anthropic.Core;
using Anthropic.Exceptions;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;
using Cloudive.Agent;
using Cloudive.Native;
using Speed = Cloudive.Agent.Speed;

namespace Cloudive.Providers;

/// <summary>Claude, through the official SDK and its built-in computer toolset.</summary>
internal sealed partial class AnthropicConversation : IConversation
{
    private const string ComputerToolset = "computer";

    private readonly AnthropicClient _client;
    private readonly string _model, _system;
    private readonly Speed _speed;
    private readonly Limits? _limits;
    private readonly List<BetaMessageParam> _messages = [];
    // The API takes more than this, but all of it is uploaded again with every step, and by then it has long stopped showing the
    // oldest ones to Claude. Throwing out many at once, and rarely, costs the least of its cache and its earlier reasoning.
    private const int MostImages = 90, KeepImages = 5, MostImageBytes = 24_000_000;
    /// <summary>Where in the messages each screenshot is, and how big.</summary>
    private readonly List<(int Message, int Size)> _images = [];
    private bool _pruned;

    // Dropped for the rest of the conversation if the chosen model turns out not to support them.
    private bool _extras = true;

    public AnthropicConversation(string baseUrl, string key, string model, string system, Speed speed, Limits? limits = null)
    {
        _client = new AnthropicClient { ApiKey = key, BaseUrl = baseUrl, Timeout = TimeSpan.FromMinutes(5) };
        (_model, _system, _speed, _limits) = (model, system, speed, limits);
    }

    public void AddUser(string text, Shot? screenshot)
    {
        var content = new List<BetaContentBlockParam>();
        if (screenshot is not null) content.Add(Image(screenshot));
        content.Add(new BetaTextBlockParam { Text = text });
        _messages.Add(new BetaUserMessageParam { Content = content });
    }

    public void AddResults(IReadOnlyList<ToolOutcome> outcomes, Shot? current)
    {
        var content = new List<BetaContentBlockParam>();
        for (var i = 0; i < outcomes.Count; i++)
        {
            var outcome = outcomes[i];
            var image = outcome.Image;
            // Put the new screenshot inside the last result, where context editing can clear it later.
            // Results marked as errors may only hold text.
            if (image is null && i == outcomes.Count - 1 && !outcome.IsError) (image, current) = (current, null);

            var blocks = new List<Block>();
            if (image is null || outcome.Text != "OK") blocks.Add(new BetaTextBlockParam { Text = outcome.Text });
            if (image is not null) blocks.Add(Image(image));

            var result = new BetaToolResultBlockParam { ToolUseID = outcome.Call.Id, IsError = outcome.IsError, Content = blocks };
            if (outcome.Call.Toolset is { } toolset) result = result with { ToolsetName = toolset };
            content.Add(result);
        }
        if (current is not null)
        {
            content.Add(new BetaTextBlockParam { Text = "The screen now:" });
            content.Add(Image(current));
        }
        _messages.Add(new BetaUserMessageParam { Content = content });
    }

    public async Task<ModelTurn> NextAsync(CancellationToken ct)
    {
        if (_images.Count > MostImages || _images.Sum(image => (long)image.Size) > MostImageBytes) Prune();

        var response = await SendAsync(ct);
        // Such a reply can be cut off anywhere, so none of it is of use, but asking again often works.
        if (response.StopReason == "schema_enforcement_failed") response = await SendAsync(ct);
        if (response.StopReason == "schema_enforcement_failed") throw new ProviderException("Claude's reply didn't come out right. Try again.");

        // A refusal can cut a tool call off partway, so nothing from that turn is safe to run or keep.
        if (response.StopReason == "refusal") throw new ProviderException(response.StopDetails?.Explanation is { Length: > 0 } why ? $"Claude declined this request. {why}" : "Claude declined this request.");
        if (response.StopReason == "model_context_window_exceeded") throw new ProviderException(ProviderException.TooLong("Claude"));
        if (response.StopReason == "max_tokens") throw new ProviderException("Claude's reply was cut off before it finished. Try a smaller step.");

        // The API doesn't take an empty one back.
        if (response.Content.Count > 0) _messages.Add(new BetaAssistantMessageParam { Content = response.Content.Select(Echo).ToList() });

        var said = new List<string>();
        var calls = new List<ToolCall>();
        foreach (var block in response.Content)
        {
            if (block.TryPickText(out var text)) said.Add(text.Text);
            else if (block.TryPickThinking(out var note)) said.Add(note.Thinking);
            else if (AsJson(block) is var json && json.GetProperty("type").GetString() == "tool_use") calls.Add(Parse(json));
        }
        return new ModelTurn(string.Join("\n", said.Select(s => s.Trim()).Where(s => s.Length > 0)), calls);
    }

    private async Task<BetaMessage> SendAsync(CancellationToken ct)
    {
        try
        {
            try { return await _client.Beta.Messages.Create(Request(), ct); }
            catch (AnthropicBadRequestException e) when (_extras && Features.For(_model).HasExtras && !ProviderException.IsTooLong(Detail(e.ResponseBody)))
            {
                _extras = false;
                return await _client.Beta.Messages.Create(Request(), ct);
            }
        }
        catch (AnthropicApiException e) { throw ProviderException.FromStatus("Claude", (int)e.StatusCode, Detail(e.ResponseBody)); }
        catch (AnthropicIOException e) { throw new ProviderException("Couldn't reach Claude. Check your internet connection.", e); }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested) { throw new ProviderException("Claude took too long to reply.", e); }
    }

    /// <summary>Takes all but the last few screenshots out of the conversation.</summary>
    private void Prune()
    {
        var from = _images[^KeepImages].Message;
        foreach (var message in _images.Select(image => image.Message).Where(message => message < from).Distinct())
        {
            var node = JsonSerializer.SerializeToNode(_messages[message])!;
            Strip(node["content"]);
            _messages[message] = node.Deserialize<BetaMessageParam>()!;
        }
        _images.RemoveAll(image => image.Message < from);
        _pruned = true;

        static void Strip(JsonNode? content)
        {
            if (content is not JsonArray blocks) return;
            for (var i = 0; i < blocks.Count; i++)
            {
                if (blocks[i]?["type"]?.ToString() == "image") blocks[i] = new JsonObject { ["type"] = "text", ["text"] = "(Old screenshot removed.)" };
                else Strip(blocks[i]?["content"]);
            }
        }
    }

    private MessageCreateParams Request()
    {
        var features = Features.For(_model);
        var betas = new List<ApiEnum<string, AnthropicBeta>> { "context-management-2025-06-27" };
        var request = new MessageCreateParams
        {
            Model = _model,
            MaxTokens = 16000,
            System = _system,
            Messages = _messages.ToList(),
            CacheControl = new BetaCacheControlEphemeral(),
            Tools = _limits is not null ? _limits.Tools.Select(Tool).ToList() :
            [
                Toolset(),
                Tool("point_at", Prompts.PointAt, new()
                {
                    ["x"] = new { type = "integer", description = "Horizontal position in screenshot pixels." },
                    ["y"] = new { type = "integer", description = "Vertical position in screenshot pixels." },
                    ["label"] = new { type = "string", description = "A few words saying what to do there." },
                }),
                Tool("wait_for_user", Prompts.WaitForUser, []),
                Tool("confirm", Prompts.Confirm, new()
                {
                    ["question"] = new { type = "string", description = Prompts.ConfirmQuestion },
                    ["control"] = new { type = "string", description = Prompts.ConfirmControl },
                }),
#if ANDROID
                Tool("open_app", Prompts.OpenApp, new() { ["name"] = new { type = "string", description = "The app's name, as it appears under its icon." } }),
#endif
                .. Device.Tools.Select(Tool),
            ],
            // Long tasks pile up screenshots. The API drops the oldest ones, which keeps the history we send
            // unchanged; editing it ourselves would invalidate Claude's earlier reasoning.
            ContextManagement = new BetaContextManagementConfig
            {
                Edits =
                [
                    new BetaClearToolUses20250919Edit
                    {
                        Trigger = new BetaInputTokensTrigger(60_000),
                        Keep = new BetaToolUsesKeep(10),
                        ClearAtLeast = new BetaInputTokensClearAtLeast(20_000),
                    },
                ],
            },
        };

        if (features.Effort)
        {
            request = request with
            {
                OutputConfig = new BetaOutputConfig
                {
                    Effort = _speed switch { Speed.Deliberate => Effort.High, Speed.Balanced => Effort.Medium, _ => Effort.Low },
                },
            };
        }
        if (_extras && features.Updates)
        {
            betas.Add("thinking-display-updates-2026-08-18");
            request = request with { Thinking = new BetaThinkingConfigAdaptive { Display = "updates" } };
        }
        if (_pruned && features.Binds)
        {
            // Claude's reasoning from before that no longer fits what's sent, and would be turned down.
            betas.Add("thinking-binding-controls-2026-08-01");
            var thinking = new BetaThinkingConfigAdaptive { BlockBinding = new BetaThinkingBlockBinding { PrefixMismatchBehavior = "drop_block" } };
            request = request with { Thinking = _extras && features.Updates ? thinking with { Display = "updates" } : thinking };
        }
        if (_extras && features.Fallbacks)
        {
            // If a safety check wrongly declines a request, another Claude model answers instead.
            betas.Add("server-side-fallback-2026-07-01");
            request = request with { Fallbacks = new BetaFallbacksParam(JsonSerializer.SerializeToElement("default")) };
        }
        return request with { Betas = betas };
    }

    private static BetaComputerToolset20260801 Toolset() => new()
    {
#if ANDROID
        // A touchscreen has no pointer to hover or hold down, and no keyboard to hold keys on.
        Configs = new BetaComputerToolsetConfigs
        {
            MouseMove = new() { Enabled = false },
            LeftMouseDown = new() { Enabled = false },
            LeftMouseUp = new() { Enabled = false },
            CursorPosition = new() { Enabled = false },
            MiddleClick = new() { Enabled = false },
            TripleClick = new() { Enabled = false },
            HoldKey = new() { Enabled = false },
        },
#endif
    };

    private static BetaToolUnion Tool(SystemTool tool) => Tool(tool.Name, tool.Description, tool.Inputs.ToDictionary(input => input.Name, input => input.Choices.Length > 0
        ? (object)new { type = input.Type, description = input.Description, @enum = input.Choices }
        : new { type = input.Type, description = input.Description }));

    private static BetaToolUnion Tool(string name, string description, Dictionary<string, object> properties) => new BetaTool
    {
        Name = name,
        Description = description,
        Strict = true,
        InputSchema = InputSchema.FromRawUnchecked(new Dictionary<string, JsonElement>
        {
            ["type"] = JsonSerializer.SerializeToElement("object"),
            ["properties"] = JsonSerializer.SerializeToElement(properties),
            ["required"] = JsonSerializer.SerializeToElement(properties.Keys),
            ["additionalProperties"] = JsonSerializer.SerializeToElement(false),
        }),
    };

    private static ToolCall Parse(JsonElement block)
    {
        var id = block.GetProperty("id").GetString()!;
        var name = block.GetProperty("name").GetString()!;
        var toolset = block.TryGetProperty("toolset_name", out var t) ? t.GetString() : null;
        var input = block.GetProperty("input");
        try
        {
            var action = toolset == ComputerToolset
                ? ActionParser.ClaudeMember(name, input)
                : ActionParser.Shared(name, input, (x, y) => new Px((int)Math.Round(x), (int)Math.Round(y)));
            return new ToolCall(id, name, [action]) { Toolset = toolset };
        }
        catch (ArgumentException e)
        {
            return new ToolCall(id, name, [], e.Message) { Toolset = toolset };
        }
    }

    private static JsonElement AsJson(BetaContentBlock block) => JsonSerializer.SerializeToElement(block);

    /// <summary>Turns a response block into a request block without losing any of its fields.</summary>
    private static BetaContentBlockParam Echo(BetaContentBlock block) => AsJson(block).Deserialize<BetaContentBlockParam>()!;

    /// <summary>For the message that's about to be added.</summary>
    private BetaImageBlockParam Image(Shot shot)
    {
        var data = shot.Base64;
        _images.Add((_messages.Count, data.Length));
        return new() { Source = new BetaBase64ImageSource { Data = data, MediaType = shot.MediaType } };
    }

    private static string Detail(string? body)
    {
        try { return JsonDocument.Parse(body ?? "").RootElement.GetProperty("error").GetProperty("message").GetString() ?? ""; }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { return ""; }
    }

    /// <summary>Request options that only some Claude models accept.</summary>
    internal readonly partial record struct Features(bool Effort, bool Updates, bool Fallbacks)
    {
        public bool HasExtras => Updates || Fallbacks;
        /// <summary>Whether its reasoning only counts in the very conversation it was written in.</summary>
        public bool Binds { get; init; }

        public static Features For(string model)
        {
            var m = Version().Match(model);
            if (!m.Success) return new(true, false, false);
            var family = m.Groups[1].Value;
            var major = int.Parse(m.Groups[2].Value);
            var minor = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0;
            if (major < 5) return new(family != "haiku" && major == 4 && minor is >= 6 and < 100, false, false);
            return family switch
            {
                "haiku" => new(true, false, false),
                "opus" => new(true, minor >= 5, true),
                "sonnet" => new(true, minor >= 5, minor >= 5),
                _ => new Features(true, true, minor >= 1),
            } with { Binds = true };
        }

        [GeneratedRegex(@"claude-([a-z]+)-(\d+)(?:-(\d+))?")]
        private static partial Regex Version();
    }
}
