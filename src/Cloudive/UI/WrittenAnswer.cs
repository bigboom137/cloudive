using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Cloudive.Agent;

namespace Cloudive.UI;

/// <summary>Writes out an answer's headings, lists, links and so on.</summary>
internal static class WrittenAnswer
{
    /// <param name="open">What to do with a link. Returns whether that worked.</param>
    public static void Add(BlockCollection to, string text, double size, Func<Uri, bool> open)
    {
        AnswerBlock? last = null;
        foreach (var block in AnswerText.Read(text))
        {
            var paragraph = new Paragraph { Margin = new Thickness(0) };
            paragraph.Inlines.AddRange(Write(block, open));
            // Lists and their marks have to turn around too.
            var direction = block.Kind != BlockKind.Code && AnswerText.RightToLeft(block.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            paragraph.FlowDirection = direction;
            var gap = last is null ? 0 : block.Kind == BlockKind.Heading ? size : block.Kind == BlockKind.Item && last.Kind == BlockKind.Item ? size * 0.25 : last.Kind == BlockKind.Heading ? size * 0.35 : size * 0.7;
            last = block;
            if (block.Kind == BlockKind.Item)
            {
                var number = int.TryParse(block.Marker.TrimEnd('.', ')'), out var n) ? n : 0;
                to.Add(new List(new ListItem(paragraph))
                {
                    MarkerStyle = number > 0 ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                    StartIndex = Math.Max(1, number),
                    Margin = new Thickness(block.Level * size * 1.4, gap, 0, 0),
                    Padding = new Thickness(size * 1.6, 0, 0, 0),
                    FlowDirection = direction,
                });
                continue;
            }
            paragraph.Margin = new Thickness(0, gap, 0, 0);
            if (block.Kind == BlockKind.Heading) (paragraph.FontSize, paragraph.LineHeight, paragraph.FontWeight) = (size * 1.2, size * 1.6, FontWeights.SemiBold);
            if (block.Kind == BlockKind.Code)
            {
                paragraph.Padding = new Thickness(size * 0.8, size * 0.5, size * 0.8, size * 0.5);
                paragraph.SetResourceReference(TextElement.BackgroundProperty, "Haze");
            }
            to.Add(paragraph);
        }
    }

    private static IEnumerable<Inline> Write(AnswerBlock block, Func<Uri, bool> open)
    {
        for (var i = 0; i < block.Words.Count; i++)
        {
            if (block.Words[i] is not { Link: { } link } words)
            {
                yield return Write(block.Words[i], inCode: block.Kind == BlockKind.Code);
                continue;
            }
            // Its words, which can be in more than one style. The address after them comes down to the site here, since the rest is in the tooltip.
            var label = "";
            var hyperlink = new Hyperlink { NavigateUri = link };
            for (; i < block.Words.Count && block.Words[i] is { SpellsOut: false } word && word.Link == link; i++)
            {
                hyperlink.Inlines.Add(Write(word, inCode: false));
                label += word.Text;
            }
            // Unless the words are that same site already, so that they can't pass for a different one.
            if (!AnswerText.Names(label, link)) hyperlink.Inlines.Add(new Run($" ({AnswerText.Site(link)})"));
            if (i >= block.Words.Count || !block.Words[i].SpellsOut) i--;

            var address = Address(link);
            hyperlink.ToolTip = new TextBlock { Text = address, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 };
            AutomationProperties.SetHelpText(hyperlink, address);
            hyperlink.SetResourceReference(TextElement.ForegroundProperty, "Sky");
            hyperlink.RequestNavigate += (_, e) =>
            {
                e.Handled = true;
                if (!open(link)) hyperlink.ToolTip = $"Couldn't open your browser. The page is {address}";
            };
            yield return hyperlink;
        }
    }

    /// <summary>All of an address, with the site in letters that can't be mistaken for others.</summary>
    private static string Address(Uri link) => new UriBuilder(link) { Host = link.IdnHost }.Uri.AbsoluteUri;

    private static Run Write(AnswerWords words, bool inCode)
    {
        var run = new Run(words.Text);
        if (words.Bold) run.FontWeight = FontWeights.SemiBold;
        if (words.Italic) run.FontStyle = FontStyles.Italic;
        if (!words.Code) return run;
        run.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        if (!inCode) run.SetResourceReference(TextElement.BackgroundProperty, "Haze");
        return run;
    }
}
