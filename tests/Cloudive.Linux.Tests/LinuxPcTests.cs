using Cloudive.Native;
using Cloudive.Voice;

namespace Cloudive.Tests;

/// <summary>What the PC's own programs and files say about its sound and its battery.</summary>
public sealed class LinuxPcTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cloudive-power");
    public void Dispose() => _folder.Delete(recursive: true);

    [Theory]
    [InlineData("Volume: front-left: 26214 /  40% / -23.88 dB,   front-right: 26214 /  40% / -23.88 dB\n        balance 0.00", "Mute: no", 40, false)]
    [InlineData("Volume: front-left: 0 /   0% / -inf dB,   front-right: 0 /   0% / -inf dB\n        balance 0.00", "Mute: yes", 0, true)]
    // More to one side, and louder than it's meant to go.
    [InlineData("Volume: front-left: 65536 / 100% / 0.00 dB,   front-right: 98304 / 150% / 10.57 dB\n        balance 0.33", "Mute: no", 150, false)]
    [InlineData("Volume: mono: 32768 /  50% / -18.06 dB\n        balance 0.00", null, 50, false)]
    public void Reads_the_volume(string volume, string? mute, int percent, bool muted) => Assert.Equal((percent, muted), LinuxPc.ReadVolume(volume, mute));

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "")]
    [InlineData("Failed to get sink information: No such entity", null)]
    public void No_sound_is_no_volume(string? volume, string? mute) => Assert.Null(LinuxPc.ReadVolume(volume, mute));

    private void Supply(string name, params (string What, string Says)[] about)
    {
        var folder = _folder.CreateSubdirectory(name).FullName;
        foreach (var (what, says) in about) File.WriteAllText(Path.Combine(folder, what), says + "\n");
    }

    [Theory]
    [InlineData("Discharging", false)]
    [InlineData("Charging", true)]
    // Plugged in, and kept from going all the way up.
    [InlineData("Not charging", true)]
    [InlineData("Full", true)]
    public void Reads_the_battery(string status, bool pluggedIn)
    {
        Supply("AC", ("type", "Mains"), ("online", "1"));
        Supply("BAT0", ("type", "Battery"), ("capacity", "87"), ("status", status));
        Assert.Equal((87, pluggedIn), LinuxPc.ReadBattery(_folder.FullName));
    }

    [Fact]
    public void A_mouse_is_not_the_PCs_battery()
    {
        Supply("AC", ("type", "Mains"), ("online", "1"));
        Supply("hidpp_battery_0", ("type", "Battery"), ("scope", "Device"), ("capacity", "50"), ("status", "Discharging"));
        Assert.Null(LinuxPc.ReadBattery(_folder.FullName));
        Supply("BAT1", ("type", "Battery"), ("scope", "System"), ("capacity", "12"), ("status", "Charging"));
        Assert.Equal((12, true), LinuxPc.ReadBattery(_folder.FullName));
    }

    [Fact]
    public void A_PC_without_one_has_none()
    {
        Assert.Null(LinuxPc.ReadBattery(_folder.FullName));
        Assert.Null(LinuxPc.ReadBattery(Path.Combine(_folder.FullName, "isn't there")));
        // Taken out, but still listed.
        Supply("BAT0", ("type", "Battery"), ("status", "Unknown"));
        Assert.Null(LinuxPc.ReadBattery(_folder.FullName));
    }

    // ----- microphones

    private const string Sources = """
        [{"index":58,"state":"SUSPENDED","name":"alsa_output.pci-0000_00_1f.3.analog-stereo.monitor","description":"Monitor of Built-in Audio Analog Stereo","mute":false},
        {"index":59,"state":"RUNNING","name":"alsa_input.pci-0000_00_1f.3.analog-stereo","description":"Built-in Audio Analog Stereo","mute":false},
        {"index":60,"name":"alsa_input.usb-Blue_Yeti-00.analog-stereo","description":"Yeti – “Büro”"},
        {"index":61,"name":"bluez_input.AC","description":null},
        {"index":62,"description":"Nameless"}]
        """;

    [Fact]
    public void Lists_what_can_be_talked_into() => Assert.Equal(
        [("alsa_input.pci-0000_00_1f.3.analog-stereo", "Built-in Audio Analog Stereo"), ("alsa_input.usb-Blue_Yeti-00.analog-stereo", "Yeti – “Büro”"), ("bluez_input.AC", "bluez_input.AC")],
        Microphone.Read(Sources));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("Connection failure: Connection refused")]
    [InlineData("[{\"name\":\"cut off")]
    public void Trouble_is_no_microphones(string? answer) => Assert.Empty(Microphone.Read(answer));

    [Fact]
    public void The_chosen_microphone_stays_in_the_list_while_its_away()
    {
        (string, string)[] connected = [("usb", "Yeti"), ("pci", "Built-in")];
        Assert.Equal([("", "The one the PC uses"), ("usb", "Yeti"), ("pci", "Built-in")], Microphone.Choices(connected, "usb"));
        Assert.Equal(3, Microphone.Choices(connected, "").Count);
        Assert.Equal(("gone", "gone (not connected)"), Microphone.Choices(connected, "gone")[^1]);
        Assert.Equal(2, Microphone.Choices([], "gone").Count);
    }
}
