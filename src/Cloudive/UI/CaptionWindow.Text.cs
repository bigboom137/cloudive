using System.Text.RegularExpressions;

namespace Cloudive.UI;

// How words are cut up and how long each piece stays, which is the same on every kind of PC.
public partial class CaptionWindow
{
    /// <summary>About three lines.</summary>
    internal const int PageLength = 170;

    internal static TimeSpan TimeToRead(string text, bool last) => TimeSpan.FromSeconds(1.4 + text.Sum(ReadingTime) + (last ? 1.8 : 0));

    /// <summary>Chinese, Japanese and Korean say in one letter what takes others several.</summary>
    private static double ReadingTime(char letter) => IsWide(letter) ? 0.15 : 0.06;

    private static bool IsWide(char letter) => letter is >= '\u3040' and <= '\u9FFF' or >= '\uAC00' and <= '\uD7A3';

    /// <summary>Cuts what was said into pieces that can each be taken in at a glance, between sentences where it can.</summary>
    internal static List<string> Pages(string text)
    {
        // It's asked not to use Markdown, but some models do anyway.
        text = Marks().Replace(Link().Replace(text, "${label}"), "");
        var pages = new List<string>();
        foreach (var sentence in Sentences().Split(text).Select(part => Spaces().Replace(part, " ").Trim()).Where(part => part.Length > 0))
        {
            if (pages.Count > 0 && pages[^1].Length + 1 + sentence.Length <= PageLength) pages[^1] += " " + sentence;
            else if (sentence.Length <= PageLength) pages.Add(sentence);
            else pages.AddRange(Cut(sentence));
        }
        return pages;
    }

    /// <summary>Cuts one long sentence between words, or anywhere if it's all one word.</summary>
    private static IEnumerable<string> Cut(string sentence)
    {
        // Even pieces, so the last one isn't a single word.
        var length = (int)Math.Ceiling(sentence.Length / Math.Ceiling(sentence.Length / (PageLength * 0.9)));
        while (sentence.Length > PageLength)
        {
            var at = sentence.LastIndexOf(' ', Math.Min(PageLength, length + 12));
            if (at < PageLength / 3) at = PageLength;
            // An emoji is two letters long, and half of one is nothing.
            if (char.IsHighSurrogate(sentence[at - 1])) at--;
            yield return sentence[..at].Trim();
            sentence = sentence[at..].Trim();
        }
        if (sentence.Length > 0) yield return sentence;
    }

    [GeneratedRegex(@"\*\*|__|`+|^#+\s+", RegexOptions.Multiline)]
    private static partial Regex Marks();
    [GeneratedRegex(@"!?\[(?<label>[^\]\n]+)\]\([^\s)]+\)")]
    private static partial Regex Link();
    // Chinese and Japanese don't put a space after theirs.
    [GeneratedRegex(@"(?<=[.!?…][""”’)]*)\s+|(?<=[。！？][」』”）]*)(?![」』”）。！？])|\n+")]
    private static partial Regex Sentences();
    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
