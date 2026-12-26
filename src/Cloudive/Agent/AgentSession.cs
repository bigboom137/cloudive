using System.Collections.Concurrent;
using Cloudive.Native;
using Cloudive.Providers;

namespace Cloudive.Agent;

public enum AgentPhase { Idle, Thinking, Acting, TakenOver, Confirming, YourTurn }

public sealed record AgentStatus(AgentPhase Phase, string Text);

/// <summary>What the loop needs from the user interface. Calls arrive on background threads.</summary>
public interface IAgentUi
{
    /// <summary>Mustn't wait for another thread.</summary>
    void Status(AgentStatus status);
    /// <summary>Something to know while it works.</summary>
    void Say(string text);
    /// <summary>The last thing it says in a task, which should stay until it's been read.</summary>
    void Answer(string text);
    void Fail(string message);
    Task<bool> ConfirmAsync(string question, CancellationToken ct);
    void Point(Px screenPosition, string label);
    void ClearPointer();
}

public sealed class AgentOptions
{
    public Speed Speed { get; set; } = Speed.Balanced;
    public bool ShowMe { get; set; }
    public RiskGuard Guard { get; set; } = new([]);
    /// <summary>Whether the person has chosen not to be asked before steps with lasting effects. It can end partway through a task.</summary>
    public bool Unrestricted { get; set; }
    /// <summary>How long the person must be still before the agent carries on by itself. Null waits for them to say so.</summary>
    public TimeSpan? ResumeAfter { get; set; }
    public int MaxSteps { get; set; } = 100;
    /// <summary>Set when the screen is out of bounds. The conversation has to be given the same.</summary>
    public Limits? Limits { get; init; }
}

/// <summary>
/// Runs a task: ask the model, do what it says, show it the result, repeat. Handles being redirected,
/// interrupted, taken over and stopped at any point in that loop.
/// </summary>
public sealed class AgentSession(IDesktop desktop, IAgentUi ui, AgentOptions options, Func<IConversation> newConversation)
{
    // The first of these is the wording Claude's computer toolset asks for.
    private const string SkippedAfterFailure = "Not executed: an earlier computer action in this turn failed.";
    private const string SkippedTakeover = $"Not executed: the user took control of {Device.Controls}, and has now handed it back.";
    private const string SkippedRedirect = "Not executed: the user sent a new message.";
    private const string SkippedStop = "Not executed: the user pressed Stop.";
    private const string StoppedPartway = "Stopped, maybe partway through: the user pressed Stop.";

    private readonly object _sync = new();
    private readonly ConcurrentQueue<(string Text, Shot? Picture, bool Look)> _inbox = new();
    private IConversation? _conversation;
    private bool _running;
    private AgentPhase _phase = AgentPhase.Idle;
    private string _doing = "";
    private CancellationTokenSource _stop = new();
    private CancellationTokenSource _redirect = new();
    private CancellationTokenSource _hands = new();
    private TaskCompletionSource? _gate;
    private bool _takenOver, _composing;
    /// <summary>Whether the AI's last word on it is that it needn't ask first.</summary>
    private bool _toldUnrestricted;
    private DateTime _lastActivity, _graceUntil;
    private TaskCompletionSource? _userActed;
    private (string Control, string Question, DateTime At)? _approval;

    public bool Running { get { lock (_sync) return _running; } }

    /// <summary>Starts a task, or redirects the one in progress.</summary>
    /// <param name="picture">What the message is about, if that isn't what's on the screen now. The message has to say what it shows.</param>
    /// <param name="look">Whether what's on the screen has anything to do with it.</param>
    public Task SubmitAsync(string text, Shot? picture = null, bool look = true)
    {
        lock (_sync)
        {
            _inbox.Enqueue((text, picture, look));
            _takenOver = false;
            _composing = false;
            _graceUntil = DateTime.UtcNow.AddSeconds(1);
            OpenGateIfClear();
            if (_running)
            {
                _ = _redirect.CancelAsync();
                return Task.CompletedTask;
            }
            _running = true;
            _stop = new CancellationTokenSource();
        }
        return Task.Run(RunAsync);
    }

    public void Stop()
    {
        lock (_sync)
        {
            if (!_running) return;
            _inbox.Clear();
            _ = _stop.CancelAsync();
        }
        desktop.ReleaseAll();
    }

    /// <summary>Forgets the conversation so the next task starts clean.</summary>
    public void Reset()
    {
        Stop();
        lock (_sync)
        {
            (_conversation as IDisposable)?.Dispose();
            _conversation = null;
            _toldUnrestricted = false;
        }
    }

    /// <summary>The person used their mouse or keyboard.</summary>
    public void OnUserActivity(UserActivity activity)
    {
        lock (_sync)
        {
            _lastActivity = DateTime.UtcNow;
            if (activity != UserActivity.Move) _userActed?.TrySetResult();
            if (!_running || _takenOver || options.ShowMe || _phase is not (AgentPhase.Thinking or AgentPhase.Acting)) return;
            // Right after pressing Enter or a button, the person's hand is still on the mouse.
            if (activity == UserActivity.Move && DateTime.UtcNow < _graceUntil) return;
            _takenOver = true;
            CloseGate();
            ui.Status(new AgentStatus(AgentPhase.TakenOver, "You're in control"));
        }
        // It may be holding a mouse button down from an earlier step, and the person would find themselves dragging.
        desktop.ReleaseAll();
        if (options.ResumeAfter is { } quiet) _ = ResumeWhenQuietAsync(quiet);
    }

    public void Resume()
    {
        lock (_sync)
        {
            if (_takenOver) ui.Status(new AgentStatus(_phase, _doing));
            _takenOver = false;
            _graceUntil = DateTime.UtcNow.AddSeconds(1);
            OpenGateIfClear();
        }
    }

    /// <summary>Holds the agent still while the person is typing a message to it.</summary>
    public void SetComposing(bool composing)
    {
        lock (_sync)
        {
            if (_composing == composing) return;
            _composing = composing;
            if (composing) CloseGate();
            else OpenGateIfClear();
        }
        if (composing) desktop.ReleaseAll();
    }

    private async Task ResumeWhenQuietAsync(TimeSpan quiet)
    {
        while (true)
        {
            await Task.Delay(250);
            lock (_sync)
            {
                if (!_takenOver || !_running) return;
                if (DateTime.UtcNow - _lastActivity < quiet) continue;
            }
            Resume();
            return;
        }
    }

    private void CloseGate()
    {
        _gate ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Async, because cancelling can otherwise run the agent loop right here, inside the lock.
        _ = _hands.CancelAsync();
    }

    private void OpenGateIfClear()
    {
        if (_takenOver || _composing || _gate is null) return;
        _gate.TrySetResult();
        _gate = null;
        _hands = new CancellationTokenSource();
    }

    private void SetPhase(AgentPhase phase, string text)
    {
        lock (_sync)
        {
            (_phase, _doing) = (phase, text);
            // It may still be finishing something, but until it's told to carry on, the person has control.
            if (!_takenOver || phase is not (AgentPhase.Thinking or AgentPhase.Acting)) ui.Status(new AgentStatus(phase, text));
        }
    }

    /// <summary>Waits while the person has control. Returns whether it had to.</summary>
    private async Task<bool> WaitForGateAsync(CancellationToken stop)
    {
        var waited = false;
        while (true)
        {
            Task? gate;
            lock (_sync) gate = _gate?.Task;
            if (gate is null) return waited;
            waited = true;
            await gate.WaitAsync(stop);
        }
    }

    private async Task RunAsync()
    {
        var stop = _stop.Token;
        var answer = "";
        IConversation? conversation = null;
        try
        {
            desktop.SelectScreen();
            conversation = _conversation ??= newConversation();
            var seen = false; // Whether the model already has a screenshot of how things are now.
            for (var step = 0; ; step++)
            {
                stop.ThrowIfCancellationRequested();
                lock (_sync) if (_redirect.IsCancellationRequested) _redirect = new CancellationTokenSource();
                if (DrainInbox() is { } message)
                {
                    var picture = message.Picture;
                    if (picture is null && !seen && message.Look && options.Limits is null)
                    {
                        SetPhase(AgentPhase.Thinking, "Thinking");
                        try { picture = await desktop.CaptureAsync(stop); }
                        catch (InvalidOperationException)
                        {
                            // Then "continue" is enough to have it carry on with this.
                            conversation.AddUser(Frame(message.Text), null);
                            throw;
                        }
                    }
                    conversation.AddUser(Frame(message.Text), picture);
                    // The next message may be about the screen again.
                    if (message.Picture is not null || !message.Look) seen = false;
                }

                SetPhase(AgentPhase.Thinking, "Thinking");
                if (await AskAsync(conversation, stop) is not { } turn)
                {
                    seen = false;
                    continue;
                }

                // With another message already waiting, this isn't the end of it.
                if (turn.Calls.Count == 0 && _inbox.IsEmpty)
                {
                    answer = turn.Text;
                    break;
                }
                if (turn.Text.Length > 0) ui.Say(turn.Text);
                if (turn.Calls.Count == 0)
                {
                    seen = false;
                    continue;
                }

                seen = await ActAsync(conversation, turn.Calls, stop);

                if (step + 1 >= options.MaxSteps)
                {
                    answer = $"I've taken {options.MaxSteps} steps, so I've paused. Say continue if you want me to keep going.";
                    break;
                }
            }
        }
        // Whatever goes wrong once it's told to stop is part of stopping, such as Claude Code having been shut down.
        catch (Exception) when (stop.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            // With nothing to put the message in, starting over with it would only fail again, and again.
            if (conversation is null) _inbox.Clear();
            ui.Fail(e is ProviderException or InvalidOperationException ? e.Message : $"Something went wrong: {e.Message}");
        }
        finally
        {
            desktop.ReleaseAll();
            ui.ClearPointer();
            var restart = false;
            lock (_sync)
            {
                _takenOver = false;
                OpenGateIfClear();
                _approval = null;
                _running = false;
                // A message sent while an error was being reported shouldn't get lost.
                if (!_inbox.IsEmpty)
                {
                    restart = _running = true;
                    _stop = new CancellationTokenSource();
                }
            }
            if (answer.Length > 0 && restart) ui.Say(answer);
            else if (answer.Length > 0) ui.Answer(answer);
            if (restart) _ = Task.Run(RunAsync);
            else SetPhase(AgentPhase.Idle, "Ready");
        }
    }

    private (string Text, Shot? Picture, bool Look)? DrainInbox()
    {
        var parts = new List<string>();
        Shot? picture = null;
        var look = false;
        while (_inbox.TryDequeue(out var message))
        {
            parts.Add(message.Text);
            picture = message.Picture ?? picture;
            look |= message.Look;
        }
        return parts.Count == 0 ? null : (string.Join("\n", parts), picture, look);
    }

    private string Frame(string message)
    {
        if (options.ShowMe) message += "\n\n(Show me mode is on.)";
        if (options.Unrestricted) message += $"\n\n({Prompts.Unrestricted})";
        else if (_toldUnrestricted) message += $"\n\n({Prompts.RestrictedAgain})";
        _toldUnrestricted = options.Unrestricted;
        return message;
    }

    /// <summary>Gets the model's next turn, or null if a new message arrived first.</summary>
    private async Task<ModelTurn?> AskAsync(IConversation conversation, CancellationToken stop)
    {
        CancellationToken redirect;
        lock (_sync) redirect = _redirect.Token;
        using var either = CancellationTokenSource.CreateLinkedTokenSource(stop, redirect);
        try { return await conversation.NextAsync(either.Token); }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested && redirect.IsCancellationRequested) { return null; }
    }

    /// <summary>Does what the model asked for. Returns whether it then got to see the screen.</summary>
    private async Task<bool> ActAsync(IConversation conversation, IReadOnlyList<ToolCall> calls, CancellationToken stop)
    {
        var outcomes = new List<ToolOutcome>();
        string? skip = null;
        try
        {
            foreach (var call in calls)
            {
                if (skip is not null)
                {
                    outcomes.Add(ToolOutcome.Error(call, skip));
                    continue;
                }
                if (call.Problem is { } problem)
                {
                    outcomes.Add(ToolOutcome.Error(call, problem));
                    skip = SkippedAfterFailure;
                    continue;
                }

                var notes = new List<string>();
                Shot? image = null;
                string? failure = null;
                var done = 0;
                foreach (var action in call.Actions)
                {
                    (var note, var shot, failure, skip) = await DoAsync(action, stop);
                    if (failure is not null) break;
                    done++;
                    if (note is not null) notes.Add(note);
                    image = shot ?? image;
                }

                if (failure is null) outcomes.Add(new ToolOutcome(call, false, notes.Count == 0 ? "OK" : string.Join("\n", notes), image));
                else
                {
                    if (call.Actions.Count > 1) failure = $"{done} of {call.Actions.Count} actions ran. Then: {failure}";
                    outcomes.Add(ToolOutcome.Error(call, failure));
                }
            }
        }
        catch (Exception e)
        {
            // Every call needs an answer, or the conversation can't be continued later.
            var stopped = stop.IsCancellationRequested;
            foreach (var (call, first) in calls.Skip(outcomes.Count).Select((call, i) => (call, i == 0)))
                outcomes.Add(ToolOutcome.Error(call, stopped ? first ? StoppedPartway : SkippedStop : first ? e.Message : SkippedAfterFailure));
            conversation.AddResults(outcomes, null);
            throw;
        }

        // Setting the volume, say, leaves the screen as it was. After a failure, the screen is what's left to try.
        if (options.Limits is not null || outcomes.All(o => !o.IsError && o.Call.Actions.All(a => a.Tool is { Shows: false })))
        {
            conversation.AddResults(outcomes, null);
            return false;
        }

        Shot? current = null;
        if (outcomes[^1].Image is null)
        {
            try { current = await desktop.CaptureSettledAsync(stop); }
            catch
            {
                conversation.AddResults(outcomes, null);
                throw;
            }
        }
        conversation.AddResults(outcomes, current);
        return true;
    }

    private readonly record struct Done(string? Note, Shot? Shot, string? Failure, string? Skip);

    private static Done Failed(string why, string skip) => new(null, null, why, skip);

    private async Task<Done> DoAsync(ComputerAction action, CancellationToken stop)
    {
        // Tab may move to a button, which the next space or Enter would press. So what comes after it gets checked by itself.
        if (action.AfterTabs is { Count: > 1 } parts)
        {
            for (var i = 0; i < parts.Count; i++)
            {
                var done = await DoAsync(parts[i], stop);
                // The model has to know what's already there, or it would type that again.
                if (done.Failure is { } failure) return i == 0 ? done : done with { Failure = $"The first {i} of {parts.Count} parts were typed, up to and including \"{parts[i - 1].Text.Trim()}\" and the Tab after it. Then: {failure}" };
            }
            return default;
        }

        if (await WaitForGateAsync(stop)) return Failed(SkippedTakeover, SkippedTakeover);
        if (!_inbox.IsEmpty) return Failed(SkippedRedirect, SkippedRedirect);

        if (options.Limits is { } limits && !limits.Allow(action)) return Failed($"The {Device.Name} is locked, so that can't be done.", SkippedAfterFailure);

        if (options.ShowMe && action.ChangesThings)
            return Failed("Show me mode is on, so you can't click or type. Use point_at to show the user where, then wait_for_user.", SkippedAfterFailure);

        CancellationToken hands;
        lock (_sync) hands = _hands.Token;
        using var either = CancellationTokenSource.CreateLinkedTokenSource(stop, hands);
        try
        {
            switch (action.Kind)
            {
                case ActionKind.Screenshot:
                    SetPhase(AgentPhase.Acting, action.Status);
                    return new Done(null, await desktop.CaptureSettledAsync(either.Token), null, null);

                case ActionKind.Zoom:
                    SetPhase(AgentPhase.Acting, action.Status);
                    var (a, b) = action.Region!.Value;
                    return new Done(null, await desktop.CaptureCloseUpAsync(a, b, either.Token), null, null);

                case ActionKind.CursorPosition:
                    return new Done($"{desktop.Cursor.X}, {desktop.Cursor.Y}", null, null, null);

                case ActionKind.PointAt:
                    ui.Point(desktop.View.ToScreen(action.At!.Value), action.Text);
                    return new Done("The user can see the highlight.", null, null, null);

                case ActionKind.System:
                    if (action.Tool!.Opens && await AskIfRiskyAsync(action, either.Token, stop) is { } refused) return refused;
                    // Acting would clear the way to the screen, which this may not need.
                    SetPhase(action.Tool.Shows ? AgentPhase.Acting : AgentPhase.Thinking, action.Status);
                    ui.ClearPointer();
                    return new Done(await desktop.UseSystemAsync(action, either.Token), null, null, null);

                case ActionKind.WaitForUser:
                    return await WaitForUserAsync(stop);

                case ActionKind.Confirm when options.Unrestricted:
                    return new Done("Unrestricted mode is on, so the user isn't asked. Go ahead, if it's part of what they told you to do.", null, null, null);

                case ActionKind.Confirm:
                    // The answer lets it use this button or key, so the person has to be told which one it is.
                    var question = action.Control.Length == 0 || RiskGuard.Mentions(action.Text, action.Control) ? action.Text : $"{action.Text}\nThis uses \"{action.Control}\".";
                    if (!await ConfirmAsync(question, stop)) return Failed(Declined, SkippedAfterFailure);
                    _approval = (action.Control, question, DateTime.UtcNow);
                    return new Done($"The user approved. You may now use {action.Control} once.", null, null, null);
            }

            if (await AskIfRiskyAsync(action, either.Token, stop) is { } declined) return declined;
            SetPhase(AgentPhase.Acting, action.Status);
            ui.ClearPointer();
            await desktop.PerformAsync(action, options.Speed, either.Token);
            return default;
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            // It may have pressed something just after everything was let go of.
            desktop.ReleaseAll();
            await WaitForGateAsync(stop);
            return Failed($"Interrupted partway: the user took control of {Device.Controls}, and has now handed it back.", SkippedTakeover);
        }
        // The second is Windows blocking the input, or a close-up that couldn't be taken. The model may have another way.
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return Failed(e.Message, SkippedAfterFailure);
        }
    }

    private const string Declined = "The user declined. Don't do this step another way.";

    /// <summary>Stops for the person's OK if what the action is about to touch calls for it. Null if it can go ahead.</summary>
    private async Task<Done?> AskIfRiskyAsync(ComputerAction action, CancellationToken hands, CancellationToken stop)
    {
        if (options.Unrestricted)
        {
            // It hasn't seen what was typed, should it have to ask again later.
            options.Guard.LostTrack();
            return null;
        }
        var target = await desktop.InspectAsync(action);
        // Looking can take a moment, and the person may have started typing a message or taken over.
        hands.ThrowIfCancellationRequested();
        if (options.Guard.Check(action, target) is { } risk && !SpendApproval(risk) && !await ConfirmAsync(risk.Question, stop))
        {
            options.Guard.LostTrack();
            return Failed(Declined, SkippedAfterFailure);
        }
        hands.ThrowIfCancellationRequested();
        return null;
    }

    private bool SpendApproval(Risk risk)
    {
        if (_approval is not { } approval || DateTime.UtcNow - approval.At > TimeSpan.FromMinutes(2) || !RiskGuard.Covers(approval.Control, risk.Control)) return false;
        if (risk.MustSay is { } said && !RiskGuard.Mentions(approval.Question, said)) return false;
        _approval = null;
        return true;
    }

    private async Task<bool> ConfirmAsync(string question, CancellationToken stop)
    {
        SetPhase(AgentPhase.Confirming, "Needs your OK");
        CancellationToken redirect;
        lock (_sync) redirect = _redirect.Token;
        // Sending a new message instead of answering counts as a no.
        using var either = CancellationTokenSource.CreateLinkedTokenSource(stop, redirect);
        try { return await ui.ConfirmAsync(question, either.Token); }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return false; }
        finally { lock (_sync) _graceUntil = DateTime.UtcNow.AddSeconds(1); }
    }

    private async Task<Done> WaitForUserAsync(CancellationToken stop)
    {
        SetPhase(AgentPhase.YourTurn, "Your turn");
        TaskCompletionSource acted;
        CancellationToken redirect;
        lock (_sync)
        {
            acted = _userActed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            redirect = _redirect.Token;
        }
        using var either = CancellationTokenSource.CreateLinkedTokenSource(stop, redirect);
        try
        {
            await acted.Task.WaitAsync(TimeSpan.FromMinutes(5), either.Token);
            // They may still be typing. Give them a moment of quiet before looking.
            while (DateTime.UtcNow - _lastActivity < TimeSpan.FromSeconds(1.2)) await Task.Delay(200, either.Token);
            ui.ClearPointer();
            return new Done("The user did something. Check the new screenshot.", null, null, null);
        }
        catch (TimeoutException)
        {
            return new Done("The user hasn't done anything for five minutes. Ask if they still want help, then stop.", null, null, null);
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            return new Done("The user sent a message.", null, null, null);
        }
        finally
        {
            lock (_sync) _userActed = null;
        }
    }
}
