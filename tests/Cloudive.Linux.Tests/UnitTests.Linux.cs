using Cloudive.Agent;
using Cloudive.Voice;

namespace Cloudive.Tests;

// What Linux has in its own words or does in its own way.
public partial class UnitTests
{
    [Fact]
    public void Asks_before_each_terminal_command()
    {
        var guard = new RiskGuard(RiskGuard.DefaultAskBefore.Split(','));
        var terminal = new ActionTarget("foot", "");

        Assert.Null(guard.Check(Typing("flatpak install "), terminal));
        Assert.Null(guard.Check(Typing("vlc"), terminal));
        Assert.Equal("Run this in the terminal?\nflatpak install vlc", guard.Check(Key("Enter"), terminal)!.Question);
        // The next one starts afresh.
        Assert.Equal("Run this in the terminal?\nip a", guard.Check(Typing("ip a\n"), new ActionTarget("kitty", ""))!.Question);

        // After a no, or a key that changes the line, it must not claim to know what will run.
        guard.Check(Typing("first"), terminal);
        guard.LostTrack();
        guard.Check(Typing(" second"), terminal);
        Assert.DoesNotContain("second", guard.Check(Key("Return"), terminal)!.Question);
        guard.Check(Typing("safe"), terminal);
        guard.Check(Key("Up"), terminal);
        Assert.DoesNotContain("safe", guard.Check(Key("Return"), terminal)!.Question);
        // The middle button pastes what was last selected.
        Assert.NotNull(guard.Check(Click with { Button = Cloudive.Native.MouseButton.Middle }, terminal));
    }

    [Theory]
    // Saved before there were terminal words: the person's own stay, what they took out stays out, and the new ones join.
    [InlineData("""{"AskBefore":"send, my own word"}""", "send, my own word, terminal, authenticate, power off, log out")]
    [InlineData("""{"AskBefore":"send, Terminal,"}""", "send, Terminal, authenticate, power off, log out")]
    [InlineData("""{"AskBefore":""}""", "")]
    // Taken out after they were offered.
    [InlineData("""{"AskBefore":"send, my own word","AskBeforeOffered":"send, terminal, authenticate, power off, log out"}""", null)]
    public void Keeps_the_ask_first_list_through_updates(string saved, string? expected)
    {
        var folder = Directory.CreateTempSubdirectory("cloudive-settings");
        OwnData.Set(folder.FullName);
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "settings.json"), saved);
            var settings = AppSettings.Load();
            if (expected is not null) Assert.Equal(expected, settings.AskBefore);
            else
            {
                Assert.StartsWith("send, my own word", settings.AskBefore);
                Assert.DoesNotContain("terminal", settings.AskBefore);
            }

            // Once saved, opening it again changes nothing, even after taking a word out.
            settings.AskBefore = "send, another of mine";
            settings.Save();
            Assert.Equal("send, another of mine", AppSettings.Load().AskBefore);
        }
        finally
        {
            OwnData.Set(OwnData.Folder);
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Settings_that_cannot_be_written_are_not_the_end_of_it()
    {
        var folder = Directory.CreateTempSubdirectory("cloudive-settings");
        OwnData.Set(folder.FullName);
        try
        {
            var settings = new AppSettings { KeepHistoryDays = 90, CheckForUpdates = false, ReadAloud = ReadAloud.WhenSpoken };
            Assert.True(settings.Save());
            // Something in the way. On Linux, a file that's only for reading isn't, because it's replaced and not written to.
            var blocked = Directory.CreateDirectory(Path.Combine(folder.FullName, "settings.json.tmp"));
            settings.KeepHistoryDays = 7;
            Assert.False(settings.Save());
            blocked.Delete();
            // What was there before is still whole.
            var loaded = AppSettings.Load();
            Assert.Equal((90, false, ReadAloud.WhenSpoken), (loaded.KeepHistoryDays, loaded.CheckForUpdates, loaded.ReadAloud));
            Assert.True(settings.Save());
            Assert.Equal(7, AppSettings.Load().KeepHistoryDays);
        }
        finally
        {
            OwnData.Set(OwnData.Folder);
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Waits_for_the_screen_to_be_unlocked()
    {
        var tries = 0;
        Assert.Equal("seen", await LinuxDesktop.PatientlyAsync(() => ++tries < 3 ? throw new InvalidOperationException("locked") : Task.FromResult("seen"), TimeSpan.FromSeconds(5), default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => LinuxDesktop.PatientlyAsync<string>(() => throw new InvalidOperationException("locked"), TimeSpan.Zero, default));
        using var stop = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LinuxDesktop.PatientlyAsync<string>(() => throw new InvalidOperationException("locked"), TimeSpan.FromMinutes(1), stop.Token));
    }
}
