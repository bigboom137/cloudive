using System.Text.RegularExpressions;

namespace Cloudive.Agent;

internal enum BlockKind { Paragraph, Heading, Item, Code }

/// <summary>Some words that all look the same.</summary>
internal sealed record AnswerWords(string Text, bool Bold = false, bool Italic = false, bool Code = false);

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
        var fenced = false;

        void Close()
        {
            if (lines.Count > 0)
            {
                var whole = string.Join("\n", lines);
                blocks.Add(new AnswerBlock(open.Kind, open.Kind == BlockKind.Code ? [new AnswerWords(whole, Code: true)] : Inline(whole), open.Marker, open.Level));
            }
            lines.Clear();
            open = (BlockKind.Paragraph, "", 0);
        }

        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.TrimStart().StartsWith("```"))
            {
                Close();
                fenced = !fenced;
                if (fenced) open.Kind = BlockKind.Code;
            }
            else if (fenced) lines.Add(line);
            else if (line.Length == 0 || Rule().IsMatch(line)) Close();
            else if (Heading().Match(line) is { Success: true } heading)
            {
                Close();
                open.Kind = BlockKind.Heading;
                lines.Add(heading.Groups[1].Value);
                Close();
            }
            else if (Item().Match(line) is { Success: true } item)
            {
                Close();
                var marker = item.Groups[2].Value;
                open = (BlockKind.Item, char.IsDigit(marker[0]) ? marker : Dot, Math.Min(item.Groups[1].Value.Replace("\t", "  ").Length / 2, 3));
                lines.Add(item.Groups[3].Value);
            }
            else if (line.TrimStart() is ['|', .., '|'] row)
            {
                // It's asked not to use tables, but some models do anyway.
                if (!Ruler().IsMatch(row)) lines.Add(string.Join(" · ", row.Trim('|').Split('|').Select(cell => cell.Trim()).Where(cell => cell.Length > 0)));
            }
            else lines.Add(Quote().Replace(line, "").Trim());
        }
        Close();
        return blocks;
    }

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

    /// <summary>Takes off the last line if it says what to look up, which is asked for along with questions about a picture.</summary>
    public static (string Text, string? Search) SplitSearch(string text) =>
        Search().Match(text) is { Success: true } found && found.Index > 0 ? (text[..found.Index].TrimEnd(), found.Groups[1].Value.Trim()) : (text, null);

    private static List<AnswerWords> Inline(string text, bool bold = false, bool italic = false)
    {
        var words = new List<AnswerWords>();
        var at = 0;
        foreach (Match mark in Marks().Matches(text))
        {
            if (mark.Index > at) words.Add(new AnswerWords(text[at..mark.Index], bold, italic));
            at = mark.Index + mark.Length;
            if (mark.Groups["code"] is { Success: true } code) words.Add(new AnswerWords(code.Value, bold, italic, Code: true));
            else if (mark.Groups["bold"] is { Success: true } strong) words.AddRange(Inline(strong.Value, true, italic));
            else if (mark.Groups["italic"] is { Success: true } slanted) words.AddRange(Inline(slanted.Value, bold, true));
            else
            {
                // The address is spelled out rather than hidden behind the words, because a web page may have suggested it.
                var (label, address) = (mark.Groups["label"].Value, mark.Groups["address"].Value);
                words.AddRange(Inline(label, bold, italic));
                if (label != address) words.Add(new AnswerWords($" ({address})", bold, italic));
            }
        }
        if (at < text.Length) words.Add(new AnswerWords(text[at..], bold, italic));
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
    [GeneratedRegex(@"^[|:\-\s]+$")]
    private static partial Regex Ruler();
    [GeneratedRegex(@"^\s*(>\s?)+")]
    private static partial Regex Quote();
    // Marks only count when they hug the words, so that 2 * 3 * 4 and some_file_name stay as they are.
    [GeneratedRegex("""
        `(?<code>[^`\n]+)`
        |\*\*(?=\S)(?<bold>.+?)(?<=\S)\*\*
        |(?<!\w)__(?=\S)(?<bold>.+?)(?<=\S)__(?!\w)
        |(?<![\w*])\*(?=[^\s*])(?<italic>[^*\n]+?)(?<=\S)\*(?![\w*])
        |(?<!\w)_(?=[^\s_])(?<italic>[^_\n]+?)(?<=\S)_(?!\w)
        |!?\[(?<label>[^\]\n]+)\]\((?<address>[^\s)]+)\)
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Marks();
}
