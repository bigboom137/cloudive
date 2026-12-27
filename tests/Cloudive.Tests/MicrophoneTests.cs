using System.Buffers.Binary;
using Cloudive.Phone;
using Cloudive.Voice;

namespace Cloudive.Tests;

public class MicrophoneTests
{
    private static readonly Mic Own = Mic.From(15, "Pixel 9")!.Value, Buds = Mic.From(7, "Galaxy Buds | 2")!.Value, Usb = Mic.From(22, "Yeti")!.Value;

    [Fact]
    public void Knows_a_phones_microphone_again_after_its_been_away()
    {
        foreach (var mic in new[] { Own, Buds, Usb }) Assert.Equal(mic, Mic.Read(mic.Key));
        // Android names these after the phone, which can be renamed.
        Assert.Equal(Own, Mic.From(15, "Something else"));
    }

    [Theory]
    // A phone call, the radio, and what plays on the phone itself.
    [InlineData(18)]
    [InlineData(16)]
    [InlineData(25)]
    public void Leaves_out_what_nobody_talks_into(int kind) => Assert.Null(Mic.From(kind, "Pixel 9"));

    [Theory]
    [InlineData("")]
    [InlineData("|")]
    [InlineData("Yeti")]
    [InlineData("99|Yeti")]
    public void Lets_the_phone_choose_if_what_was_saved_makes_no_sense(string key) => Assert.Null(Mic.Read(key));

    [Fact]
    public void Lists_what_is_connected_once_with_the_phones_own_first()
    {
        Assert.Equal(["Whichever the phone chooses", "This phone's microphone", "Yeti (USB)", "Galaxy Buds | 2 (Bluetooth)"],
            Mic.Choices([Usb, Own, Own, Buds], "", Usb.Key).Select(c => c.Title));
    }

    [Fact]
    public void Keeps_the_chosen_one_in_the_list_while_it_is_away()
    {
        Assert.Equal((Buds.Key, "Galaxy Buds | 2 (Bluetooth) (not connected)"), Mic.Choices([Own], Buds.Key, Buds.Key)[^1]);
        Assert.Equal(3, Mic.Choices([Own], Buds.Key, Buds.Key).Count);
    }

    [Fact]
    public void Tells_a_loud_voice_from_a_quiet_room()
    {
        static double At(double level)
        {
            var sound = new byte[1280];
            for (var i = 0; i < sound.Length; i += 2) BinaryPrimitives.WriteInt16LittleEndian(sound.AsSpan(i), (short)(i % 4 == 0 ? level * 32767 : -level * 32767));
            return Mic.Loudness(sound);
        }
        Assert.Equal(0, At(0));
        Assert.Equal(0, At(0.0005));
        Assert.InRange(At(0.01), 0.3, 0.7);
        Assert.Equal(1, At(0.3));
        Assert.Equal(0, Mic.Loudness([]));
    }

    [Fact]
    public void Finds_the_chosen_one_on_a_PC_or_leaves_it_to_Windows()
    {
        string[] names = ["Microphone (Realtek Audio)", "Headset (Buds)"];
        Assert.Equal(1, Microphone.Find(names, "Headset (Buds)"));
        Assert.Equal(-1, Microphone.Find(names, ""));
        Assert.Equal(-1, Microphone.Find(names, "Gone"));
    }

    [Fact]
    public void Lists_a_PCs_microphones()
    {
        // Windows cuts off names after 31 letters.
        const string cut = "Microphone (Yeti Stereo Microph";
        Assert.Equal([("", "The one Windows uses"), (cut, cut + "\u2026"), ("Headset", "Headset")], Microphone.Choices([cut, cut, "Headset"], "Headset"));
        Assert.Equal(("Gone", "Gone (not connected)"), Microphone.Choices(["Headset"], "Gone")[^1]);
    }
}
