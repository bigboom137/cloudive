using Cloudive.Providers;

namespace Cloudive.UI;

public partial class SettingsWindow
{
    internal static string Describe(OllamaModels found)
    {
        var text = found.Usable.Count switch
        {
            0 => "Ollama has no models on this PC that can see images and use tools. To get one, run: ollama pull qwen3-vl",
            1 => "Found 1 model that can see images and use tools.",
            var count => $"Found {count} models that can see images and use tools.",
        };
        if (found.Unsuited.Count > 0) text += $" Left out, because they can't: {string.Join(", ", found.Unsuited)}.";
        if (found.Online.Count > 0) text += $" Left out, because they run on Ollama's servers: {string.Join(", ", found.Online)}.";
        if (found.Usable.Count > 0) text += " If it loses track of what it's doing, raise the context length in Ollama's settings, to 32k or more if your PC can manage it.";
        return text;
    }
}
