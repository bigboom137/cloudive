using Cloudive.Agent;
using Cloudive.Native;

namespace Cloudive.Providers;

/// <summary>A tool call from the model. <see cref="Problem"/> is set when its input made no sense, and is what to tell the model.</summary>
public sealed record ToolCall(string Id, string Name, IReadOnlyList<ComputerAction> Actions, string? Problem = null)
{
    /// <summary>Set on calls from Claude's computer toolset, whose results have to repeat it.</summary>
    public string? Toolset { get; init; }
}

public sealed record ToolOutcome(ToolCall Call, bool IsError, string Text, Shot? Image)
{
    public static ToolOutcome Error(ToolCall call, string text) => new(call, true, text, null);
}

public sealed record ModelTurn(string Text, IReadOnlyList<ToolCall> Calls);

/// <summary>
/// One conversation with one model. Implementations keep the history in the provider's own format, so
/// whatever the provider needs back (reasoning, signatures) is returned exactly as it arrived.
/// </summary>
public interface IConversation
{
    void AddUser(string text, Shot? screenshot);

    /// <summary>Answers every call from the last turn. <paramref name="current"/> is the screen now, if no result already shows it.</summary>
    void AddResults(IReadOnlyList<ToolOutcome> outcomes, Shot? current);

    /// <summary>Asks for the next turn. If this throws, the history is unchanged and it can be called again.</summary>
    Task<ModelTurn> NextAsync(CancellationToken ct);
}

/// <summary>A failure talking to a provider, worded for the person using the app.</summary>
public sealed class ProviderException(string message, Exception? inner = null) : Exception(message, inner)
{
    public static ProviderException FromStatus(string provider, int status, string detail)
    {
        var lead = status switch
        {
            401 or 403 => $"{provider} rejected the API key. Check it in Settings.",
            404 => $"{provider} doesn't have that model or address. Check them in Settings.",
            402 => $"Your {provider} account is out of credit.",
            429 => $"{provider} is limiting requests, or your account is out of credit. Wait a minute and try again.",
            >= 500 => $"{provider} is having trouble. Try again shortly.",
            _ => $"{provider} couldn't process the request.",
        };
        return new ProviderException(string.IsNullOrWhiteSpace(detail) ? lead : $"{lead} ({detail.Trim()})");
    }
}
