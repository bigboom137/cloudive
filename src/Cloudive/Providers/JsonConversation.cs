using System.Text.Json.Nodes;
using Cloudive.Native;

namespace Cloudive.Providers;

/// <summary>What the two OpenAI-style formats share: a JSON history, and trimming old screenshots out of it.</summary>
internal abstract class JsonConversation(ProviderSettings settings, string key) : IConversation
{
    // Trimming in chunks rather than one at a time lets the provider's prompt cache keep working in between.
    private const int MaxImages = 16, KeepImages = 5;

    protected ProviderSettings Settings { get; } = settings;
    protected JsonApi Api { get; } = new(settings.Name, settings.BaseUrl, key);
    protected JsonArray History { get; } = [];
    protected (int Width, int Height) ShotSize { get; private set; } = (1, 1);

    private readonly List<(JsonArray Parent, JsonObject Part)> _images = [];

    public abstract void AddUser(string text, Shot? screenshot);
    public abstract void AddResults(IReadOnlyList<ToolOutcome> outcomes, Shot? current);
    public abstract Task<ModelTurn> NextAsync(CancellationToken ct);

    protected abstract JsonObject TextPart(string text);
    protected abstract JsonObject ImagePart(Shot shot);

    /// <summary>Builds message content, remembering the image so it can be dropped later.</summary>
    /// <param name="zoomed">Whether the image is a close-up, which positions don't refer to.</param>
    protected JsonArray Content(string text, Shot? image, bool zoomed = false)
    {
        var content = new JsonArray(TextPart(text));
        if (image is null) return content;
        if (!zoomed) ShotSize = (image.Width, image.Height);
        var part = ImagePart(image);
        content.Add(part);
        _images.Add((content, part));
        return content;
    }

    protected void TrimImages()
    {
        if (_images.Count <= MaxImages) return;
        var old = _images.Count - KeepImages;
        foreach (var (parent, part) in _images.Take(old)) parent[parent.IndexOf(part)] = TextPart("(Old screenshot removed.)");
        _images.RemoveRange(0, old);
    }

    internal static bool IsZoom(ToolOutcome outcome) =>
        outcome.Call.Actions.LastOrDefault(a => a.Kind is Agent.ActionKind.Zoom or Agent.ActionKind.Screenshot)?.Kind == Agent.ActionKind.Zoom;
}
