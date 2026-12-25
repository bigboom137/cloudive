using System.Text.Json.Nodes;
using Cloudive.Agent;
using Cloudive.Native;

namespace Cloudive.Providers;

/// <summary>The Chat Completions format, which Gemini, OpenRouter, Ollama, LM Studio, Groq and many others accept.</summary>
internal sealed class ChatCompletionsConversation : JsonConversation
{
    private readonly JsonArray _tools;

    public ChatCompletionsConversation(ProviderSettings settings, string key, string system, Limits? limits = null) : base(settings, key)
    {
        History.Add(new JsonObject { ["role"] = "system", ["content"] = system });
        _tools = new JsonArray(OpenAiTools.Definitions(settings.Coordinates, limits).Select(t => (JsonNode)new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["parameters"] = t.Parameters },
        }).ToArray());
    }

    protected override JsonObject TextPart(string text) => new() { ["type"] = "text", ["text"] = text };
    protected override JsonObject ImagePart(Shot shot) => new() { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = shot.DataUrl } };

    public override void AddUser(string text, Shot? screenshot) =>
        History.Add(new JsonObject { ["role"] = "user", ["content"] = Content(text, screenshot) });

    public override void AddResults(IReadOnlyList<ToolOutcome> outcomes, Shot? current)
    {
        foreach (var outcome in outcomes)
        {
            History.Add(new JsonObject
            {
                ["role"] = "tool",
                ["tool_call_id"] = outcome.Call.Id,
                ["content"] = outcome.IsError ? $"Error: {outcome.Text}" : outcome.Text,
            });
        }

        // Tool messages can only hold text here, so images follow in a user message.
        foreach (var outcome in outcomes.Where(o => o.Image is not null))
        {
            var zoomed = IsZoom(outcome);
            History.Add(new JsonObject { ["role"] = "user", ["content"] = Content(zoomed ? "The close-up you asked for:" : "The screenshot you asked for:", outcome.Image, zoomed) });
        }
        if (current is not null) AddUser("The screen now:", current);
    }

    public override async Task<ModelTurn> NextAsync(CancellationToken ct)
    {
        TrimImages();
        var response = await Api.PostAsync("chat/completions", new JsonObject
        {
            ["model"] = Settings.Model,
            ["messages"] = History.DeepClone(),
            ["tools"] = _tools.DeepClone(),
        }, ct);

        // OpenRouter reports upstream failures inside a successful response.
        if (response["error"]?["message"] is { } error) throw new ProviderException($"{Settings.Name} couldn't process the request. ({error})");
        if ((response["choices"] as JsonArray)?.FirstOrDefault() is not { } choice || choice["message"] is not JsonObject message)
            throw new ProviderException($"{Settings.Name} sent a reply Cloudive couldn't read.");
        if (choice["finish_reason"]?.ToString() == "length") throw new ProviderException($"{Settings.Name}'s reply was cut off before it finished.");

        var calls = (message["tool_calls"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        // Some local servers leave out call IDs, but the results need something to refer to.
        foreach (var call in calls)
            if (string.IsNullOrEmpty(call["id"]?.ToString())) call["id"] = $"call_{Guid.NewGuid():N}";

        // Sent back exactly as received: Gemini signs its tool calls, and rejects them without the signature.
        History.Add(message.DeepClone());

        return new ModelTurn(
            message["content"] is JsonValue content ? content.ToString().Trim() : "",
            calls.Select(c => OpenAiTools.Parse(c["id"]!.ToString(), c["function"]?["name"]?.ToString() ?? "", c["function"]?["arguments"]?.ToString() ?? "", Settings.Coordinates, ShotSize)).ToList());
    }
}
