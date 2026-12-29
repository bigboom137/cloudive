using System.Text;
using Cloudive.Agent;

namespace Cloudive.UI;

/// <summary>Writes out an answer's headings, lists, links and so on.</summary>
internal static class WrittenAnswer
{
    /// <param name="size">How large the letters are.</param>
    /// <param name="open">What to do with a link. Returns whether that worked.</param>
    public static void Add(Gtk.Box to, string text, double size, Func<Uri, bool> open)
    {
        AnswerBlock? last = null;
        foreach (var block in AnswerText.Read(text))
        {
            var label = Label(Markup(block), block.Kind == BlockKind.Heading ? size * 1.2 : size, open);
            var backwards = block.Kind != BlockKind.Code && AnswerText.RightToLeft(block.Text);
            var gap = last is null ? 0 : block.Kind == BlockKind.Heading ? size : block.Kind == BlockKind.Item && last.Kind == BlockKind.Item ? size * 0.25 : last.Kind == BlockKind.Heading ? size * 0.35 : size * 0.7;
            last = block;
            Gtk.Widget line = label;
            if (block.Kind == BlockKind.Item)
            {
                var marker = Label(Escape(block.Marker), size, open);
                marker.SetSelectable(false);
                marker.SetSizeRequest((int)(size * 1.4), -1);
                line = Ui.Row((int)(size * 0.4), marker.Place(down: Gtk.Align.Start), label.Place(wide: true)).Place(start: (int)(block.Level * size * 1.4));
            }
            if (block.Kind == BlockKind.Code) label.Class("code");
            // Lists and their marks have to turn around too.
            if (backwards)
            {
                line.SetDirection(Gtk.TextDirection.Rtl);
                label.SetDirection(Gtk.TextDirection.Rtl);
            }
            line.SetMarginTop((int)gap);
            to.Append(line);
        }
    }

    /// <summary>Words that can be selected and copied, with links that can be opened with the mouse or the keyboard.</summary>
    public static Gtk.Label Label(string markup, double size, Func<Uri, bool> open)
    {
        var label = Ui.Words("");
        label.SetMarkup(FormattableString.Invariant($"<span size=\"{(int)(size * 0.75 * 1024)}\" line_height=\"1.25\">{markup}</span>"));
        label.SetSelectable(true);
        label.OnActivateLink += (_, about) =>
        {
            if (Uri.TryCreate(about.Uri, UriKind.Absolute, out var link) && !open(link)) label.SetTooltipText($"Couldn't open your browser. The page is {Address(link)}");
            // Otherwise GTK would open it by itself, whatever it is.
            return true;
        };
        return label;
    }

    internal static string Markup(AnswerBlock block)
    {
        var text = new StringBuilder();
        for (var i = 0; i < block.Words.Count; i++)
        {
            if (block.Words[i] is not { Link: { } link })
            {
                text.Append(Markup(block.Words[i], inCode: block.Kind == BlockKind.Code));
                continue;
            }
            // Its words, which can be in more than one style. The address after them comes down to the site here, since the rest is in the tooltip.
            var (label, inside) = ("", new StringBuilder());
            for (; i < block.Words.Count && block.Words[i] is { SpellsOut: false } word && word.Link == link; i++)
            {
                inside.Append(Markup(word, inCode: false));
                label += word.Text;
            }
            // Unless the words are that same site already, so that they can't pass for a different one.
            if (!AnswerText.Names(label, link)) inside.Append(Escape($" ({AnswerText.Site(link)})"));
            if (i >= block.Words.Count || !block.Words[i].SpellsOut) i--;
            text.Append($"<a href=\"{Escape(link.AbsoluteUri)}\" title=\"{Escape(Escape(Address(link)))}\">{inside}</a>");
        }
        return block.Kind == BlockKind.Heading ? $"<b>{text}</b>" : text.ToString();
    }

    private static string Markup(AnswerWords words, bool inCode)
    {
        var text = Escape(words.Text);
        if (words.Bold) text = $"<b>{text}</b>";
        if (words.Italic) text = $"<i>{text}</i>";
        if (words.Code) text = inCode ? $"<tt>{text}</tt>" : $"<span font_family=\"monospace\" background=\"#{Skin.Now.Haze:X6}\">{text}</span>";
        return text;
    }

    public static string Escape(string text) => System.Security.SecurityElement.Escape(new string(text.Where(c => c is '\n' or '\t' || !char.IsControl(c)).ToArray())) ?? "";

    /// <summary>All of an address, with the site in letters that can't be mistaken for others.</summary>
    private static string Address(Uri link) => new UriBuilder(link) { Host = link.IdnHost }.Uri.AbsoluteUri;
}
