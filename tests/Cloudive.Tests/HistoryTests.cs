using System.IO;
using System.Text.Json;
using Cloudive.Agent;
using Cloudive.UI;

namespace Cloudive.Tests;

public sealed class HistoryTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "cloudive-history-" + Guid.NewGuid().ToString("N"));
    private int _days = 30;
    private DateTimeOffset _now = new(2026, 12, 24, 12, 0, 0, DateTimeOffset.Now.Offset);

    private History Open() => new(_folder, () => _days, () => _now);
    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true); }

    [Fact]
    public async Task Keeps_each_task_by_itself()
    {
        var history = Open();
        history.Add(From.Person, "Open the clock");
        history.Add(From.Cloudive, "It's open.");
        history.Begin();
        _now = _now.AddMinutes(1);
        history.Add(From.Person, "What's this?", picture: true);
        history.Add(From.Trouble, "No connection.");

        var chats = await Open().AllAsync();
        // The two don't wait for each other, but one has to have been written by now.
        chats = await history.AllAsync();
        Assert.Equal(["What's this?", "Open the clock"], chats.Select(chat => chat.Title));
        Assert.Equal(["Open the clock", "It's open."], chats[1].Turns.Select(turn => turn.Text));
        // That there was a picture is kept, but not the picture.
        Assert.Empty(chats[0].Turns[0].Picture!);
        Assert.Contains("(with a picture)", chats[0].Recap());
        Assert.Null(chats[1].Turns[0].Picture);
    }

    [Fact]
    public async Task Keeps_nothing_when_told_to_and_deletes_what_is_there()
    {
        var history = Open();
        history.Add(From.Person, "secret");
        Assert.Single(await history.AllAsync());
        _days = 0;
        Assert.Empty(await history.AllAsync());
        Assert.Empty(Directory.GetFiles(_folder));
        history.Add(From.Person, "another");
        history.Finish();
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task What_was_said_while_nothing_was_kept_is_never_saved()
    {
        var history = Open();
        void Say(string text)
        {
            _now = _now.AddMinutes(1);
            history.Add(From.Person, text);
        }
        Say("deleted when it was turned off");
        _days = 0;
        history.Tidy();
        Say("said while it was off");
        _days = 30;
        history.Tidy();
        Assert.Empty(await history.AllAsync());
        Say("said since");
        Assert.Equal("said since", Assert.Single(Assert.Single(await history.AllAsync()).Turns).Text);
        // The conversation itself is still the same one.
        Assert.Equal(3, history.Current.Turns.Count);
    }

    [Fact]
    public async Task Throws_away_what_is_too_old_even_in_the_one_going_on()
    {
        var history = Open();
        history.Add(From.Person, "long ago");
        _now = _now.AddDays(31);
        history.Add(From.Person, "now");
        Assert.Equal("now", Assert.Single(Assert.Single(await history.AllAsync()).Turns).Text);
    }

    [Fact]
    public async Task What_was_deleted_does_not_come_back_with_its_answer()
    {
        var history = Open();
        var deleted = new List<Chat?>();
        history.Deleted += (chat, current) => { deleted.Add(chat); Assert.True(current); };
        history.Add(From.Person, "Do something slow");
        history.Delete((await history.AllAsync())[0]);
        history.Add(From.Cloudive, "Done.");
        Assert.Empty(await history.AllAsync());
        Assert.Equal("Do something slow", deleted[0]!.Title);

        // The next message in the same conversation is a new entry.
        history.Add(From.Person, "And another thing");
        Assert.Equal("And another thing", Assert.Single(await history.AllAsync()).Title);
        history.Clear();
        history.Add(From.Trouble, "Too late.");
        Assert.Empty(await history.AllAsync());
        Assert.Null(deleted[1]);
    }

    [Fact]
    public async Task Going_on_tells_the_AI_once_what_was_said()
    {
        var history = Open();
        history.Add(From.Person, "Find a flight");
        history.Add(From.Cloudive, "TAP is $412.");
        var chat = (await history.AllAsync())[0];
        history.Begin();
        Assert.Equal("Hi", history.Frame("Hi"));

        history.GoOn(chat);
        var told = history.Frame("Book it");
        Assert.Contains("Me: Find a flight\n\nYou: TAP is $412.", told);
        Assert.EndsWith("Book it", told);
        history.Add(From.Person, "Book it");
        Assert.Equal("Thanks", history.Frame("Thanks"));
        // It's added to the entry it was about, and not under the hands of whoever is showing that.
        Assert.Equal(3, Assert.Single(await history.AllAsync()).Turns.Count);
        Assert.Equal(2, chat.Turns.Count);
    }

    [Fact]
    public async Task A_disk_that_fails_does_not_get_in_the_way()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_folder)!);
        // A file where the folder should be.
        await File.WriteAllTextAsync(_folder, "");
        try
        {
            var history = Open();
            history.Add(From.Person, "Hello");
            history.Finish();
            Assert.Empty(await history.AllAsync());
            Assert.Equal("Hello", history.Current.Title);
        }
        finally { File.Delete(_folder); }
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("lisbon FLIGHT", true)]
    [InlineData("porto", true)]
    [InlineData("lisbon madrid", false)]
    public void Finds_every_word_wherever_it_is(string search, bool found) =>
        Assert.Equal(found, History.Matches(new Chat { Turns = { new Turn(From.Person, "Find a flight to Lisbon", _now), new Turn(From.Cloudive, "One stop in Porto", _now) } }, search));

    [Fact]
    public void Up_and_down_keep_what_was_being_typed()
    {
        var recall = new Recall();
        Assert.Null(recall.Move(-1, "draft"));
        recall.Add("one");
        recall.Add("two");
        recall.Add("two");
        recall.Before(["zero", "zero"]);

        Assert.Null(recall.Move(1, "dra"));
        Assert.Equal("two", recall.Move(-1, "draft"));
        Assert.Equal("one", recall.Move(-1, "two, changed"));
        Assert.Equal("zero", recall.Move(-1, "one"));
        Assert.Null(recall.Move(-1, "zero"));
        Assert.Equal("one", recall.Move(1, "zero"));
        Assert.Equal("two, changed", recall.Move(1, "one"));
        Assert.Equal("draft", recall.Move(1, "two, changed"));
        Assert.Null(recall.Move(1, "draft"));

        // Sending starts over, with the messages as they were sent.
        recall.Add("draft");
        Assert.Equal("draft", recall.Move(-1, ""));
        Assert.Equal("two", recall.Move(-1, "draft"));
        recall.Forget(["draft"]);
        Assert.Equal("two", recall.Move(-1, ""));
        recall.Forget();
        Assert.Null(recall.Move(-1, ""));
    }

    [Fact]
    public void Saved_tasks_survive_and_always_have_a_name()
    {
        var settings = new AppSettings { SavedTasks = [new SavedTask { Name = "Tidy", Text = "Tidy up\nmy downloads" }, new SavedTask { Text = " Tidy up\nmy downloads " }, new SavedTask()] };
        var read = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
        Assert.Equal(["Tidy", "Tidy up my downloads", "New saved task"], read.SavedTasks.Select(task => task.Title));
        Assert.Equal("Tidy up\nmy downloads", read.SavedTasks[0].Text);
        Assert.Equal(48, new SavedTask { Text = new string('x', 300) }.Title.Length);
    }
}
