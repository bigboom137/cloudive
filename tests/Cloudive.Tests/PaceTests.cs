using Cloudive.Phone;

namespace Cloudive.Tests;

public class PaceTests
{
    private const string Text = "Dry until six, then rain. Take a coat!";

    private static string Word(string text, double seconds, double speed = 1)
    {
        var (start, end) = Pace.WordAt(text, seconds, speed);
        return text[start..end];
    }

    [Fact]
    public void Goes_from_the_first_word_to_the_last()
    {
        Assert.Equal("Dry", Word(Text, 0));
        Assert.Equal("coat!", Word(Text, 60));
    }

    [Fact]
    public void Never_skips_a_word_or_goes_back()
    {
        var said = Enumerable.Range(0, 600).Select(i => Word(Text, i / 100.0)).ToList();
        Assert.Equal(Text.Split(' '), said.Where((word, i) => i == 0 || word != said[i - 1]));
    }

    [Fact]
    public void Keeps_up_with_a_faster_voice() => Assert.Equal(Word(Text, 2), Word(Text, 1, speed: 2));

    [Fact]
    public void Follows_languages_without_spaces()
    {
        Assert.Equal("今", Word("今天下雨", 0));
        Assert.Equal("雨", Word("今天下雨", 10));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("a")]
    [InlineData("\n\nHi  there \n")]
    public void Stays_within_the_words(string text)
    {
        for (var seconds = 0.0; seconds < 5; seconds += 0.05)
        {
            var (start, end) = Pace.WordAt(text, seconds, 1);
            Assert.InRange(start, 0, text.Length);
            Assert.InRange(end, start, text.Length);
        }
    }
}
