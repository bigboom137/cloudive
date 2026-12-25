using System.Text.Json.Nodes;
using Cloudive.Agent;
using Cloudive.Native;

namespace Cloudive.Providers;

/// <summary>OpenAI's Responses API.</summary>
internal sealed class ResponsesConversation(ProviderSettings settings, string key, string system, Speed speed, Limits? limits = null) : JsonConversation(settings, key)
{
    private readonly JsonArray _tools = new(OpenAiTools.Definitions(settings.Coordinates, limits).Select(t => (JsonNode)new JsonObject
    {
        ["type"] = "function",
        ["name"] = t.Name,
        ["description"] = t.Description,
        ["parameters"] = t.Parameters,
        ["strict"] = false,
    }).ToArray());

    protected override JsonObject TextPart(string text) => new() { ["type"] = "input_text", ["text"] = text };
    // "original" stops the API shrinking the screenshot, which would throw off every position.
    protected override JsonObject ImagePart(Shot shot) => new() { ["type"] = "input_image", ["image_url"] = shot.DataUrl, ["detail"] = "original" };

    public override void AddUser(string text, Shot? screenshot) =>
        History.Add(new JsonObject { ["role"] = "user", ["content"] = Content(text, screenshot) });

    public override void AddResults(IReadOnlyList<ToolOutcome> outcomes, Shot? current)
    {
        foreach (var outcome in outcomes)
        {
            var text = outcome.IsError ? $"Error: {outcome.Text}" : outcome.Text;
            History.Add(new JsonObject
            {
                ["type"] = "function_call_output",
                ["call_id"] = outcome.Call.Id,
                ["output"] = outcome.Image is null ? text : Content(text, outcome.Image, IsZoom(outcome)),
            });
        }
        if (current is not null) AddUser("The screen now:", current);
    }

    public override async Task<ModelTurn> NextAsync(CancellationToken ct)
    {
        TrimImages();
        var response = await Api.PostAsync("responses", new JsonObject
        {
            ["model"] = Settings.Model,
            ["instructions"] = system,
            ["input"] = History.DeepClone(),
            ["tools"] = _tools.DeepClone(),
            ["reasoning"] = new JsonObject { ["effort"] = speed switch { Speed.Deliberate => "high", Speed.Balanced => "medium", _ => "low" } },
            // Nothing is kept on OpenAI's side, so reasoning has to travel with each request.
            ["store"] = false,
            ["include"] = new JsonArray("reasoning.encrypted_content"),
        }, ct);

        if (response["error"] is JsonObject error) throw new ProviderException($"{Settings.Name} couldn't process the request. ({error["message"]})");
        if (response["status"]?.ToString() == "incomplete")
            throw new ProviderException($"{Settings.Name}'s reply was cut off before it finished ({response["incomplete_details"]?["reason"]}).");

        var said = new List<string>();
        var calls = new List<ToolCall>();
        var items = response["output"] as JsonArray ?? throw new ProviderException($"{Settings.Name} sent a reply Cloudive couldn't read.");
        foreach (var item in items)
        {
            History.Add(item!.DeepClone());
            switch (item["type"]?.ToString())
            {
                case "message":
                    said.AddRange((item["content"] as JsonArray ?? []).Select(c => (c?["text"] ?? c?["refusal"])?.ToString() ?? ""));
                    break;
                case "function_call":
                    calls.Add(OpenAiTools.Parse(item["call_id"]!.ToString(), item["name"]!.ToString(), item["arguments"]?.ToString() ?? "", Settings.Coordinates, ShotSize));
                    break;
            }
        }
        return new ModelTurn(string.Join("\n", said.Where(s => s.Length > 0)), calls);
    }
}
