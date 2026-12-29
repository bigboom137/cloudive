using System.IO;
using Cloudive.Agent;
using Cloudive.Native;
using Cloudive.UI;
using Cloudive.Voice;

namespace Cloudive.Tests;

// What only Windows has, or has in its own words. The Linux app's tests are built from the rest of these as well.
public partial class UnitTests
{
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
}
