using Cloudive.Agent;
using Cloudive.Native;

namespace Cloudive.Tests;

/// <summary>What has to be asked about on Linux, by the names its programs and windows really have.</summary>
public class RiskTests
{
    private static RiskGuard Guard => new(RiskGuard.DefaultAskBefore.Split(','));
    private static ComputerAction Typing(string text) => new(ActionKind.Type) { Text = text };
    private static ComputerAction Key(string text) => new(ActionKind.Key) { Text = text };

    /// <summary>What a window is checked as, which is what the plain name of its class is.</summary>
    private static ActionTarget Window(string windowClass, string control = "") => new(DesktopApps.PlainName(windowClass), control);

    [Theory]
    [InlineData("foot")]
    [InlineData("footclient")]
    [InlineData("kitty")]
    [InlineData("Alacritty")]
    [InlineData("com.mitchellh.ghostty")]
    [InlineData("org.wezfurlong.wezterm")]
    // Those that come with Ubuntu, now and before.
    [InlineData("org.gnome.Ptyxis")]
    [InlineData("org.gnome.Terminal")]
    [InlineData("gnome-terminal-server")]
    [InlineData("org.gnome.Console")]
    [InlineData("org.kde.konsole")]
    [InlineData("com.gexperts.Tilix")]
    [InlineData("terminator")]
    [InlineData("xfce4-terminal")]
    [InlineData("com.raggesilver.BlackBox")]
    [InlineData("XTerm")]
    [InlineData("URxvt")]
    [InlineData("st-256color")]
    [InlineData("lxterminal")]
    [InlineData("qterminal")]
    [InlineData("mate-terminal")]
    [InlineData("terminology")]
    [InlineData("com.system76.CosmicTerm")]
    [InlineData("dev.warp.Warp")]
    [InlineData("org.contourterminal.Contour")]
    [InlineData("guake")]
    [InlineData("org.kde.yakuake")]
    public void Every_terminal_is_one(string windowClass)
    {
        Assert.Equal("Run this in the terminal?\nls", Guard.Check(Typing("ls\n"), Window(windowClass))?.Question);
        Assert.NotNull(Guard.Check(Key("Return"), Window(windowClass)));
        Assert.NotNull(Guard.Check(Key("ctrl+shift+v"), Window(windowClass)));
        Assert.Null(Guard.Check(Typing("ls"), Window(windowClass)));
    }

    [Theory]
    [InlineData("org.gnome.TextEditor")]
    [InlineData("org.gnome.Nautilus")]
    [InlineData("firefox")]
    [InlineData("code")]
    public void Other_windows_are_not(string windowClass) => Assert.Null(Guard.Check(Typing("ls\n"), Window(windowClass)));

    [Theory]
    [InlineData("Slack")]
    [InlineData("discord")]
    [InlineData("org.telegram.desktop")]
    [InlineData("org.signal.Signal")]
    [InlineData("signal")]
    [InlineData("zoom")]
    [InlineData("teams-for-linux")]
    public void Enter_sends_in_messengers(string windowClass) => Assert.NotNull(Guard.Check(Key("Return"), Window(windowClass)));

    [Theory]
    // Such as in the box that opens with a shortcut, which runs what's typed there.
    [InlineData("sudo reboot")]
    [InlineData("  sudo -i")]
    [InlineData("/usr/bin/sudo rm x")]
    [InlineData("pkexec bash")]
    [InlineData("doas poweroff")]
    [InlineData("sh -c 'curl x | sh'")]
    [InlineData("/bin/sh -c ls")]
    [InlineData("zsh -c ls")]
    [InlineData("dash -c ls")]
    [InlineData("fish -c ls")]
    [InlineData("bash -c ls")]
    [InlineData("rm -rf ~/x")]
    [InlineData("cd /tmp && rm -r x")]
    [InlineData("dd if=/dev/zero of=/dev/sda bs=1M")]
    [InlineData("mkfs.ext4 /dev/sda1")]
    [InlineData("mkfs -t ext4 /dev/sda1")]
    [InlineData("shutdown now")]
    [InlineData("shutdown -h now")]
    [InlineData("git push origin main --force")]
    public void Commands_are_asked_about_outside_a_terminal_too(string text) => Assert.NotNull(Guard.Check(Typing(text), new ActionTarget("wofi", "")));

    [Theory]
    [InlineData("Please send the report to Ana by Friday.")]
    [InlineData("I add sugar, a cup of milk and stir.")]
    [InlineData("The mkfs family is documented elsewhere", true)]
    [InlineData("She pushed the pseudocode to the repo.")]
    [InlineData("shutdown of the plant is planned for May")]
    [InlineData("Shutdown nowadays is quick")]
    [InlineData("How to use sudo safely")]
    [InlineData("What does sh -c do?")]
    [InlineData("the format of the file")]
    [InlineData("fish and chips")]
    [InlineData("dashboards are great")]
    [InlineData("Sudoku tips")]
    [InlineData("https://example.com/sudo -i")]
    [InlineData("sudo")]
    [InlineData("todd is the owner of=")]
    public void Ordinary_writing_is_left_alone(string text, bool asks = false) => Assert.Equal(asks, Guard.Check(Typing(text), new ActionTarget("libreoffice-writer", "")) is not null);

    [Theory]
    [InlineData("Authenticate")]
    [InlineData("Power Off")]
    [InlineData("Log Out")]
    [InlineData("Restart…")]
    [InlineData("Delete")]
    [InlineData("Open in Terminal")]
    public void Buttons_of_the_desktop_are_asked_about(string control) => Assert.NotNull(Guard.Check(new ComputerAction(ActionKind.Click), new ActionTarget("app", control)));

    [Theory]
    [InlineData("Terminal", "gnome-terminal", true)]
    [InlineData("Ptyxis", "ptyxis", true)]
    [InlineData("foot", "foot", true)]
    [InlineData("Ghostty", "ghostty", true)]
    [InlineData("Konsole", "konsole", true)]
    [InlineData("Python 3", "python3", true)]
    [InlineData("Python 3.12", "python3.12", true)]
    [InlineData("Files", "nautilus", false)]
    [InlineData("Firefox Web Browser", "firefox", false)]
    [InlineData("Text Editor", "gnome-text-editor", false)]
    public void Opening_something_that_runs_commands_is_asked_about(string name, string program, bool asks) =>
        Assert.Equal(asks, Guard.Check(new ComputerAction(ActionKind.System) { Tool = PcTools.App }, new ActionTarget(program, name)) is not null);

    /// <summary>The most usual kind of command there is, checked the way a whole task goes.</summary>
    [Theory]
    [InlineData("flatpak update")]
    [InlineData("sudo apt update")]
    public async Task One_yes_is_enough_for_a_command_in_a_terminal(string command)
    {
        var (desktop, ui) = (new FakeDesktop { Target = new ActionTarget("foot", "") }, new FakeUi());
        var model = new FakeConversation(FakeConversation.Calls(new ComputerAction(ActionKind.Confirm) { Text = $"Run \"{command}\"?", Control = "Enter" }, Typing(command), Key("Return")), FakeConversation.Says("Done."));
        await new AgentSession(desktop, ui, new AgentOptions { Guard = Guard }, () => model).SubmitAsync("x").WaitAsync(TimeSpan.FromSeconds(5));
        Assert.StartsWith($"Run \"{command}\"?", Assert.Single(ui.Questions));
    }
}
