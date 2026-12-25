using System.Drawing;
using System.IO;
using Cloudive.Agent;
using Cloudive.Native;
using Cloudive.UI;
using Cloudive.Voice;

namespace Cloudive.Tests;

public class UnitTests
{
    [Fact]
    public void Loudness_goes_from_silence_to_shouting()
    {
        static double Of(float level) => Cloudive.Voice.VoiceListener.Loudness(Enumerable.Repeat(level, 640).ToArray());
        Assert.Equal(0, Cloudive.Voice.VoiceListener.Loudness([]));
        Assert.Equal(0, Of(0));
        Assert.Equal(0, Of(0.002f));
        Assert.InRange(Of(0.03f), 0.3, 0.8);
        Assert.Equal(1, Of(0.9f));
    }

    [Theory]
    [InlineData("Return", new ushort[] { 0x0D })]
    [InlineData("ctrl+S", new ushort[] { 0x11, 0x53 })]
    [InlineData("ctrl+shift+Tab", new ushort[] { 0x11, 0x10, 0x09 })]
    [InlineData("super", new ushort[] { 0x5B })]
    [InlineData("alt+F4", new ushort[] { 0x12, 0x73 })]
    [InlineData("Page_Down", new ushort[] { 0x22 })]
    [InlineData("ctrl++", new ushort[] { 0x11, 0xBB })]
    public void Reads_key_names(string text, ushort[] expected) => Assert.Equal(expected, KeyNames.ParseChord(text));

    [Theory]
    [InlineData("")]
    [InlineData("ctrl+banana")]
    public void Rejects_unknown_keys(string text) => Assert.Throws<ArgumentException>(() => KeyNames.ParseChord(text));

    [Fact]
    public void Maps_scaled_screenshots_to_a_second_monitor()
    {
        var view = new ScreenView(new Rectangle(-3840, 100, 3840, 2160), 1920);
        Assert.Equal((1920, 1080), (view.ShotWidth, view.ShotHeight));
        Assert.Equal(new Px(-3839, 101), view.ToScreen(new Px(0, 0)));
        Assert.Equal(new Px(-1, 2259), view.ToScreen(new Px(1920, 1080)));
        Assert.Equal(new Px(960, 540), view.FromScreen(view.ToScreen(new Px(960, 540))));
        Assert.Throws<ArgumentException>(() => view.ToScreen(new Px(2500, 10)));
    }

    [Theory]
    [InlineData(0, 1920)]
    [InlineData(-2560, 6400)]
    [InlineData(0, 3440)]
    public void Mouse_positions_land_on_the_exact_pixel(int start, int size)
    {
        // Windows turns the absolute position back into a pixel like this.
        for (var pixel = start; pixel < start + size; pixel++)
            Assert.Equal(pixel, (int)((long)InputSender.ToAbsolute(pixel, start, size) * size / 65536) + start);
    }

    [Fact]
    public void Input_records_are_the_size_windows_expects() => Assert.Equal(40, System.Runtime.InteropServices.Marshal.SizeOf<Win32.INPUT>());

    private static readonly RiskGuard Guard = new(RiskGuard.DefaultAskBefore.Split(','));
    private static readonly ComputerAction Click = new(ActionKind.Click);
    private static ComputerAction Key(string text) => new(ActionKind.Key) { Text = text };

    [Theory]
    [InlineData("Send", true)]
    [InlineData("Delete forever", true)]
    [InlineData("Place Order", true)]
    [InlineData("Sender details", false)]
    [InlineData("Bold", false)]
    [InlineData("", false)]
    [InlineData("Re: please send the signed contract over before the end of the week, thanks", false)]
    public void Flags_risky_buttons(string name, bool risky) => Assert.Equal(risky, Guard.Check(Click, new ActionTarget("app", name)) is not null);

    [Theory]
    [InlineData("Enter", "slack", true)]
    [InlineData("Enter", "notepad", false)]
    [InlineData("ctrl+Return", "chrome", true)]
    [InlineData("shift+Delete", "explorer", true)]
    [InlineData("ctrl+s", "slack", false)]
    public void Flags_risky_keys(string key, string process, bool risky) => Assert.Equal(risky, Guard.Check(Key(key), new ActionTarget(process, "")) is not null);

    [Theory]
    [InlineData("rm -rf ~/x", true)]
    [InlineData("Remove-Item foo", true)]
    [InlineData("please format the report nicely", false)]
    public void Flags_destructive_commands(string text, bool risky) =>
        Assert.Equal(risky, Guard.Check(new ComputerAction(ActionKind.Type) { Text = text }, new ActionTarget("WindowsTerminal", "")) is not null);

    private static ComputerAction Typing(string text) => new(ActionKind.Type) { Text = text };

    [Fact]
    public void Asks_before_each_terminal_command()
    {
        var guard = new RiskGuard(RiskGuard.DefaultAskBefore.Split(','));
        var terminal = new ActionTarget("WindowsTerminal", "");

        Assert.Null(guard.Check(Typing("winget install "), terminal));
        Assert.Null(guard.Check(Typing("vlc"), terminal));
        Assert.Equal("Run this in the terminal?\nwinget install vlc", guard.Check(Key("Enter"), terminal)!.Question);
        // The next one starts afresh.
        Assert.Equal("Run this in the terminal?\nipconfig", guard.Check(Typing("ipconfig\n"), new ActionTarget("cmd", ""))!.Question);

        // After a no, or a key that changes the line, it must not claim to know what will run.
        guard.Check(Typing("first"), terminal);
        guard.Declined();
        guard.Check(Typing(" second"), terminal);
        Assert.DoesNotContain("second", guard.Check(Key("Return"), terminal)!.Question);
        guard.Check(Typing("safe"), terminal);
        guard.Check(Key("Up"), terminal);
        Assert.DoesNotContain("safe", guard.Check(Key("Return"), terminal)!.Question);

        Assert.Null(guard.Check(Key("Enter"), new ActionTarget("notepad", "")));
        Assert.NotNull(guard.Check(Click, new ActionTarget("explorer", "Command Prompt")));
        Assert.NotNull(guard.Check(Typing("powershell -c \"ls\""), new ActionTarget("explorer", "")));
        Assert.Null(guard.Check(Typing("powershell"), new ActionTarget("explorer", "")));
    }

    [Fact]
    public void Leaves_terminals_alone_when_taken_off_the_list()
    {
        var guard = new RiskGuard(["send", "delete"]);
        Assert.Null(guard.Check(Key("Enter"), new ActionTarget("cmd", "")));
        Assert.Null(guard.Check(Typing("dir\n"), new ActionTarget("cmd", "")));
        Assert.NotNull(guard.Check(Typing("rm -rf x"), new ActionTarget("cmd", "")));
    }

    [Theory]
    // Saved before there were terminal words: the person's own stay, what they took out stays out, and the new ones join.
    [InlineData("""{"AskBefore":"send, my own word"}""", "send, my own word, terminal, command prompt, PowerShell, run as administrator")]
    [InlineData("""{"AskBefore":"send, Terminal,"}""", "send, Terminal, command prompt, PowerShell, run as administrator")]
    [InlineData("""{"AskBefore":""}""", "")]
    // Taken out after they were offered.
    [InlineData("""{"AskBefore":"send, my own word","AskBeforeOffered":"send, terminal, command prompt, PowerShell, run as administrator"}""", null)]
    public void Keeps_the_ask_first_list_through_updates(string saved, string? expected)
    {
        var folder = Directory.CreateTempSubdirectory("cloudive-settings");
        Environment.SetEnvironmentVariable("CLOUDIVE_DATA", folder.FullName);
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
            Environment.SetEnvironmentVariable("CLOUDIVE_DATA", null);
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Settings_that_cannot_be_written_are_not_the_end_of_it()
    {
        var folder = Directory.CreateTempSubdirectory("cloudive-settings");
        Environment.SetEnvironmentVariable("CLOUDIVE_DATA", folder.FullName);
        try
        {
            var settings = new AppSettings { KeepHistoryDays = 90, CheckForUpdates = false, ReadAloud = ReadAloud.WhenSpoken };
            Assert.True(settings.Save());
            var path = Path.Combine(folder.FullName, "settings.json");
            File.SetAttributes(path, FileAttributes.ReadOnly);
            settings.KeepHistoryDays = 7;
            Assert.False(settings.Save());
            File.SetAttributes(path, FileAttributes.Normal);
            // What was there before is still whole.
            var loaded = AppSettings.Load();
            Assert.Equal((90, false, ReadAloud.WhenSpoken), (loaded.KeepHistoryDays, loaded.CheckForUpdates, loaded.ReadAloud));
        }
        finally
        {
            Environment.SetEnvironmentVariable("CLOUDIVE_DATA", null);
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Starts_with_windows_only_when_asked_to()
    {
        var folder = Directory.CreateTempSubdirectory("cloudive-startup");
        try
        {
            var shortcut = Path.Combine(folder.FullName, "Cloudive.lnk");
            var registry = new FakeRegistry();
            var startup = new Startup(registry, @"C:\Apps\Cloudive\Cloudive.exe", shortcut);
            Assert.False(startup.On);
            startup.Set(true);
            Assert.True(startup.On);
            Assert.Equal("\"C:\\Apps\\Cloudive\\Cloudive.exe\"", registry.Values[(Startup.Run, Startup.Name)]);
            // For another copy, it isn't this one that starts.
            Assert.False(new Startup(registry, @"D:\Other\Cloudive.exe", shortcut).On);

            // Turned off in Windows' own settings, and on again here.
            registry.Values[(Startup.Approved + "Run", Startup.Name)] = new byte[] { 3, 0, 0, 0 };
            Assert.False(startup.On);
            startup.Set(true);
            Assert.True(startup.On);
            registry.Values[(Startup.Approved + "Run", Startup.Name)] = new byte[] { 2, 0, 0, 0 };
            Assert.True(startup.On);
            registry.Values.Clear();

            // The shortcut an earlier installer made counts, and goes when it's turned off.
            File.WriteAllText(shortcut, "");
            Assert.True(startup.On);
            startup.Set(false);
            Assert.False(startup.On || File.Exists(shortcut));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("Send", "Send now", true)]
    [InlineData("Return", "enter", true)]
    [InlineData("Send", "Delete", false)]
    [InlineData("", "Send", false)]
    [InlineData("Se", "Send", false)]
    public void Matches_approvals_to_controls(string approved, string control, bool covers) => Assert.Equal(covers, RiskGuard.Covers(approved, control));

    [Theory]
    [InlineData("Ctrl+Space", true)]
    [InlineData("Ctrl+Alt+Space", true)]
    [InlineData("Win + Shift + J", true)]
    [InlineData("Shift+A", false)]
    [InlineData("Ctrl", false)]
    [InlineData("Ctrl+A+B", false)]
    public void Reads_shortcuts(string text, bool valid) => Assert.Equal(valid, HotKey.TryParse(text, out _, out _));

    [Fact]
    public void Splits_speech_at_pauses_and_ignores_clicks()
    {
        var segmenter = new SpeechSegmenter(frame => frame.Max() > 0.05);
        var phrases = new List<(float[] Audio, bool SameAsPause)>();
        var pauses = 0;
        segmenter.Paused += _ => pauses++;
        segmenter.Phrase += (audio, same) => phrases.Add((audio, same));
        float[] Tone(double seconds, double level) =>
            Enumerable.Range(0, (int)(seconds * SpeechSegmenter.SampleRate)).Select(i => (float)(level * Math.Sin(i * 0.12))).ToArray();

        segmenter.Add(Tone(1, 0.002));
        segmenter.Add(Tone(1.5, 0.2));
        segmenter.Add(Tone(1.2, 0.002));
        segmenter.Add(Tone(0.1, 0.4)); // a tap on the desk
        segmenter.Add(Tone(1.2, 0.002));
        segmenter.Add(Tone(0.8, 0.2));
        segmenter.Add(Tone(0.6, 0.002)); // stopping to think
        segmenter.Add(Tone(0.8, 0.2));
        segmenter.Add(Tone(1.2, 0.002));

        Assert.Equal(2, phrases.Count);
        Assert.Equal(3, pauses);
        Assert.All(phrases, p => Assert.True(p.SameAsPause));
        Assert.InRange(phrases[0].Audio.Length / (double)SpeechSegmenter.SampleRate, 2.0, 3.2);
    }

    [Theory]
    [InlineData(" Open the calendar.", "Open the calendar.")]
    [InlineData("[BLANK_AUDIO]", "")]
    [InlineData("(keyboard clicking) Stop.", "Stop.")]
    [InlineData(" ...", "")]
    [InlineData(" Thanks for watching!", "")]
    [InlineData(" Thank you for the help, now close it.", "Thank you for the help, now close it.")]
    public void Cleans_up_transcripts(string raw, string expected) => Assert.Equal(expected, VoiceListener.Clean(raw));
}
