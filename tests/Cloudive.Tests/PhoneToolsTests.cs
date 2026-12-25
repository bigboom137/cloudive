using System.Text.Json;
using Cloudive.Agent;
using Cloudive.Native;
using Cloudive.Phone;
using Cloudive.Providers;
using static Cloudive.Tests.FakeConversation;

namespace Cloudive.Tests;

/// <summary>What the phone can be asked to do without its screen.</summary>
public class PhoneToolsTests
{
    private readonly FakeDesktop _desktop = new();
    private readonly FakeUi _ui = new();
    private readonly AgentOptions _options = new();

    private static ComputerAction Use(SystemTool tool, string input) => ActionParser.Use(tool, JsonDocument.Parse(input).RootElement);
    private static readonly ComputerAction Louder = Use(PhoneTools.Setting, """{"setting":"media_volume","value":"+15"}""");

    private async Task<FakeConversation> RunAsync(params Func<CancellationToken, Task<ModelTurn>>[] turns)
    {
        var model = new FakeConversation([.. turns, Says("Done.")]);
        await new AgentSession(_desktop, _ui, _options, () => model).SubmitAsync("x").WaitAsync(TimeSpan.FromSeconds(5));
        return model;
    }

    [Fact]
    public async Task The_model_hears_what_came_of_it_and_the_screen_is_left_alone()
    {
        _desktop.OnSystem = _ => "Media volume is 60%.";
        var model = await RunAsync(Calls(Louder));

        Assert.Equal("Media volume is 60%.", model.Results[0][0].Text);
        Assert.False(model.Results[0][0].IsError);
        Assert.Null(model.Screens[0]);
        Assert.Empty(_desktop.Performed);
        Assert.Contains(_ui.Statuses, s => s.Text == "Changing a setting");
        Assert.DoesNotContain(_ui.Statuses, s => s.Phase == AgentPhase.Acting);
    }

    [Fact]
    public async Task The_screen_is_looked_at_when_it_may_have_changed()
    {
        _desktop.OnSystem = _ => "ok";
        var timer = Use(PhoneTools.Timer, """{"seconds":300}""");
        Assert.NotNull((await RunAsync(Calls(timer))).Screens[0]);
        Assert.NotNull((await RunAsync(Calls(Louder, new ComputerAction(ActionKind.Key) { Text = "home" }))).Screens[0]);
    }

    [Fact]
    public async Task When_it_fails_the_model_gets_the_reason_and_the_screen()
    {
        _desktop.OnSystem = _ => throw new ArgumentException("Not allowed.");
        var model = await RunAsync(Calls(Louder, Louder));

        Assert.Equal("Not allowed.", model.Results[0][0].Text);
        Assert.All(model.Results[0], r => Assert.True(r.IsError));
        Assert.NotNull(model.Screens[0]);
        Assert.Empty(_ui.Failures);
    }

    [Fact]
    public async Task Show_me_mode_only_lets_it_find_things_out()
    {
        _options.ShowMe = true;
        _desktop.OnSystem = a => a.Tool!.Name;
        Assert.True((await RunAsync(Calls(Louder))).Results[0][0].IsError);
        Assert.Equal("phone_status", (await RunAsync(Calls(Use(PhoneTools.Status, "{}")))).Results[0][0].Text);
    }

    [Fact]
    public void Reads_what_models_send()
    {
        Assert.Equal(["300", ""], Use(PhoneTools.Timer, """{"seconds":"300"}""").Input.Values);
        Assert.Equal("40", Use(PhoneTools.Setting, """{"setting":"Brightness","value":40}""").Input["value"]);
        Assert.Equal("brightness", Use(PhoneTools.Setting, """{"setting":"Brightness","value":40}""").Input["setting"]);
        Assert.Equal("on", Use(PhoneTools.Setting, """{"setting":"flashlight","value":true}""").Input["value"]);
        Assert.Throws<ArgumentException>(() => Use(PhoneTools.Timer, "{}"));
        Assert.Throws<ArgumentException>(() => Use(PhoneTools.Timer, """{"seconds":1.5}"""));
        Assert.Throws<ArgumentException>(() => Use(PhoneTools.Timer, """{"seconds":1e30}"""));
        Assert.Contains("flashlight", Assert.Throws<ArgumentException>(() => Use(PhoneTools.Setting, """{"setting":"wifi","value":"on"}""")).Message);
    }

    [Fact]
    public void The_pc_accepts_every_tool_from_the_phone()
    {
        // These are the limits in PhoneLink, where the phone may meet a PC with an older version.
        Assert.True(PhoneTools.All.Count + OpenAiTools.Definitions(CoordinateStyle.Pixels).Count + 1 <= 20);
        Assert.All(PhoneTools.All, tool => Assert.Matches("^[a-z_]{1,40}$", tool.Name));
        var schema = OpenAiTools.Parameters(PhoneTools.Setting);
        Assert.Equal("flashlight", schema["properties"]!["setting"]!["enum"]![0]!.ToString());
        Assert.Null(schema["properties"]!["value"]!["enum"]);
        Assert.Equal("integer", OpenAiTools.Parameters(PhoneTools.Timer)["properties"]!["seconds"]!["type"]!.ToString());
    }

    [Theory]
    [InlineData("50", 0, 8)]
    [InlineData("50%", 0, 8)]
    [InlineData("0", 7, 0)]
    [InlineData("1", 0, 1)]
    [InlineData("100", 3, 15)]
    [InlineData("+15", 5, 7)]
    [InlineData("+1", 5, 6)]
    [InlineData("-1", 5, 4)]
    [InlineData("-1", 0, 0)]
    [InlineData("+1", 15, 15)]
    [InlineData("+0", 5, 5)]
    public void Volumes_move_in_steps(string value, int now, int step) => Assert.Equal(step, PhoneTools.Step(value, now, 0, 15));

    [Fact]
    public void Some_volumes_cant_be_turned_off() => Assert.Equal(1, PhoneTools.Step("0", 4, 1, 7));

    [Theory]
    [InlineData("loud")]
    [InlineData("150")]
    [InlineData("")]
    public void Refuses_what_isnt_a_level(string value) => Assert.Throws<ArgumentException>(() => PhoneTools.Level(value, 50));

    [Fact]
    public void Brightness_follows_the_slider()
    {
        Assert.Equal(1, PhoneTools.Brightness(0));
        Assert.Equal(22, PhoneTools.Brightness(50));
        Assert.Equal(255, PhoneTools.Brightness(100));
        // Android has too few steps at the dark end to tell the first few percent apart.
        for (var percent = 10; percent <= 100; percent++) Assert.InRange(PhoneTools.BrightnessPercent(PhoneTools.Brightness(percent)), percent - 5, percent + 5);
        Assert.Equal(22, PhoneTools.Brightness("50", 200));
        Assert.Equal(2, PhoneTools.Brightness("+2", 1));
        Assert.Equal(1, PhoneTools.Brightness("-5", 2));
        Assert.Equal(1, PhoneTools.Brightness("-5", 1));
    }

    [Fact]
    public void Reads_days()
    {
        Assert.Empty(PhoneTools.Days(""));
        Assert.Equal([1, 2, 6], PhoneTools.Days("Friday, mon,sun mon"));
        Assert.Throws<ArgumentException>(() => PhoneTools.Days("weekdays"));
    }

    [Theory]
    [InlineData(1, "1 second")]
    [InlineData(300, "5 minutes")]
    [InlineData(5430, "1 hour 30 minutes 30 seconds")]
    [InlineData(86400, "24 hours")]
    public void Says_how_long(int seconds, string words) => Assert.Equal(words, PhoneTools.Length(seconds));
}

/// <summary>What the AI can get at while the phone is locked.</summary>
public class LockedTests
{
    private readonly FakeDesktop _desktop = new() { OnSystem = a => a.Tool!.Name };
    private readonly FakeUi _ui = new();
    private static readonly Limits Limits = PhoneTools.WhenLocked;
    private static readonly string[] Allowed = ["set_timer", "set_alarm", "change_setting", "control_music", "phone_status"];

    private async Task<FakeConversation> RunAsync(ComputerAction action)
    {
        var model = new FakeConversation(Calls(action), Says("Done."));
        // Even if it's asked to look.
        await new AgentSession(_desktop, _ui, new AgentOptions { Limits = Limits }, () => model).SubmitAsync("x").WaitAsync(TimeSpan.FromSeconds(5));
        return model;
    }

    public static TheoryData<ActionKind> Kinds => new(Enum.GetValues<ActionKind>().Where(k => k != ActionKind.System));

    [Theory, MemberData(nameof(Kinds))]
    public async Task Nothing_that_involves_the_screen_gets_through(ActionKind kind)
    {
        _desktop.OnSettle = () => throw new InvalidOperationException("It looked.");
        var model = await RunAsync(new ComputerAction(kind) { At = new Px(1, 1), From = new Px(2, 2), Region = (new Px(0, 0), new Px(9, 9)), Text = "Send" });
        var result = Assert.Single(model.Results[0]);
        Assert.True(result.IsError);
        Assert.Contains("locked", result.Text);
        Assert.Null(result.Image);
        Assert.Null(model.Screens[0]);
        Assert.Null(model.UserPictures[0]);
        Assert.Empty(_desktop.Performed);
        Assert.Empty(_ui.Questions);
        Assert.Empty(_ui.Pointed);
        Assert.Equal("Done.", Assert.Single(_ui.Answers));
    }

    [Fact]
    public async Task Of_what_the_phone_does_by_itself_only_opening_settings_is_left_out()
    {
        Assert.Equal(Allowed, Limits.Tools.Select(t => t.Name));
        foreach (var tool in PhoneTools.All)
        {
            var result = Assert.Single((await RunAsync(new ComputerAction(ActionKind.System) { Tool = tool })).Results[0]);
            Assert.Equal(tool == PhoneTools.Page, result.IsError);
        }
    }

    [Theory]
    [InlineData("claude")]
    [InlineData("openai")]
    [InlineData("custom")]
    public async Task No_provider_offers_more_or_passes_on_the_persons_instructions(string provider)
    {
        using var server = new FakeServer();
        var settings = ProviderSettings.Presets().Single(p => p.Id == provider);
        (settings.BaseUrl, settings.Model) = (server.Url, "claude-opus-5-6");
        var conversation = settings.NewConversation("key", "My name is Priya.", Speed.Fast, Limits);
        conversation.AddUser("hi", null);
        await Assert.ThrowsAsync<ProviderException>(() => conversation.NextAsync(default));

        var body = server.Requests[0].Body!;
        Assert.Equal(Allowed, body["tools"]!.AsArray().Select(t => (t!["name"] ?? t["function"]!["name"])!.ToString()));
        Assert.DoesNotContain("Priya", body.ToJsonString());
        Assert.Contains("The phone is locked", body.ToJsonString());
    }
}
