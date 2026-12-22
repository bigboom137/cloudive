using Cloudive.Native;

namespace Cloudive.Agent;

public enum Speed { Deliberate, Balanced, Fast }

/// <summary>The computer as the agent loop sees it. Tests swap in a fake.</summary>
public interface IDesktop
{
    ScreenView View { get; }
    /// <summary>Picks the monitor to work on for the task that is starting.</summary>
    void SelectScreen();
    Shot Capture();
    /// <summary>Waits for the screen to stop changing, then captures it.</summary>
    Task<Shot> CaptureSettledAsync(CancellationToken ct);
    Task<ActionTarget> InspectAsync(ComputerAction action);
    Task PerformAsync(ComputerAction action, Speed speed, CancellationToken ct);
    Px Cursor { get; }
    void ReleaseAll();
}

internal sealed class WindowsDesktop(InputSender input, ForegroundTracker foreground, Func<int> maxEdge) : IDesktop
{
    /// <summary>Makes Cloudive's own windows ignore the mouse while the agent is using it.</summary>
    public Action<bool>? SetClickThrough { get; set; }

    /// <summary>Raised with the real screen position just before the agent acts there.</summary>
    public event Action<Px>? ActingAt;

    public ScreenView View { get; private set; } = ScreenView.AtCursor(1920);
    public Px Cursor => View.FromScreen(Win32.CursorPosition());

    public void SelectScreen() => View = ScreenView.AtCursor(maxEdge());

    public Shot Capture() => View.Capture();

    public async Task<Shot> CaptureSettledAsync(CancellationToken ct)
    {
        await Task.Delay(120, ct);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var previous = View.Thumbprint();
        // Videos and spinners never settle, so there is a limit.
        while (clock.ElapsedMilliseconds < 1500)
        {
            await Task.Delay(120, ct);
            var current = View.Thumbprint();
            var changed = 0;
            for (var i = 0; i < current.Length; i++)
                if (Math.Abs(current[i] - previous[i]) > 12) changed++;
            if (changed < current.Length / 200) break;
            previous = current;
        }
        return View.Capture();
    }

    public Task<ActionTarget> InspectAsync(ComputerAction action)
    {
        Px? click = action.Kind is ActionKind.Click ? (action.At is { } p ? View.ToScreen(p) : Win32.CursorPosition())
            : action.Kind is ActionKind.MouseDown ? Win32.CursorPosition() : null;
        foreground.Restore();
        SetClickThrough?.Invoke(true);
        return InspectAndRestore(click);
    }

    private async Task<ActionTarget> InspectAndRestore(Px? click)
    {
        try { return await TargetProbe.InspectAsync(click); }
        finally { SetClickThrough?.Invoke(false); }
    }

    public async Task PerformAsync(ComputerAction action, Speed speed, CancellationToken ct)
    {
        if (action.Kind == ActionKind.Wait)
        {
            await Task.Delay(TimeSpan.FromSeconds(action.Seconds), ct);
            return;
        }

        // Check names and positions before touching anything.
        var modifiers = action.Modifiers.Length > 0 ? KeyNames.ParseChord(action.Modifiers) : [];
        var chord = action.Kind is ActionKind.Key or ActionKind.HoldKey ? KeyNames.ParseChord(action.Text) : [];
        Px? at = action.At is { } a ? View.ToScreen(a) : null, from = action.From is { } f ? View.ToScreen(f) : null;

        var glide = TimeSpan.FromMilliseconds(speed switch { Speed.Deliberate => 350, Speed.Balanced => 130, _ => 0 });
        foreground.Restore();
        SetClickThrough?.Invoke(true);
        try
        {
            if ((from ?? at) is { } first) ActingAt?.Invoke(first);
            foreach (var key in modifiers) input.KeyDown(key);

            switch (action.Kind)
            {
                case ActionKind.Move:
                    await input.GlideToAsync(at!.Value, glide, ct);
                    break;

                case ActionKind.Click:
                    if (at is { } target) await input.GlideToAsync(target, glide, ct);
                    await Task.Delay(15, ct);
                    for (var i = 0; i < action.Clicks; i++)
                    {
                        input.ButtonDown(action.Button);
                        await Task.Delay(20, ct);
                        input.ButtonUp(action.Button);
                        await Task.Delay(30, ct);
                    }
                    break;

                case ActionKind.Drag:
                    await input.GlideToAsync(from!.Value, glide, ct);
                    input.ButtonDown(MouseButton.Left);
                    await Task.Delay(80, ct);
                    // Apps only notice a drag if the pointer passes through the points between.
                    await input.GlideToAsync(at!.Value, TimeSpan.FromMilliseconds(Math.Max(250, glide.TotalMilliseconds)), ct);
                    await Task.Delay(80, ct);
                    input.ButtonUp(MouseButton.Left);
                    break;

                case ActionKind.MouseDown: input.ButtonDown(MouseButton.Left); break;
                case ActionKind.MouseUp: input.ButtonUp(MouseButton.Left); break;

                case ActionKind.Scroll:
                    if (at is { } over) await input.GlideToAsync(over, glide, ct);
                    var step = action.Direction is "up" or "right" ? 1 : -1;
                    for (var i = 0; i < action.Amount; i++)
                    {
                        input.Wheel(step, action.Direction is "left" or "right");
                        await Task.Delay(12, ct);
                    }
                    break;

                case ActionKind.Type:
                    await input.TypeAsync(action.Text, ct);
                    break;

                case ActionKind.Key:
                    for (var i = 0; i < action.Amount; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        input.PressChord(chord);
                        await Task.Delay(20, ct);
                    }
                    break;

                case ActionKind.HoldKey:
                    foreach (var key in chord) input.KeyDown(key);
                    await Task.Delay(TimeSpan.FromSeconds(action.Seconds), ct);
                    foreach (var key in chord) input.KeyUp(key);
                    break;
            }

            foreach (var key in modifiers.Reverse()) input.KeyUp(key);
        }
        catch
        {
            input.ReleaseAll();
            throw;
        }
        finally
        {
            SetClickThrough?.Invoke(false);
        }
        await Task.Delay(speed switch { Speed.Deliberate => 400, Speed.Balanced => 60, _ => 10 }, ct);
    }

    public void ReleaseAll() => input.ReleaseAll();
}
