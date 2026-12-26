namespace Cloudive.Phone;

/// <summary>Where a voice will about be in what it says. Most of the phone's voices tell that themselves, word by word, but some don't.</summary>
internal static class Pace
{
    /// <summary>For Latin letters and the like, at a voice's usual speed.</summary>
    private const double LettersPerSecond = 15;

    /// <summary>The word it has got to.</summary>
    /// <param name="seconds">How long it has been talking.</param>
    /// <param name="speed">1 is the voice's usual speed.</param>
    public static (int Start, int End) WordAt(string text, double seconds, double speed)
    {
        var left = seconds * speed * LettersPerSecond;
        var at = 0;
        for (; at < text.Length - 1; at++)
        {
            left -= Takes(text[at], text[at + 1]);
            if (left < 0) break;
        }
        while (at > 0 && char.IsWhiteSpace(text[at])) at--;
        int start = at, end = Math.Min(at + 1, text.Length);
        if (at >= text.Length || Whole(text[at])) return (start, end);
        while (start > 0 && Joined(text[start - 1])) start--;
        while (end < text.Length && Joined(text[end])) end++;
        return (start, end);
    }

    /// <summary>How long a letter takes, compared with one like these.</summary>
    private static double Takes(char letter, char next) =>
        Whole(letter) ? 3 : letter is '.' or '!' or '?' or ':' or ';' or ',' && char.IsWhiteSpace(next) ? letter == ',' ? 4 : 7 : 1;

    // Chinese, Japanese and Korean, where a letter is at least a syllable.
    private static bool Whole(char letter) => letter is >= '\u2E80' and <= '\uD7FF' or >= '\uF900' and <= '\uFAFF' or >= '\uFF00' and <= '\uFFEF';
    private static bool Joined(char letter) => !char.IsWhiteSpace(letter) && !Whole(letter);
}
