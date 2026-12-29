using System.IO;
using Cloudive.Agent;

namespace Cloudive.Tests;

// Windows keeps a file that's open from being replaced. Linux doesn't.
public sealed partial class ChatLogTests
{
    [Fact]
    public void Lists_a_chat_that_cannot_be_written_again()
    {
        var chat = new Chat { Turns = { Said("old", 40), Said("new", 1) } };
        Log.Save(chat);
        Log.Save(new Chat { Turns = { Said("other", 2) } });
        // What a full phone comes to: there's nowhere to put the new version.
        var file = Path.Combine(_folder, chat.Id + ".json");
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var all = Log.All();
            Assert.Equal(["new", "other"], all.Select(c => c.Title));
            Assert.Single(all[0].Turns);
            Assert.ThrowsAny<Exception>(() => Log.Save(chat));
        }
        // Nor does half of it stay behind.
        Assert.All(Directory.GetFiles(_folder), f => Assert.EndsWith(".json", f));
        Assert.Contains("old", File.ReadAllText(file));
        Log.All();
        Assert.DoesNotContain("old", File.ReadAllText(file));
    }
}
