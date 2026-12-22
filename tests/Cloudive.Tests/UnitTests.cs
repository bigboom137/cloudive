using System.Drawing;
using Cloudive.Agent;
using Cloudive.Native;
using Cloudive.UI;
using Cloudive.Voice;

namespace Cloudive.Tests;

public class UnitTests
{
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
