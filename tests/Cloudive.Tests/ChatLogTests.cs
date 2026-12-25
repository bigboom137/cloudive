using System.IO;
using Cloudive.Phone;

namespace Cloudive.Tests;

public sealed class ChatLogTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 24, 12, 0, 0, DateTimeOffset.Now.Offset);
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "cloudive-chats-" + Guid.NewGuid().ToString("N"));
    private DateTimeOffset _now = Noon;
    private TimeSpan? _keeps = ChatLog.Usual;

    private ChatLog Log => new(_folder, () => _now, () => _keeps);
    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true); }

    private static Turn Said(string text, double daysAgo = 0, From from = From.Person) => new(from, text, Noon.AddDays(-daysAgo));

    [Fact]
    public void Keeps_everything_about_a_chat()
    {
        var chat = new Chat { Turns = { new Turn(From.Person, "What's this? 🫖 \"é\"", Noon, null, [1, 2, 3]), new Turn(From.Cloudive, "# A teapot\n**Blue**", Noon, "blue teapot") } };
        Log.Save(chat);

        var read = Assert.Single(Log.All());
        Assert.Equal(chat.Id, read.Id);
        Assert.Equal(chat.Turns.Select(t => (t.From, t.Text, t.At, t.Look)), read.Turns.Select(t => (t.From, t.Text, t.At, t.Look)));
        Assert.Equal([1, 2, 3], read.Turns[0].Picture);
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public void Lists_the_latest_first()
    {
        Log.Save(new Chat { Turns = { Said("older", 3) } });
        Log.Save(new Chat { Turns = { Said("newest", 0) } });
        Log.Save(new Chat { Turns = { Said("oldest", 9), Said("but went on", 1) } });
        Assert.Equal(["newest", "oldest", "older"], Log.All().Select(c => c.Title));
    }

    [Fact]
    public void Throws_away_what_was_said_more_than_30_days_ago()
    {
        Log.Save(new Chat { Turns = { Said("gone", 31), Said("gone too", 30.1) } });
        var mixed = new Chat { Turns = { Said("first", 40), Said("second", 29.9), Said("third", 2) } };
        Log.Save(mixed);

        Assert.Equal(["second", "third"], Assert.Single(Log.All()).Turns.Select(t => t.Text));
        // From the phone, and not only from the list.
        var file = Assert.Single(Directory.GetFiles(_folder));
        Assert.DoesNotContain("first", File.ReadAllText(file));

        _now = Noon.AddDays(29);
        Assert.Empty(Log.All());
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public void Keeps_what_was_said_for_as_long_as_the_person_likes()
    {
        Log.Save(new Chat { Turns = { Said("old", 400), Said("last week", 8), Said("new", 1) } });
        _keeps = null;
        Assert.Equal(3, Assert.Single(Log.All()).Turns.Count);

        _keeps = TimeSpan.FromDays(7);
        Assert.Equal("new", Assert.Single(Assert.Single(Log.All()).Turns).Text);
        Assert.DoesNotContain("last week", File.ReadAllText(Assert.Single(Directory.GetFiles(_folder))));
    }

    [Fact]
    public void A_wrong_clock_does_not_keep_something_forever()
    {
        Log.Save(new Chat { Turns = { Said("from the year 2040", -5000) } });
        Assert.Empty(Log.All());
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public void A_broken_file_is_left_out_and_goes_in_the_end()
    {
        Log.Save(new Chat { Turns = { Said("fine") } });
        var broken = Path.Combine(_folder, "broken.json");
        File.WriteAllText(broken, "{ \"Turns\": [");
        File.SetLastWriteTimeUtc(broken, Noon.UtcDateTime);
        Assert.Equal("fine", Assert.Single(Log.All()).Title);
        Assert.True(File.Exists(broken));

        File.SetLastWriteTimeUtc(broken, Noon.AddDays(-31).UtcDateTime);
        Log.All();
        Assert.False(File.Exists(broken));
    }

    [Fact]
    public void Deletes_one_or_all()
    {
        Chat one = new() { Turns = { Said("one") } }, two = new() { Turns = { Said("two") } };
        Log.Save(one);
        Log.Save(two);
        Log.Delete(one);
        Assert.Equal("two", Assert.Single(Log.All()).Title);
        Log.Clear();
        Assert.Empty(Log.All());
        Log.Delete(one);
        Assert.Empty(new ChatLog(_folder + "-never-made", () => _now, () => _keeps).All());
    }

    [Fact]
    public void Recaps_the_latest_that_fits()
    {
        var chat = new Chat { Turns = { Said("Hi"), Said("Hello", from: From.Cloudive), Said("no internet", from: From.Trouble), Said("And tomorrow?") } };
        Assert.Equal("Me: Hi\n\nYou: Hello\n\nMe: And tomorrow?", chat.Recap());
        Assert.Equal("…\n\nMe: And tomorrow?", chat.Recap(20));
    }

    [Theory]
    [InlineData(0, "Today")]
    [InlineData(1, "Yesterday")]
    [InlineData(6, "Past 7 days")]
    [InlineData(7, "Earlier")]
    [InlineData(-1, "Today")]
    public void Groups_by_day(int daysAgo, string group) => Assert.Equal(group, ChatLog.Group(Noon.AddDays(-daysAgo), Noon));

    [Fact]
    public void Titles_fit_on_a_line()
    {
        Assert.Equal("Open the clock", new Chat { Turns = { Said("Hello", from: From.Cloudive), Said("Open\n  the clock ") } }.Title);
        Assert.Equal(80, new Chat { Turns = { Said(new string('x', 500)) } }.Title.Length);
        Assert.Equal("", new Chat().Title);
    }
}
