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

    [Fact]
    public void Odd_text_does_not_hold_it_up()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var part in new[] { "**a ", "*a", "_a ", "`", "[a](", "| ", "- - ", "> > " }) AnswerText.Read(string.Concat(Enumerable.Repeat(part, 5000)));
        // It takes a few seconds, and a slow machine needs longer. If it grew out of hand, it would take minutes.
        Assert.True(clock.ElapsedMilliseconds < 20_000, $"Took {clock.ElapsedMilliseconds} ms.");
    }
}
