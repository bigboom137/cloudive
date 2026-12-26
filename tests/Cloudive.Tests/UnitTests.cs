using System.Drawing;
using System.IO;
using Cloudive.Agent;
using Cloudive.Native;
using Cloudive.UI;
using Cloudive.Voice;

namespace Cloudive.Tests;

[Collection(SavesSettings.Name)]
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

    [Fact]
    public void Windows_ends_what_was_started_when_the_job_is_closed()
    {
        var limits = new Win32.JOBOBJECT_EXTENDED_LIMIT_INFORMATION { LimitFlags = Win32.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE };
        Assert.Equal(144, System.Runtime.InteropServices.Marshal.SizeOf(limits));
        var job = Win32.CreateJobObjectW(0, null);
        Assert.True(Win32.SetInformationJobObject(job, 9, ref limits, 144));
        using var idle = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ping", "-n 20 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        Assert.True(Win32.AssignProcessToJobObject(job, idle.Handle));
        Assert.False(idle.HasExited);
        new Microsoft.Win32.SafeHandles.SafeFileHandle(job, ownsHandle: true).Dispose();
        Assert.True(idle.WaitForExit(5000));
    }

    [Fact]
    public void Asks_before_opening_a_terminal_on_a_phone_too()
    {
        Assert.NotNull(Guard.Check(new ComputerAction(ActionKind.OpenApp) { Text = "Terminal" }, new ActionTarget("home", "")));
        Assert.Null(Guard.Check(new ComputerAction(ActionKind.OpenApp) { Text = "Clock" }, new ActionTarget("home", "")));
    }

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
        guard.LostTrack();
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

    [Theory]
    // Every one of these gets typed as Enter.
    [InlineData("dir\r")]
    [InlineData("dir\u2028")]
    [InlineData("dir\u0085")]
    public void No_kind_of_line_break_gets_past(string text)
    {
        var guard = new RiskGuard(RiskGuard.DefaultAskBefore.Split(','));
        Assert.NotNull(guard.Check(Typing(text), new ActionTarget("WindowsTerminal", "")));
        Assert.NotNull(guard.Check(Typing(text), new ActionTarget("slack", "")));
        Assert.NotNull(guard.Check(Typing(text), new ActionTarget("app", "Send")));
        Assert.Null(guard.Check(Typing(text), new ActionTarget("notepad", "")));
    }

    [Fact]
    public void Knows_other_ways_to_run_something_in_a_terminal()
    {
        var guard = new RiskGuard(RiskGuard.DefaultAskBefore.Split(','));
        var terminal = new ActionTarget("WindowsTerminal", "");
        Assert.NotNull(guard.Check(Key("ctrl+m"), terminal));
        Assert.NotNull(guard.Check(Key("ctrl+j"), terminal));
        Assert.NotNull(guard.Check(Key("ctrl+v"), terminal));
        Assert.NotNull(guard.Check(Key("ctrl+shift+v"), terminal));
        Assert.NotNull(guard.Check(Key("shift+Insert"), terminal));
        Assert.NotNull(guard.Check(Click with { Button = MouseButton.Right }, terminal));
        Assert.Null(guard.Check(Key("ctrl+v"), new ActionTarget("notepad", "")));
        Assert.Null(guard.Check(Click with { Button = MouseButton.Right }, new ActionTarget("notepad", "")));

        // It went to another tab with half a command typed, so what's on the line there is anybody's guess.
        guard.Check(Key("Enter"), terminal);
        guard.Check(Typing("echo hi"), terminal);
        guard.Check(Click, terminal);
        Assert.DoesNotContain("echo", guard.Check(Key("Enter"), terminal)!.Question);
        // Clicking in it before typing changes nothing.
        guard.Check(Click, terminal);
        guard.Check(Typing("echo hi"), terminal);
        Assert.Contains("echo hi", guard.Check(Key("Enter"), terminal)!.Question);
        // Up brings back something else first.
        guard.Check(Typing("echo hi"), terminal);
        Assert.DoesNotContain("echo", guard.Check(Key("Up Return"), terminal)!.Question);
        // Tab completes it.
        guard.Check(Typing("ec\t"), terminal);
        Assert.DoesNotContain("ec", guard.Check(Key("Enter"), terminal)!.Question.Replace("Press Enter", "").Replace("whatever is typed", ""));
    }

    [Theory]
    [InlineData("cmd/c del x", true)]
    [InlineData("\"C:\\Windows\\System32\\cmd.exe\" /c dir", true)]
    [InlineData("%comspec% /c dir", true)]
    [InlineData("mshta https://example.com/a.hta", true)]
    [InlineData("cmdlets are small commands", false)]
    [InlineData("notepad", false)]
    public void Spots_commands_typed_outside_a_terminal(string text, bool risky) => Assert.Equal(risky, Guard.Check(Typing(text), new ActionTarget("explorer", "")) is not null);

    [Theory]
    [InlineData("alt+s", "OUTLOOK", true)]
    [InlineData("alt+s", "notepad", false)]
    public void Asks_before_an_email_goes(string key, string process, bool risky) => Assert.Equal(risky, Guard.Check(Key(key), new ActionTarget(process, "")) is not null);

    [Fact]
    public void Typing_a_space_presses_a_button_that_has_the_keyboard()
    {
        Assert.NotNull(Guard.Check(Typing(" "), new ActionTarget("app", "Delete")));
        Assert.Null(Guard.Check(Typing("x"), new ActionTarget("app", "Delete")));
        Assert.Null(Guard.Check(Typing("two words"), new ActionTarget("app", "")));
    }

    [Fact]
    public async Task Keys_that_couldnt_be_let_go_of_are_when_windows_takes_input_again()
    {
        var (blocked, sent) = (false, new System.Collections.Concurrent.ConcurrentQueue<Win32.INPUT>());
        var input = new InputSender(one =>
        {
            if (blocked) return false;
            sent.Enqueue(one);
            return true;
        });
        input.KeyDown(0x11);
        input.KeyDown(0x10);
        input.ButtonDown(MouseButton.Left);
        blocked = true;
        Assert.Throws<InvalidOperationException>(() => input.KeyDown(0x53));
        // A lock screen is no reason to bring down the task, or whoever pressed Stop.
        input.ReleaseAll();
        Assert.Equal(3, sent.Count);
        blocked = false;
        for (var i = 0; i < 300 && sent.Count < 7; i++) await Task.Delay(10);
        Assert.Equal([0x10, 0x11, 0x53], sent.Where(one => one.type == Win32.INPUT_KEYBOARD && (one.u.ki.dwFlags & Win32.KEYEVENTF_KEYUP) != 0).Select(one => (int)one.u.ki.wVk).Order());
        Assert.Contains(sent, one => one.type == Win32.INPUT_MOUSE && one.u.mi.dwFlags == Win32.MOUSEEVENTF_LEFTUP);
        await Task.Delay(400);
        Assert.Equal(7, sent.Count);
    }

    [Fact]
    public async Task Types_emoji_and_line_breaks()
    {
        var sent = new List<Win32.KEYBDINPUT>();
        await new InputSender(one => { sent.Add(one.u.ki); return true; }).TypeAsync("é😀\r\n", default);
        var down = sent.Where(key => (key.dwFlags & Win32.KEYEVENTF_KEYUP) == 0).ToList();
        Assert.Equal("é😀", string.Concat(down.Where(key => key.wVk == 0).Select(key => (char)key.wScan)));
        Assert.Equal(0x0D, down[^1].wVk);
        Assert.Equal(down.Count * 2, sent.Count);
    }

    [Fact]
    public async Task Waits_for_a_permission_prompt_to_go()
    {
        var tries = 0;
        Assert.Equal("seen", await WindowsDesktop.PatientlyAsync(() => ++tries < 3 ? throw new InvalidOperationException("hidden") : "seen", TimeSpan.FromSeconds(5), default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => WindowsDesktop.PatientlyAsync<string>(() => throw new InvalidOperationException("hidden"), TimeSpan.Zero, default));
        using var stop = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WindowsDesktop.PatientlyAsync<string>(() => throw new InvalidOperationException("hidden"), TimeSpan.FromMinutes(1), stop.Token));
    }

    [Theory]
    [InlineData("https://learn.microsoft.com/en-us/powershell/scripting/overview", false)]
    [InlineData("https://hub.docker.com/_/bash/", false)]
    [InlineData("https://learn.microsoft.com/powershell scripting", false)]
    [InlineData("cmd/c del x", true)]
    [InlineData("C:\\Windows\\System32\\cmd.exe /c dir", true)]
    [InlineData("powershell -c ls", true)]
    public void Tells_a_shell_from_a_web_address(string text, bool asks) =>
        Assert.Equal(asks, new RiskGuard(RiskGuard.DefaultAskBefore.Split(',')).Check(Typing(text), new ActionTarget("chrome", "")) is not null);

    [Theory]
    [InlineData("Run \"npm run deploy\"?", true)]
    [InlineData("Run npm  run\ndeploy?", true)]
    [InlineData("Run `npm run deploy` in the app's folder?", true)]
    [InlineData("Run npm run deploy.", true)]
    [InlineData("Run npm run deploy:staging?", false)]
    [InlineData("Run npm run deploy --dry-run?", false)]
    [InlineData("Run npm run deploy | clip?", false)]
    [InlineData("Run pnpm run deploy?", false)]
    public void An_answer_only_covers_the_command_it_was_about(string question, bool covers) => Assert.Equal(covers, RiskGuard.Mentions(question, "npm run deploy"));

    [Fact]
    public void Stopping_a_program_in_a_terminal_leaves_an_empty_line()
    {
        var terminal = new ActionTarget("WindowsTerminal", "");
        var guard = new RiskGuard(RiskGuard.DefaultAskBefore.Split(','));
        guard.Check(Typing("npm run dev\n"), terminal);
        guard.Check(Key("ctrl+c"), terminal);
        guard.Check(Typing("npm test"), terminal);
        Assert.Equal("Run this in the terminal?\nnpm test", guard.Check(Key("Enter"), terminal)!.Question);
        // But not when there's no telling what's there.
        guard.Check(Key("Up"), terminal);
        guard.Check(Key("ctrl+c"), terminal);
        guard.Check(Typing("x"), terminal);
        Assert.StartsWith("Press Enter in the terminal?", guard.Check(Key("Enter"), terminal)!.Question);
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
    public void Tests_stay_away_from_real_settings() => Assert.Equal(OwnData.Folder, AppSettings.Folder);

    [Fact]
    public void Settings_that_cannot_be_written_are_not_the_end_of_it()
    {
        var folder = Directory.CreateTempSubdirectory("cloudive-settings");
        OwnData.Set(folder.FullName);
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
            OwnData.Set(OwnData.Folder);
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
