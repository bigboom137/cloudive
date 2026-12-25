using System.Text.RegularExpressions;

namespace Cloudive.Agent;

internal enum BlockKind { Paragraph, Heading, Item, Code }

/// <summary>Some words that all look the same.</summary>
/// <param name="Link">Where they lead, if that's a web page that can safely be opened.</param>
/// <param name="SpellsOut">These only say where the words before them lead.</param>
internal sealed record AnswerWords(string Text, bool Bold = false, bool Italic = false, bool Code = false, Uri? Link = null, bool SpellsOut = false);

/// <param name="Marker">What an item starts with: a dot, or its number.</param>
/// <param name="Level">How far in an item is, starting at 0.</param>
internal sealed record AnswerBlock(BlockKind Kind, IReadOnlyList<AnswerWords> Words, string Marker = "", int Level = 0)
{
    public string Text => string.Concat(Words.Select(words => words.Text));
}

/// <summary>
/// Reads the little Markdown that answers are written in, for both apps to show in their own way. Whatever it doesn't
/// know stays as it was written.
/// </summary>
internal static partial class AnswerText
{
    public const string Dot = "•";

    public static IReadOnlyList<AnswerBlock> Read(string text)
    {
        var blocks = new List<AnswerBlock>();
        var lines = new List<string>();
        (BlockKind Kind, string Marker, int Level) open = (BlockKind.Paragraph, "", 0);
        // How far in each list starts that the current one is inside of. Some models use two spaces a level, and some four.
        var lists = new List<int>();
        (string Marks, int Indent)? fence = null;
        var table = false;

        void Close()
        {
            if (lines.Count > 0)
            {
                var whole = string.Join("\n", lines);
                blocks.Add(new AnswerBlock(open.Kind, open.Kind == BlockKind.Code ? [new AnswerWords(whole, Code: true)] : Inline(whole), open.Marker, open.Level));
            }
            lines.Clear();
            open = (BlockKind.Paragraph, "", 0);
            table = false;
        }

        foreach (var raw in Reordering().Replace(text, "").ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (fence is { } opened)
            {
                var inside = line.TrimStart();
                // Only a line with nothing else on it ends one, so that code can have a shorter one or a named one in it.
                if (inside.StartsWith(opened.Marks, StringComparison.Ordinal) && inside.Trim(inside[0]).Length == 0)
                {
                    Close();
                    fence = null;
                }
                else lines.Add(line[Math.Min(opened.Indent, line.Length - inside.Length)..]);
                continue;
            }

            line = Quote().Replace(line, "");
            var words = line.TrimStart();
            var indent = line.Length - words.Length;
            if (Fence().Match(words) is { Success: true } start)
            {
                Close();
                fence = (start.Value, indent);
                open.Kind = BlockKind.Code;
            }
            else if (words.Length == 0 || Rule().IsMatch(line)) Close();
            else if (Heading().Match(line) is { Success: true } heading)
            {
                Close();
                lists.Clear();
                open.Kind = BlockKind.Heading;
                lines.Add(heading.Groups[1].Value);
                Close();
            }
            else if (Item().Match(line) is { Success: true } item)
            {
                Close();
                var from = item.Groups[1].Value.Replace("\t", "    ").Length;
                while (lists.Count > 0 && from < lists[^1]) lists.RemoveAt(lists.Count - 1);
                if (lists.Count == 0 || from >= lists[^1] + 2) lists.Add(from);
                var marker = item.Groups[2].Value;
                open = (BlockKind.Item, char.IsDigit(marker[0]) ? marker : Dot, Math.Min(lists.Count - 1, 3));
                lines.Add(item.Groups[3].Value);
            }
            // It's asked not to use tables, but some models do anyway. Not all of them have a line on either side.
            else if (Ruler().IsMatch(words) && (words[0] == '|' || lines.Count > 0 && lines[^1].Contains('|')))
            {
                if (!table && words[0] != '|') lines[^1] = Cells(lines[^1]);
                table = true;
            }
            else if (words is ['|', .., '|'] || table && words.Contains('|')) lines.Add(Cells(words));
            else
            {
                if (lines.Count == 0 && indent == 0) lists.Clear();
                lines.Add(words);
            }
        }
        Close();
        return blocks;
    }

    private static string Cells(string row) =>
        string.Join(" · ", Bar().Split(row).Select(cell => NewLine().Replace(cell.Replace("\\|", "|"), ", ").Trim()).Where(cell => cell.Length > 0));

    /// <summary>The same without any marks, for pasting anywhere.</summary>
    public static string Plain(string text)
    {
        var plain = new System.Text.StringBuilder();
        AnswerBlock? last = null;
        foreach (var block in Read(text))
        {
            if (last is not null) plain.Append(last.Kind == BlockKind.Item && block.Kind == BlockKind.Item ? "\n" : "\n\n");
            if (block.Kind == BlockKind.Item) plain.Append(' ', block.Level * 2).Append(block.Marker).Append(' ');
            plain.Append(block.Text);
            last = block;
        }
        return plain.ToString();
    }

    /// <summary>
    /// The same for a voice to read: without marks, with the name of a site instead of its whole address, and in pieces
    /// that are quick to get ready one after the other.
    /// </summary>
    public static IReadOnlyList<string> Aloud(string text)
    {
        const int Enough = 300;
        var pieces = new List<string>();
        var blocks = Read(text);
        // Nobody can follow a page of code by ear. If that's all there is, though, it's what they asked for.
        var some = blocks.Where(block => block.Kind != BlockKind.Code || !block.Text.Contains('\n')).ToList();
        foreach (var block in some.Count > 0 ? some : blocks)
        {
            var said = string.Concat(block.Words.Where(words => !words.SpellsOut).Select(words => words.Text));
            said = Stray().Replace(Address().Replace(said, "${site}"), "");
            // Without an ending, a voice runs one line of a list or a table into the next.
            said = string.Join(" ", said.Split('\n').Select(line => line.Contains(" · ") ? Ended(line.Replace(" · ", ", ")) : line.Trim()));
            if (!said.Any(char.IsLetterOrDigit)) continue;
            said = Ended(block.Kind == BlockKind.Item && block.Marker != Dot ? $"{block.Marker} {said}" : said);
            if (pieces.Count > 0 && pieces[^1].Length + said.Length < Enough) pieces[^1] += " " + said;
            else pieces.Add(said);
        }
        return pieces;

        static string Ended(string line) => line.Trim() is var words && words.Length > 0 && !".!?…:;,。！？：；".Contains(words[^1]) ? words + "." : words;
    }

    /// <summary>Whether it's written from right to left, going by the first letter.</summary>
    public static bool RightToLeft(string text)
    {
        foreach (var letter in text)
        {
            if (letter is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFE') return true;
            if (char.IsLetter(letter)) return false;
        }
        return false;
    }

    /// <summary>The page an address leads to, or null if it isn't one, or is written to look like another.</summary>
    private static Uri? Page(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var page) && page.Scheme is "http" or "https" && page.Host.Length > 0 && page.UserInfo.Length == 0 ? page : null;

    /// <summary>Which site a link leads to, in letters that can't be mistaken for others.</summary>
    public static string Site(Uri link) => Bare(link.IdnHost) + (link.IsDefaultPort ? "" : $":{link.Port}");

    /// <summary>Whether a link's words already say which site it leads to.</summary>
    public static bool Names(string words, Uri link)
    {
        words = words.Trim();
        if (words.IndexOf("://", StringComparison.Ordinal) is > 0 and var scheme) words = words[(scheme + 3)..];
        (words, var site) = (Bare(words), Site(link));
        return words.StartsWith(site, StringComparison.OrdinalIgnoreCase) && (words.Length == site.Length || words[site.Length] is '/' or '?' or '#') && !words.Any(char.IsWhiteSpace);
    }

    private static string Bare(string site) => site.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? site[4..] : site;

    /// <summary>Takes off the last line if it says what to look up, which is asked for along with questions about a picture.</summary>
    public static (string Text, string? Search) SplitSearch(string text) =>
        Search().Match(text) is { Success: true } found && found.Index > 0 ? (text[..found.Index].TrimEnd(), found.Groups[1].Value.Trim()) : (text, null);

    /// <param name="link">What all of it leads to, if these are the words of a link.</param>
    private static List<AnswerWords> Inline(string text, bool bold = false, bool italic = false, Uri? link = null, bool inLink = false)
    {
        var words = new List<AnswerWords>();
        var at = 0;
        foreach (Match mark in Marks().Matches(text))
        {
            if (mark.Index > at) words.Add(new AnswerWords(text[at..mark.Index], bold, italic, Link: link));
            at = mark.Index + mark.Length;
            if (mark.Groups["code"] is { Success: true } code) words.Add(new AnswerWords(code.Value, bold, italic, Code: true, link));
            else if (mark.Groups["both"] is { Success: true } both) words.AddRange(Inline(both.Value, true, true, link, inLink));
            else if (mark.Groups["bold"] is { Success: true } strong) words.AddRange(Inline(strong.Value, true, italic, link, inLink));
            else if (mark.Groups["italic"] is { Success: true } slanted) words.AddRange(Inline(slanted.Value, bold, true, link, inLink));
            else if (mark.Groups["plain"] is { Success: true } plain) words.Add(new AnswerWords(plain.Value, bold, italic, Link: link));
            else if (inLink) words.Add(new AnswerWords(mark.Value, bold, italic, Link: link));
            else if (mark.Groups["bare"] is { Success: true } bare) words.Add(new AnswerWords(bare.Value, bold, italic, Link: Page(bare.Value)));
            else
            {
                // The address is spelled out rather than hidden behind the words, because a web page may have suggested it.
                var (label, address) = (mark.Groups["label"].Value, mark.Groups["address"].Value);
                var page = Page(address);
                words.AddRange(Inline(label, bold, italic, page, inLink: true));
                if (label != address) words.Add(new AnswerWords($" ({address})", bold, italic, Link: page, SpellsOut: true));
            }
        }
        if (at < text.Length) words.Add(new AnswerWords(text[at..], bold, italic, Link: link));
        return words;
    }

    [GeneratedRegex(@"\n\s*[*_]*Search:[*_]*\s*[""“]?([^\n]{2,120}?)[""”*_]*\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Search();
    [GeneratedRegex(@"^\s{0,3}#{1,6}\s+(.+?)\s*#*$")]
    private static partial Regex Heading();
    [GeneratedRegex(@"^(\s*)([-*+•]|\d{1,3}[.)])\s+(.+)$")]
    private static partial Regex Item();
    [GeneratedRegex(@"^\s*([-*_])(\s*\1){2,}\s*$")]
    private static partial Regex Rule();
    [GeneratedRegex(@"^(?=.*\|)(?=.*(--|:-|-:))[|:\-\s]+$")]
    private static partial Regex Ruler();
    [GeneratedRegex(@"^\s*(>\s?)+")]
    private static partial Regex Quote();
    [GeneratedRegex(@"^(`{3,}(?=[^`]*$)|~{3,})")]
    private static partial Regex Fence();
    [GeneratedRegex(@"(?<!\\)\|")]
    private static partial Regex Bar();
    [GeneratedRegex(@"\s*<br\s*/?>\s*", RegexOptions.IgnoreCase)]
    private static partial Regex NewLine();
    // Invisible, and can make a link's words or address read as something else.
    [GeneratedRegex(@"[\u202A-\u202E\u2066-\u2069]")]
    private static partial Regex Reordering();
    // Marks that didn't come in pairs, or that nothing here knows. A star between two numbers is something else.
    [GeneratedRegex(@"(?<!\S)(#{1,6}|>)(?=\s)|\*{2,}|~{2,}|`+|(?<![\w\s])[*_]+|[*_]+(?![\w\s*_])|(?<=\w)[*_]+(?=\s|$)|(?<=\s|^)[*_]+(?=\w)")]
    private static partial Regex Stray();
    [GeneratedRegex(@"(?:https?://(?:www\.)?|\bwww\.)(?<site>[^\s/?#:<>""()]+)(?:[^\s<>""]*[^\s<>"".,;:!?'*_)\]])?", RegexOptions.IgnoreCase)]
    private static partial Regex Address();
    // Marks only count when they hug the words, so that 2 * 3 * 4 and some_file_name stay as they are.
    [GeneratedRegex("""
        (?<!`)(?<ticks>`+)(?!`)[ ]?(?<code>[^\n]*?[^`\n])[ ]?(?<!`)\k<ticks>(?!`)
        |\*\*\*(?=\S)(?<both>[^*\n]+?)(?<=\S)\*\*\*
        |\*\*(?=\S)(?<bold>(?:[^*\n]|\*(?!\*)|\*(?=\*\*(?!\*)))+?)(?<=\S)\*\*(?!\*)
        |(?<!\w)__(?=\S)(?<bold>.+?)(?<=\S)__(?!\w)
        |(?<![\w*])\*(?=[^\s*])(?<italic>(?:[^*\n]|\*\*[^*\n]+\*\*)+?)(?<=\S)\*(?![\w*])
        |(?<!\w)_(?=[^\s_])(?<italic>[^_\n]+?)(?<=\S)_(?!\w)
        |!?\[(?<label>(?:[^\[\]\n]|\[[^\[\]\n]*\])+)\]\(<?(?<address>(?:[^\s()<>]|\([^\s()<>]*\))+)>?(?:\s+(?:"[^"\n]*"|'[^'\n]*'))?\)
        |<(?<bare>https?://[^\s<>]+)>
        |(?<!\w)(?<bare>https?://(?:[^\s()<>"`。，、）」]|\([^\s()<>"`]*\))*(?:[^\s()<>"`。，、）」.,;:!?'*_\]]|\([^\s()<>"`]*\)))
        |\\(?<plain>\$)(?=\d)
        |(?<![\w:\\])\\(?<plain>[\#~>]|\*(?=\s))
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Marks();
}
