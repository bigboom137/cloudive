using System.Text.Json.Serialization;
using Cloudive.Agent;

namespace Cloudive.Providers;

/// <summary>Which wire format a provider speaks.</summary>
public enum Protocol { Anthropic, OpenAiResponses, ChatCompletions, ClaudeCode }

/// <summary>How a model reports positions. Most vision models use one of these two, and mixing them up makes every click miss.</summary>
public enum CoordinateStyle { Pixels, Grid1000 }

public sealed class ProviderSettings
{
    public required string Id { get; init; }
    public string Name { get; set; } = "";
    public Protocol Protocol { get; init; }
    public string BaseUrl { get; set; } = "";
    public string Model { get; set; } = "";
    public CoordinateStyle Coordinates { get; set; }
    public int MaxImageEdge { get; set; } = 1920;
    /// <summary>The API key, encrypted for this Windows account or phone.</summary>
    public string? ProtectedKey { get; set; }

    [JsonIgnore] public bool IsOllama => Id == "ollama";
    [JsonIgnore] public bool NeedsKey => Id is not ("claude-plan" or "ollama" or "custom");
    [JsonIgnore] public string? KeyPage => Id switch
    {
        "claude" => "https://platform.claude.com/settings/keys",
        "openai" => "https://platform.openai.com/api-keys",
        "gemini" => "https://aistudio.google.com/apikey",
        "openrouter" => "https://openrouter.ai/settings/keys",
        _ => null,
    };

    /// <summary>The providers a new install starts with.</summary>
    public static List<ProviderSettings> Presets() =>
    [
#if ANDROID
        // Its key is what pairing with the PC left behind.
        new() { Id = "claude-pc", Name = "Claude (through your PC)", Protocol = Protocol.ClaudeCode, Model = "sonnet", MaxImageEdge = 1568 },
#else
        // Sonnet, because Opus uses up a plan's limits faster.
        new() { Id = "claude-plan", Name = "Claude (via Claude Code)", Protocol = Protocol.ClaudeCode, Model = "sonnet", MaxImageEdge = 1568 },
#endif
        new() { Id = "claude", Name = "Claude (API key)", Protocol = Protocol.Anthropic, BaseUrl = "https://api.anthropic.com", Model = "claude-opus-5-6" },
        new() { Id = "openai", Name = "OpenAI", Protocol = Protocol.OpenAiResponses, BaseUrl = "https://api.openai.com/v1", Model = "gpt-6.2-sol" },
        new() { Id = "gemini", Name = "Gemini", Protocol = Protocol.ChatCompletions, BaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai", Model = "gemini-3.8-flash", Coordinates = CoordinateStyle.Grid1000 },
        new() { Id = "openrouter", Name = "OpenRouter", Protocol = Protocol.ChatCompletions, BaseUrl = "https://openrouter.ai/api/v1" },
#if ANDROID
        // It runs on a computer, whose address only the person knows.
        new() { Id = "ollama", Name = "Ollama (on your computer)", Protocol = Protocol.ChatCompletions, Model = "qwen3-vl", Coordinates = CoordinateStyle.Grid1000, MaxImageEdge = 1280 },
#else
        new() { Id = "ollama", Name = "Ollama (on this PC)", Protocol = Protocol.ChatCompletions, BaseUrl = "http://localhost:11434/v1", Model = "qwen3-vl", Coordinates = CoordinateStyle.Grid1000, MaxImageEdge = 1280 },
#endif
        new() { Id = "custom", Name = "Other (OpenAI-compatible)", Protocol = Protocol.ChatCompletions },
    ];

    public IConversation NewConversation(string key, string customInstructions, Speed speed, Limits? limits = null)
    {
        var system = limits?.System ?? Prompts.System(customInstructions);
        return Protocol switch
        {
#if ANDROID
            Protocol.ClaudeCode => new Link.PcConversation(Link.PcLink.Read(key) ?? throw new ProviderException("Connect to your PC in Settings first."),
                Model, system, speed, moved => PhoneSettings.Current.Keep(this, moved), limits),
#else
            Protocol.ClaudeCode => new ClaudePlanConversation(Model, system, speed) { Tools = OpenAiTools.Definitions(CoordinateStyle.Pixels, limits) },
#endif
            Protocol.Anthropic => new AnthropicConversation(BaseUrl, key, Model, system, speed, limits),
            Protocol.OpenAiResponses => new ResponsesConversation(this, key, system, speed, limits),
            _ => new ChatCompletionsConversation(this, key, system, limits),
        };
    }
}
