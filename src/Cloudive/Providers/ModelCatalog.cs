using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Exceptions;

namespace Cloudive.Providers;

/// <summary>What Ollama has on this PC.</summary>
/// <param name="Usable">Can see images and use tools, the newest first.</param>
/// <param name="Unsuited">Can't do one or both of those.</param>
/// <param name="Online">Listed by Ollama, but run on its servers rather than on this PC.</param>
internal sealed record OllamaModels(IReadOnlyList<string> Usable, IReadOnlyList<string> Unsuited, IReadOnlyList<string> Online)
{
    /// <summary>Whether Ollama has this model in any form. A name without a tag means the latest.</summary>
    public bool Has(string model) => Usable.Concat(Unsuited).Concat(Online).Any(name => Same(name, model));

    public static bool Same(string a, string b)
    {
        static string Full(string name) => name.Contains(':') ? name : name + ":latest";
        return string.Equals(Full(a), Full(b), StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Asks a provider which models the person's key can use. This doubles as a check that the key works.</summary>
internal static class ModelCatalog
{
    public static async Task<IReadOnlyList<string>> ListAsync(ProviderSettings settings, string key, CancellationToken ct)
    {
#if ANDROID
        if (settings.Protocol == Protocol.ClaudeCode)
            return (await (Link.PcLink.Read(key) ?? throw new ProviderException("Connect to your PC first.")).CheckAsync(ct)).Models;
#else
        if (settings.Protocol == Protocol.ClaudeCode) return ClaudeCode.Models;
#endif
        if (settings.Protocol == Protocol.Anthropic)
        {
            try
            {
                using var client = new AnthropicClient { ApiKey = key, BaseUrl = settings.BaseUrl };
                var page = await client.Models.List(cancellationToken: ct);
                return page.Items.Select(m => m.ID).ToList();
            }
            catch (AnthropicApiException e) { throw ProviderException.FromStatus(settings.Name, (int)e.StatusCode, ""); }
            catch (AnthropicIOException e) { throw new ProviderException($"Couldn't reach {settings.Name}. Check your internet connection.", e); }
        }

        var response = await new JsonApi(settings.Name, settings.BaseUrl, key).GetAsync("models", ct);
        return (response["data"] as JsonArray ?? [])
            .Select(m => m?["id"]?.ToString() ?? "")
            .Select(id => id.StartsWith("models/", StringComparison.Ordinal) ? id["models/".Length..] : id)
            .Where(id => id.Length > 0)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static async Task<OllamaModels> ScanOllamaAsync(ProviderSettings settings, string key, CancellationToken ct)
    {
        // Ollama's own API says what each model can do, which the OpenAI-style one under /v1 doesn't.
        var root = settings.BaseUrl.TrimEnd('/');
        if (root.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) root = root[..^3];
        var api = new JsonApi(settings.Name, root, key);

        List<string> usable = [], unsuited = [], online = [];
        foreach (var model in ((await api.GetAsync("api/tags", ct))["models"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (model["name"]?.ToString() is not { Length: > 0 } name) continue;
            if (model["remote_host"]?.ToString() is { Length: > 0 }) online.Add(name);
            else if (await CanWorkAsync(name)) usable.Add(name);
            else unsuited.Add(name);
        }
        return new OllamaModels(usable, unsuited, online);

        async Task<bool> CanWorkAsync(string name)
        {
            JsonNode about;
            try { about = await api.PostAsync("api/show", new JsonObject { ["model"] = name }, ct); }
            // One broken model shouldn't hide the rest.
            catch (ProviderException) { return false; }
            // Versions of Ollama from before 2025 don't say, so leave it to the person.
            if (about["capabilities"] is not JsonArray list) return true;
            var can = list.Select(c => c?.ToString()).ToHashSet();
            return can.Contains("vision") && can.Contains("tools");
        }
    }
}
