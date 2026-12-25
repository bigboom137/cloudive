using Cloudive.Agent;

namespace Cloudive.Tests;

public class AnswerTextTests
{
    /// <summary>One line per block, with what makes it different spelled out.</summary>
    private static string Outline(string text) => string.Join("|", AnswerText.Read(text).Select(block =>
        $"{block.Kind switch { BlockKind.Heading => "H ", BlockKind.Code => "C ", BlockKind.Item => new string('>', block.Level) + block.Marker + " ", _ => "" }}" +
        string.Concat(block.Words.Select(w => (w.Bold ? "<b>" : "") + (w.Italic ? "<i>" : "") + (w.Code && block.Kind != BlockKind.Code ? "<c>" : "") + w.Text + (w.Bold || w.Italic || w.Code && block.Kind != BlockKind.Code ? "</>" : "")))));

    [Theory]
    [InlineData("", "")]
    [InlineData(" \n \n", "")]
    [InlineData("Done.", "Done.")]
    [InlineData("One\r\ntwo\r\n\r\nthree", "One\ntwo|three")]
    [InlineData("## Flights ##\nTwo of them", "H Flights|Two of them")]
    [InlineData("- a\n- b\n  - c\n1. d\n12) e", "• a|• b|>• c|1. d|12) e")]
    [InlineData("- a\n  more of a", "• a\nmore of a")]
    [InlineData("a\n\n---\n\n* * *\nb", "a|b")]
    [InlineData("> said\n> more", "said\nmore")]
    [InlineData("```sh\n- not an item\n\n  **not bold**\n```\nafter", "C - not an item\n\n  **not bold**|after")]
    [InlineData("```\nnever closed", "C never closed")]
    [InlineData("| Name | Price |\n|:--|--:|\n| TAP | $412 |", "Name · Price\nTAP · $412")]
    [InlineData("**Bold** and *slanted* and `x*y*z`", "<b>Bold</> and <i>slanted</> and <c>x*y*z</>")]
    [InlineData("**both *of them* here**", "<b>both </><b><i>of them</><b> here</>")]
    [InlineData("See [TAP](https://flytap.com/a) or [https://x.y](https://x.y)", "See TAP (https://flytap.com/a) or https://x.y")]
    // Lists some models write with four spaces a level, or three.
    [InlineData("- a\n    - b\n        - c\n    - d\n- e", "• a|>• b|>>• c|>• d|• e")]
    [InlineData("1. a\n   - b\n      - c\n2. d", "1. a|>• b|>>• c|2. d")]
    [InlineData("  - a\n  - b\n\nText\n\n- c", "• a|• b|Text|• c")]
    [InlineData("1. a\n\n2. b\n\t- c", "1. a|2. b|>• c")]
    // Code on one line, code with a fence in it, and other fences.
    [InlineData("Run:\n```npm install```\nThen **go**.", "Run:\n<c>npm install</>\nThen <b>go</>.")]
    [InlineData("````md\n```js\nx\n```\n````\nafter", "C ```js\nx\n```|after")]
    [InlineData("~~~\n**x**\n~~~\nafter", "C **x**|after")]
    [InlineData("1. a\n   ```\n   x\n     y\n   ```\n2. b", "1. a|C x\n  y|2. b")]
    [InlineData("Use ``a`b`` here", "Use <c>a`b</> here")]
    [InlineData("> - a\n> - b", "• a|• b")]
    [InlineData("Name | Price\n--- | ---\nTAP | $412\n\na | b", "Name · Price\nTAP · $412|a | b")]
    [InlineData("| a<br>b | c\\|d | - |\n| - | - | - |", "a, b · c|d · -\n- · - · -")]
    [InlineData("***all*** and **bold *both***, *thin **both***", "<b><i>all</> and <b>bold </><b><i>both</>, <i>thin </><b><i>both</>")]
    [InlineData("It's \\$5, 5 \\* 3 and C:\\*", "It's $5, 5 * 3 and C:\\*")]
    [InlineData("[Lisbon](https://en.wikipedia.org/wiki/Lisbon_(city)).", "Lisbon (https://en.wikipedia.org/wiki/Lisbon_(city)).")]
    [InlineData("[TAP](https://flytap.com \"Book\") and [[1]](https://x.y)", "TAP (https://flytap.com) and [1] (https://x.y)")]
    [InlineData("See <https://x.y/_a_/b>, https://x.y/_a_/b_c.", "See https://x.y/_a_/b, https://x.y/_a_/b_c.")]
    // None of these are marks.
    [InlineData("2 * 3 * 4 is 24, some_file_name.txt, C:\\_a\\_b, #5, 5*3, **", "2 * 3 * 4 is 24, some_file_name.txt, C:\\_a\\_b, #5, 5*3, **")]
    [InlineData("-5 degrees\n2024 was good.\n3.5 stars", "-5 degrees\n2024 was good.\n3.5 stars")]
    public void Reads_marks(string text, string expected) => Assert.Equal(expected, Outline(text));

    [Fact]
    public void Copies_without_marks() => Assert.Equal("Flights\n\nTwo:\n\n1. TAP, $412\n  • one stop\n\nBook at TAP (https://flytap.com)",
        AnswerText.Plain("# Flights\nTwo:\n\n1. **TAP**, $412\n   - one stop\n\nBook at [TAP](https://flytap.com)"));

    [Theory]
    [InlineData("A teapot.\n\nSearch: blue Dutch teapot", "A teapot.", "blue Dutch teapot")]
    [InlineData("A teapot.\n**Search:** \"Delft teapot\"\n", "A teapot.", "Delft teapot")]
    [InlineData("Search: only this", "Search: only this", null)]
    [InlineData("Tap Search: it's at the top.\nThen type.", "Tap Search: it's at the top.\nThen type.", null)]
    [InlineData("A teapot.", "A teapot.", null)]
    public void Splits_off_what_to_search_for(string text, string rest, string? look) => Assert.Equal((rest, look), AnswerText.SplitSearch(text));

    [Theory]
    [InlineData("[TAP](https://www.flytap.com/a)", "TAP>https://www.flytap.com/a; (https://www.flytap.com/a)>https://www.flytap.com/a")]
    [InlineData("Go to (https://x.y/a_(b)), or https://x.y/c.", "Go to (;https://x.y/a_(b)>https://x.y/a_(b);), or ;https://x.y/c>https://x.y/c;.")]
    [InlineData("**https://x.y/a**", "https://x.y/a>https://x.y/a")]
    [InlineData("[**a** `b`](http://x.y/)", "a>http://x.y/; >http://x.y/;b>http://x.y/; (http://x.y/)>http://x.y/")]
    // Only web pages, and none that are written to look like another.
    [InlineData("[a](file:///C:/x.exe) [b](javascript:x) [c](mailto:a@b.c)", "a; (file:///C:/x.exe); ;b; (javascript:x); ;c; (mailto:a@b.c)")]
    [InlineData("https://google.com@evil.example/", "https://google.com@evil.example/")]
    [InlineData("[a](\\\\server\\share) `https://x.y`", "a; (\\\\server\\share); ;https://x.y")]
    public void Finds_links(string text, string expected) => Assert.Equal(expected,
        string.Join(";", AnswerText.Read(text).SelectMany(block => block.Words).Select(words => words.Text + (words.Link is { } link ? $">{link.AbsoluteUri}" : ""))));

    [Theory]
    [InlineData("flytap.com", "https://www.flytap.com/en", true)]
    [InlineData("https://www.flytap.com/en", "https://www.flytap.com/en", true)]
    [InlineData("FlyTAP.com/deals", "https://flytap.com/other", true)]
    [InlineData("localhost:8080", "http://localhost:8080/", true)]
    [InlineData("TAP", "https://flytap.com", false)]
    [InlineData("https://mybank.com", "https://evil.example/mybank.com", false)]
    [InlineData("mybank.com", "https://mybank.com.evil.example", false)]
    [InlineData("mybank.com.evil", "https://mybank.com", false)]
    // A Cyrillic а.
    [InlineData("https://\u0430pple.com", "https://\u0430pple.com", false)]
    public void Knows_when_a_link_says_where_it_leads(string words, string link, bool names) => Assert.Equal(names, AnswerText.Names(words, new Uri(link)));

    [Fact]
    public void Links_show_their_site_in_plain_letters()
    {
        Assert.Equal("xn--pple-43d.com", AnswerText.Site(new Uri("https://www.\u0430pple.com/login")));
        Assert.Equal("localhost:8080", AnswerText.Site(new Uri("http://localhost:8080/a")));
        // Marks that turn text around could make a link's words cover up its address.
        Assert.Equal("moc.elgoog (https://evil.example)", AnswerText.Read("[\u202Emoc.elgoog](https://evil.example)")[0].Text);
    }

    [Theory]
    [InlineData("**Done.** The file is `notes.txt`", "Done. The file is notes.txt.")]
    [InlineData("## Flights\n1. **TAP**: $412\n2. United\n   - Nonstop", "Flights. 1. TAP: $412. 2. United. Nonstop.")]
    [InlineData("Book at [TAP](https://www.flytap.com/en-us/?a=b) or https://www.united.com/en/us, then call.", "Book at TAP or united.com, then call.")]
    [InlineData("See https://x.y/a_b/c?d=e.", "See x.y.")]
    [InlineData("| A | B |\n|---|---|\n| 1 | 2 |", "A, B. 1, 2.")]
    [InlineData("Run this:\n```\na\nb\n```\nThat's all", "Run this: That's all.")]
    [InlineData("```\na\nb\n```", "a b.")]
    [InlineData("A ~~mistake~~, **left open, and a * at 2 * 3", "A mistake, left open, and a * at 2 * 3.")]
    [InlineData("---\n***", "")]
    public void Reads_out_no_marks(string text, string expected) => Assert.Equal(expected, string.Join("|", AnswerText.Aloud(text)));

    [Fact]
    public void Reads_out_long_answers_in_pieces()
    {
        var pieces = AnswerText.Aloud(string.Join("\n\n", Enumerable.Repeat("A paragraph of about sixty letters, which is not that long.", 40)));
        Assert.InRange(pieces.Count, 7, 12);
        Assert.All(pieces, piece => Assert.InRange(piece.Length, 100, 360));
    }

    [Theory]
    [InlineData("שלום, Cloudive", true)]
    [InlineData("1. مرحبا", true)]
    [InlineData("Cloudive שלום", false)]
    [InlineData("123", false)]
    public void Tells_which_way_it_reads(string text, bool rightToLeft) => Assert.Equal(rightToLeft, AnswerText.RightToLeft(text));

    [Fact]
    public void Odd_text_does_not_hold_it_up()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var part in new[] { "**a ", "*a", "_a ", "`", "[a](", "| ", "- - ", "> > ", "[", "``a`", "https://(", "***a", "*a **b" }) AnswerText.Read(string.Concat(Enumerable.Repeat(part, 5000)));
        // It takes a few seconds, and a slow machine needs longer. If it grew out of hand, it would take minutes.
        Assert.True(clock.ElapsedMilliseconds < 20_000, $"Took {clock.ElapsedMilliseconds} ms.");
    }
}
