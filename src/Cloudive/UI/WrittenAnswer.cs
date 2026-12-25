using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Cloudive.Agent;

namespace Cloudive.UI;

/// <summary>Writes out an answer's headings, lists and so on.</summary>
internal static class WrittenAnswer
{
    public static void Add(BlockCollection to, string text, double size)
    {
        AnswerBlock? last = null;
        foreach (var block in AnswerText.Read(text))
        {
            var paragraph = new Paragraph { Margin = new Thickness(0) };
            foreach (var words in block.Words) paragraph.Inlines.Add(Write(words, inCode: block.Kind == BlockKind.Code));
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
