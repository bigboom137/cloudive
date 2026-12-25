using Cloudive.Agent;
using Cloudive.Phone;

namespace Cloudive.Tests;

public sealed class ChatSearchTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 24, 12, 0, 0, DateTimeOffset.Now.Offset);
    private static Turn Me(string text, double daysAgo = 0) => new(From.Person, text, Noon.AddDays(-daysAgo));
    private static Turn It(string text, double daysAgo = 0) => new(From.Cloudive, text, Noon.AddDays(-daysAgo));
    private static Chat Of(params Turn[] turns) => new() { Turns = [.. turns] };
    private static List<Found> Find(string words, params Chat[] chats) => ChatSearch.Find(chats, words);
    private static IEnumerable<string> Marked(Found found) => found.Marks.Select(m => found.Around.Substring(m.From, m.Length));

    [Fact]
    public void Finds_titles_and_messages_in_the_order_they_came()
    {
        Chat tea = Of(Me("How do I make tea?"), It("Boil some water.")), named = Of(Me("Hello")), other = Of(Me("Set a timer"), It("Tea is ready in 4 minutes."));
        named.Name = "Tea shop";
        var found = Find("tea", tea, named, other, Of(Me("Steam")));
        Assert.Equal([tea, named, other], found.Take(3).Select(f => f.Chat));
        Assert.Equal(["How do I make tea?", "", "Tea is ready in 4 minutes."], found.Take(3).Select(f => f.Around));
        Assert.Null(found[1].Turn);
        Assert.Equal(["Tea"], Marked(found[2]));
        Assert.Empty(Find("coffee", tea, named, other));
        Assert.Empty(Find("  ", tea));
    }

    [Fact]
    public void Case_accents_and_order_do_not_matter()
    {
        var chat = Of(It("The Café Zürich opens at nine."));
        var found = Assert.Single(Find("zurich CAFE", chat));
        Assert.Equal(["Café", "Zürich"], Marked(found).Order());
        // All of the words have to be there.
        Assert.Empty(Find("cafe berlin", chat));
    }

    [Fact]
    public void Shows_the_words_around_it_on_one_line_and_without_marks()
    {
        var chat = Of(It($"# Tea\n{string.Join(' ', Enumerable.Repeat("before", 60))}\n- a **blue** teapot 🫖\n{string.Join(' ', Enumerable.Repeat("after", 60))}"));
        var found = Assert.Single(Find("blue teapot", chat));
        Assert.StartsWith("…before", found.Around);
        Assert.EndsWith("after…", found.Around);
        Assert.Contains("a blue teapot 🫖 after", found.Around);
        Assert.DoesNotContain('\n', found.Around);
        Assert.InRange(found.Around.Length, 60, 160);
        Assert.Equal(["blue", "teapot"], Marked(found));
    }

    [Fact]
    public void Finds_what_was_said_last_and_not_what_went_wrong()
    {
        var chat = Of(Me("About trains", 2), It("Trains run daily.", 1), new Turn(From.Trouble, "No trains today", Noon));
        Assert.Equal("Trains run daily.", Assert.Single(Find("trains", chat)).Turn!.Text);
        Assert.Empty(Find("today", chat));
        // A mark isn't a word.
        Assert.Empty(Find("**", Of(Me("How is it?"), It("It's **very** good"))));
    }

    [Fact]
    public void Long_words_and_odd_ones_do_no_harm()
    {
        var chat = Of(Me(new string('x', 5000) + "🫖" + new string('y', 5000)));
        Assert.InRange(Assert.Single(Find("🫖", chat)).Around.Length, 1, 200);
        Assert.NotNull(Find("\u200D", chat));
        Assert.NotNull(Find("\u0301", chat));
        Assert.Equal("東京の天気は？", Assert.Single(Find("天気", Of(Me("東京の天気は？")))).Around);
    }

    private static string Day(DateTimeOffset at) => $"{at.Day} {at.Month}";

    [Fact]
    public void Writes_a_chat_out_as_text()
    {
        var chat = Of(Me("What's this?", 1) with { Picture = [1] }, It("# A teapot\n**Blue**", 1), new Turn(From.Trouble, "No internet", Noon), Me("Thanks"));
        Assert.Equal("What's this?\n\n23 12\n\nMe: What's this? (with a picture)\n\nCloudive: A teapot\n\nBlue\n\n24 12\n\nMe: Thanks", ChatText.Of(chat, Day));
        Assert.Equal("What's this?\n\n(What was said before this has been left out.)\n\n24 12\n\nMe: Thanks", ChatText.Of(chat, Day, most: 20));
        chat.Name = "Teapot";
        Assert.StartsWith("Teapot\n\n", ChatText.Of(chat, Day));
        Assert.InRange(ChatText.Of(Of(Me(new string('x', 1_000_000))), Day).Length, 1, 201_000);
    }
}
