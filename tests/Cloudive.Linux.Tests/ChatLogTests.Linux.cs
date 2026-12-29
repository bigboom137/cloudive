using Cloudive.Agent;

namespace Cloudive.Tests;

// Linux lets a file that's open be replaced, so here something else has to be in the way.
public sealed partial class ChatLogTests
{
    [Fact]
    public void Lists_a_chat_that_cannot_be_written_again()
    {
        var chat = new Chat { Turns = { Said("old", 40), Said("new", 1) } };
        Log.Save(chat);
        Log.Save(new Chat { Turns = { Said("other", 2) } });
        var file = Path.Combine(_folder, chat.Id + ".json");
        // What a full disk comes to: there's nowhere to put the new version.
        var blocked = Directory.CreateDirectory(file + ".tmp");
        var all = Log.All();
        Assert.Equal(["new", "other"], all.Select(c => c.Title));
        Assert.Single(all[0].Turns);
        Assert.ThrowsAny<Exception>(() => Log.Save(chat));
        Assert.Contains("old", File.ReadAllText(file));
        blocked.Delete();
        Log.All();
        Assert.DoesNotContain("old", File.ReadAllText(file));
        Assert.All(Directory.GetFiles(_folder), f => Assert.EndsWith(".json", f));
    }
}
