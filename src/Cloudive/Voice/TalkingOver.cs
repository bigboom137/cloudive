using System.Text.RegularExpressions;

namespace Cloudive.Voice;

/// <summary>
/// Tells somebody talking over Cloudive from Cloudive's own voice, which the microphone hears as well when it comes from
/// the phone's loudspeaker. All there is to go by is what speech recognition made of it, which can be a little off.
/// </summary>
internal static partial class TalkingOver
{
    /// <summary>Enough on their own to interrupt it.</summary>
    private static readonly string[] Calls = ["stop", "wait", "hey", "enough", "quiet", "cloudive", "no", "okay", "ok", "hold", "sorry", "cancel", "nevermind"];

    // Chinese, Japanese and Thai have no spaces between words, so there each letter counts.
    [GeneratedRegex(@"[\p{IsHiragana}\p{IsKatakana}\p{IsCJKUnifiedIdeographs}\p{IsThai}]|[\p{L}\p{N}\p{M}'’-[\p{IsHiragana}\p{IsKatakana}\p{IsCJKUnifiedIdeographs}\p{IsThai}]]+")]
    private static partial Regex Word();

    private static string Plain(string word) => word.Replace("'", "").Replace("’", "").ToLowerInvariant();

    /// <summary>Whether somebody other than Cloudive is talking.</summary>
    /// <param name="heard">What was heard since it was last quiet.</param>
    /// <param name="saying">All of what Cloudive is saying.</param>
    public static bool IsPerson(string heard, string saying)
    {
        var words = Read(heard, saying);
        var fresh = words.Where(w => w.Whose == Whose.Theirs).ToList();
        if (fresh.Count >= 2 && words.All(w => w.Whose != Whose.Cloudive)) return true;
        // The last few, because the longer it talks, the more of it has been misheard.
        var last = words.TakeLast(6).ToList();
        var count = last.Count(w => w.Whose == Whose.Theirs);
        // Two at the very end may still turn into something else, as "two day" does into "today".
        return count >= 3 || count == 2 && last.SkipLast(2).Any(w => w.Whose == Whose.Theirs) || words.TakeLast(2).Any(w => w.Whose == Whose.Theirs && Calls.Contains(w.Text));
    }

    /// <summary>What the person said, without what Cloudive was saying before they began. Empty if that's all there was.</summary>
    public static string Without(string heard, string saying)
    {
        var words = Read(heard, saying);
        var (score, best, end) = (0, 0, 0);
        foreach (var word in words)
        {
            score += word.Whose switch { Whose.Cloudive => 1, Whose.Theirs => -1, _ => 0 };
            if (score > best) (best, end) = (score, word.End);
        }
        // People use some of the same words, and theirs should stay whole.
        if (best < 4 && words.Any(w => w.Whose == Whose.Theirs)) return heard;
        return heard[end..].TrimStart(' ', ',', '.', '!', '?', ';', ':', '-');
    }

    private enum Whose { Cloudive, Theirs, Unclear }

    private static List<(string Text, Whose Whose, int End)> Read(string heard, string saying)
    {
        var found = Word().Matches(heard);
        string[] words = [.. found.Select(m => Plain(m.Value))], said = [.. Word().Matches(saying).Select(m => Plain(m.Value))];
        var own = new bool[words.Length];
        // Where in the answer.
        var at = new int[words.Length];
        for (var i = 0; i < words.Length; i++)
            for (var j = 0; j < said.Length && !own[i]; j++)
            {
                if (!Same(words[i], said[j])) continue;
                // One word in common means little, but two in a row are Cloudive's.
                if (words.Length == 1) own[i] = true;
                else if (i + 1 < words.Length && j + 1 < said.Length && Same(words[i + 1], said[j + 1])) (own[i], own[i + 1], at[i], at[i + 1]) = (true, true, j, j + 1);
                else if (i > 0 && j > 0 && Same(words[i - 1], said[j - 1])) (own[i], own[i - 1], at[i], at[i - 1]) = (true, true, j, j - 1);
            }
        // Two in a row between other words are also something people just say, such as "about the".
        for (var i = 1; i < own.Length - 2; i++)
            if (!own[i - 1] && own[i] && own[i + 1] && !own[i + 2]) own[i] = own[i + 1] = false;
        // One in the middle of them was misheard.
        for (var i = 1; i < own.Length - 1; i++) own[i] |= own[i - 1] && own[i + 1];
        // Two were, if the answer goes on after them: "until" can come back as "on till".
        for (var i = 1; i < own.Length - 2; i++)
            if (own[i - 1] && !own[i] && !own[i + 1] && own[i + 2] && at[i + 2] - at[i - 1] is >= 1 and <= 4) own[i] = own[i + 1] = true;
        // "Half past five" can come back as 5:30.
        return [.. words.Select((word, i) => (word, own[i] ? Whose.Cloudive : word.Any(char.IsDigit) ? Whose.Unclear : Whose.Theirs, found[i].Index + found[i].Length))];
    }

    private static bool Same(string a, string b)
    {
        if (a == b) return true;
        var (least, most) = (Math.Min(a.Length, b.Length), Math.Max(a.Length, b.Length));
        // The last word may only be half there yet.
        if (least >= 3 && (a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal))) return true;
        return least >= 5 && most - least <= most / 3 && Distance(a, b) <= most / 3;
    }

    /// <summary>How many letters have to be added, taken out or changed to get from one to the other.</summary>
    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var above = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
                (above, row[j]) = (row[j], Math.Min(Math.Min(row[j], row[j - 1]) + 1, above + (a[i - 1] == b[j - 1] ? 0 : 1)));
        }
        return row[^1];
    }
}
