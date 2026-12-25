using System.Text.RegularExpressions;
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
public sealed partial class ProviderException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <param name="wait">How long it said to wait, if it did.</param>
    public static ProviderException FromStatus(string provider, int status, string detail, TimeSpan? wait = null)
    {
        var lead = status switch
        {
            400 or 413 when IsTooLong(detail) || status == 413 => TooLong(provider),
            401 or 403 => $"{provider} rejected the API key. Check it in Settings.",
            404 => $"{provider} doesn't have that model or address. Check them in Settings.",
            402 => $"Your {provider} account is out of credit.",
            429 => $"{provider} is limiting requests, or your account is out of credit. {(wait is { } time ? $"Try again in {Say(time)}." : "Wait a minute and try again.")}",
            529 => $"{provider} is very busy right now. Try again in a few minutes.",
            >= 500 => $"{provider} is having trouble. Try again shortly.",
            _ => $"{provider} couldn't process the request.",
        };
        return new ProviderException(string.IsNullOrWhiteSpace(detail) ? lead : $"{lead} ({detail.Trim()})");
    }

    /// <summary>Trying again won't help here, because everything so far is sent each time.</summary>
    public static string TooLong(string provider) => $"This conversation has grown too long for {provider}. Choose New task to start a new one.";

    /// <summary>Every provider has its own way of saying this, and none has a code for it that the others share.</summary>
    public static bool IsTooLong(string detail) => LengthTrouble().IsMatch(detail);

    [GeneratedRegex(@"prompt is too long|request too large|context[ _]length|context window|maximum context|input token count.*exceeds|too many tokens", RegexOptions.IgnoreCase)]
    private static partial Regex LengthTrouble();

    private static string Say(TimeSpan wait) => wait.TotalSeconds < 90 ? $"{Math.Max(1, Math.Ceiling(wait.TotalSeconds))} seconds"
        : wait.TotalMinutes < 90 ? $"{Math.Ceiling(wait.TotalMinutes)} minutes" : $"about {Math.Round(wait.TotalHours)} hours";
}
