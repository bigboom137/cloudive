using Cloudive.Agent;
using Cloudive.Native;
using Cloudive.Providers;
using static Cloudive.Tests.FakeConversation;

namespace Cloudive.Tests;

public class AgentSessionTests
{
    private readonly FakeDesktop _desktop = new();
    private readonly FakeUi _ui = new();
    private readonly AgentOptions _options = new() { Guard = new RiskGuard(RiskGuard.DefaultAskBefore.Split(',')) };

    private static ComputerAction Click(int x = 10, int y = 10) => new(ActionKind.Click) { At = new Px(x, y) };
    private static ComputerAction Type(string text) => new(ActionKind.Type) { Text = text };

    private AgentSession Session(FakeConversation conversation) => new(_desktop, _ui, _options, () => conversation);

    [Fact]
    public async Task Runs_actions_until_the_model_is_done()
    {
        var model = new FakeConversation(Calls(Click(), Type("hi")), Says("Done."));
        await Session(model).SubmitAsync("say hi").WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal([ActionKind.Click, ActionKind.Type], _desktop.Performed.Select(a => a.Kind));
        Assert.Equal("Done.", Assert.Single(_ui.Answers));
        Assert.All(model.Results[0], r => Assert.False(r.IsError));
        Assert.Equal(AgentPhase.Idle, _ui.Statuses.Last().Phase);
    }

    [Fact]
    public async Task A_picture_takes_the_place_of_the_screen_for_that_message_only()
    {
        var picture = new Shot([1, 2, 3], "image/jpeg", 30, 20);
        var model = new FakeConversation(Says("A teapot."), Says("Done."));
        var session = Session(model);
        await session.SubmitAsync("What's this?", picture).WaitAsync(TimeSpan.FromSeconds(5));
        await session.SubmitAsync("Now open the clock").WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Same(picture, model.UserPictures[0]);
        Assert.NotNull(model.UserPictures[1]);
        Assert.NotSame(picture, model.UserPictures[1]);
    }

    [Fact]
    public async Task A_failed_action_skips_the_rest_but_answers_every_call()
    {
        _desktop.OnPerform = (_, _) => throw new ArgumentException("nope");
        var model = new FakeConversation(Calls(Click(), Type("a"), Type("b")), Says("ok"));
        await Session(model).SubmitAsync("x").WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(_desktop.Performed);
        Assert.Equal(["nope", "Not executed: an earlier computer action in this turn failed.", "Not executed: an earlier computer action in this turn failed."], model.Results[0].Select(r => r.Text));
    }

    [Fact]
    public async Task Risky_button_asks_and_a_no_stops_it()
    {
        _desktop.Target = new ActionTarget("outlook", "Send");
        _ui.Approve = false;
        var model = new FakeConversation(Calls(Click(), Type("more")), Says("ok"));
        await Session(model).SubmitAsync("x").WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Single(_ui.Questions);
        Assert.Empty(_desktop.Performed);
        Assert.Contains("declined", model.Results[0][0].Text);
        Assert.True(model.Results[0][1].IsError);
    }

    [Fact]
    public async Task An_approval_covers_its_own_button_once()
    {
        _desktop.Target = new ActionTarget("outlook", "Send");
        var confirm = new ComputerAction(ActionKind.Confirm) { Text = "Send to Priya?", Control = "Send" };
        var model = new FakeConversation(Calls(confirm, Click(), Click()), Says("ok"));
        await Session(model).SubmitAsync("x").WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(["Send to Priya?", "Click \"Send\"?"], _ui.Questions);
        Assert.Equal(2, _desktop.Performed.Count);
    }

    [Fact]
    public async Task An_approval_does_not_cover_a_different_button()
    {
        _desktop.Target = new ActionTarget("explorer", "Delete");
        var confirm = new ComputerAction(ActionKind.Confirm) { Text = "Send it?", Control = "Send" };
        await Session(new FakeConversation(Calls(confirm, Click()), Says("ok"))).SubmitAsync("x").WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, _ui.Questions.Count);
    }

    [Fact]
    public async Task Taking_over_interrupts_and_waits_for_control_back()
    {
        var typing = new TaskCompletionSource();
        _desktop.OnPerform = async (_, ct) =>
        {
            typing.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        };
        var model = new FakeConversation(Calls(Type("long text"), Click()), Says("ok"));
        var session = Session(model);
        var run = session.SubmitAsync("x");
        await typing.Task.WaitAsync(TimeSpan.FromSeconds(5));

        session.OnUserActivity(UserActivity.Click);
        await _ui.WaitForAsync(AgentPhase.TakenOver);
        await Task.Delay(100);
        Assert.False(run.IsCompleted);
        Assert.Empty(model.Results);

        session.Resume();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(_desktop.Performed);
        Assert.All(model.Results[0], r => Assert.Contains("the user took control", r.Text));
    }

    [Fact]
    public async Task Taking_over_while_it_looks_at_the_result_still_shows()
    {
        var (looking, look, answer) = (new TaskCompletionSource(), new TaskCompletionSource(), new TaskCompletionSource());
        _desktop.OnSettle = () =>
        {
            looking.TrySetResult();
            return look.Task;
        };
        var model = new FakeConversation(Calls(Click()), async ct =>
        {
            await answer.Task.WaitAsync(ct);
            return await Says("ok")(ct);
        });
        var session = Session(model);
        var run = session.SubmitAsync("x");
        await looking.Task.WaitAsync(TimeSpan.FromSeconds(5));

        session.OnUserActivity(UserActivity.Click);
        look.SetResult();
        await Task.Delay(100);
        Assert.Equal(AgentPhase.TakenOver, _ui.Statuses.Last().Phase);

        session.Resume();
        Assert.Equal(AgentPhase.Thinking, _ui.Statuses.Last().Phase);
        answer.SetResult();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(AgentPhase.Idle, _ui.Statuses.Last().Phase);
    }

    [Fact]
    public async Task Carries_on_by_itself_after_a_quiet_spell_when_asked_to()
    {
        _options.ResumeAfter = TimeSpan.FromMilliseconds(300);
        var first = true;
        _desktop.OnPerform = async (_, ct) =>
        {
            if (!first) return;
            first = false;
            await Task.Delay(Timeout.Infinite, ct);
        };
        var session = Session(new FakeConversation(Calls(Click()), Calls(Click()), Says("ok")));
        var run = session.SubmitAsync("x");
        await _ui.WaitForAsync(AgentPhase.Acting);
        await Task.Delay(50);
        session.OnUserActivity(UserActivity.Key);
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(_desktop.Performed);
    }

    [Fact]
    public async Task A_message_while_thinking_redirects_at_once()
    {
        var model = new FakeConversation(Hang, Says("Changed."));
        var session = Session(model);
        var run = session.SubmitAsync("first");
        await _ui.WaitForAsync(AgentPhase.Thinking);
        await Task.Delay(50);
        _ = session.SubmitAsync("second");
        await run.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(["first", "second"], model.UserMessages);
        Assert.Equal("Changed.", Assert.Single(_ui.Answers));
    }

    [Fact]
    public async Task A_message_between_actions_skips_the_remaining_ones()
    {
        AgentSession session = null!;
        _desktop.OnPerform = (_, _) => session.SubmitAsync("wait, do this instead");
        var model = new FakeConversation(Calls(Click(), Type("old plan")), Says("ok"));
        session = Session(model);
        await session.SubmitAsync("x").WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Single(_desktop.Performed);
        Assert.Equal("Not executed: the user sent a new message.", model.Results[0][1].Text);
        Assert.Equal(["x", "wait, do this instead"], model.UserMessages);
    }

    [Fact]
    public async Task Stop_ends_the_task_and_leaves_a_conversation_that_can_go_on()
    {
        _desktop.OnPerform = (_, ct) => Task.Delay(Timeout.Infinite, ct);
        var model = new FakeConversation(Calls(Click(), Type("b")), Says("Back."));
        var session = Session(model);
        var run = session.SubmitAsync("x");
        await _ui.WaitForAsync(AgentPhase.Acting);
        session.Stop();
        await run.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, model.Results[0].Count);
        Assert.True(_desktop.Releases > 0);
        Assert.False(session.Running);

        await session.SubmitAsync("again").WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Back.", Assert.Single(_ui.Answers));
    }

    [Fact]
    public async Task Holds_still_while_a_message_is_being_typed()
    {
        var session = Session(new FakeConversation(Calls(Click()), Calls(Click()), Says("ok")));
        session.SetComposing(true);
        // Submitting clears the hold, so start first and hold during the request.
        var gate = new TaskCompletionSource();
        var model = new FakeConversation(async _ => { await gate.Task; return await Calls(Click())(default); }, Says("ok"));
        session = Session(model);
        var run = session.SubmitAsync("x");
        await _ui.WaitForAsync(AgentPhase.Thinking);
        session.SetComposing(true);
        gate.SetResult();
        await Task.Delay(150);
        Assert.Empty(_desktop.Performed);
        Assert.False(run.IsCompleted);
        session.SetComposing(false);
        await run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Show_me_mode_points_but_never_clicks()
    {
        _options.ShowMe = true;
        var point = new ComputerAction(ActionKind.PointAt) { At = new Px(50, 40), Text = "Click here" };
        var model = new FakeConversation(Calls(point), Calls(Click()), Says("ok"));
        await Session(model).SubmitAsync("how?").WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal((new Px(50, 40), "Click here"), Assert.Single(_ui.Pointed));
        Assert.Empty(_desktop.Performed);
        Assert.True(model.Results[1][0].IsError);
        Assert.Contains("Show me mode", model.UserMessages[0]);
    }

    [Fact]
    public async Task Waiting_for_the_user_ends_when_they_click()
    {
        _options.ShowMe = true;
        var session = Session(new FakeConversation(Calls(new ComputerAction(ActionKind.WaitForUser)), Says("Nice.")));
        var run = session.SubmitAsync("how?");
        await _ui.WaitForAsync(AgentPhase.YourTurn);
        await Task.Delay(50);
        Assert.False(run.IsCompleted);
        session.OnUserActivity(UserActivity.Click);
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Nice.", Assert.Single(_ui.Answers));
    }

    [Fact]
    public async Task Stops_at_the_step_limit()
    {
        _options.MaxSteps = 3;
        var model = new FakeConversation(Enumerable.Repeat(Calls(Click()), 10).ToArray());
        await Session(model).SubmitAsync("loop").WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(3, _desktop.Performed.Count);
        Assert.Contains("3 steps", Assert.Single(_ui.Answers));
    }

    [Fact]
    public async Task Only_the_last_message_is_the_answer()
    {
        var model = new FakeConversation(_ => Task.FromResult(new ModelTurn("Opening it.", [new ToolCall("a", "computer", [Click()])])), Says("## Done\nIt's open."));
        await Session(model).SubmitAsync("x").WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Opening it.", Assert.Single(_ui.Said));
        Assert.Equal("## Done\nIt's open.", Assert.Single(_ui.Answers));
    }

    [Fact]
    public async Task A_reply_that_another_message_overtakes_is_not_the_answer()
    {
        AgentSession session = null!;
        var model = new FakeConversation(ct => { session.SubmitAsync("and then this"); return Says("First.")(default); }, Says("Second."));
        session = Session(model);
        await session.SubmitAsync("x").WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("First.", Assert.Single(_ui.Said));
        Assert.Equal("Second.", Assert.Single(_ui.Answers));
    }

    [Fact]
    public async Task Nothing_said_at_the_end_opens_nothing()
    {
        await Session(new FakeConversation(Calls(Click()), Says(""))).SubmitAsync("x").WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(_ui.Answers);
    }
}
