using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Exceptions;

namespace Cloudive.Providers;

/// <summary>Asks a provider which models the person's key can use. This doubles as a check that the key works.</summary>
internal static class ModelCatalog
{
    public static async Task<IReadOnlyList<string>> ListAsync(ProviderSettings settings, string key, CancellationToken ct)
    {
        if (settings.Protocol == Protocol.ClaudeCode) return ClaudeCode.Models;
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
}
