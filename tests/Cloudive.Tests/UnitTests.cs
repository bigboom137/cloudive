using System.Drawing;
using System.IO;
using Cloudive.Agent;
using Cloudive.Native;
using Cloudive.UI;
using Cloudive.Voice;

namespace Cloudive.Tests;

[Collection(SavesSettings.Name)]
public partial class UnitTests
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

    [Fact]
    public void Tests_stay_away_from_real_settings() => Assert.Equal(OwnData.Folder, AppSettings.Folder);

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
