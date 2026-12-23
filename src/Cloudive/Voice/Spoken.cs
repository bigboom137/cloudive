namespace Cloudive.Voice;

/// <summary>What spoken words mean to Cloudive itself, before any AI hears them.</summary>
internal static class Spoken
{
    private static readonly string[] StopWords = ["stop", "stop it", "cancel", "never mind", "nevermind"];

    public static bool IsStop(string text) => StopWords.Contains(Plain(text));

    public static string Plain(string text) => text.Trim().TrimEnd('.', '!', ',').ToLowerInvariant();
}
