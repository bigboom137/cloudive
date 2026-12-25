using System.Diagnostics;
using Cloudive.Native;

namespace Cloudive.Agent;

internal sealed class WindowsDesktop(InputSender input, ForegroundTracker foreground, Func<int> maxEdge) : IDesktop
{
    /// <summary>Makes Cloudive's own windows ignore the mouse while the agent is using it.</summary>
    public Action<bool>? SetClickThrough { get; set; }

    /// <summary>Raised with the real screen position just before the agent acts there.</summary>
    public event Action<Px>? ActingAt;

    /// <summary>How long to wait for the person to be done with the lock screen or a permission prompt, which Windows doesn't let anybody see.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(1);

    private PcSystem? _system;
    private PcSystem System => _system ??= new PcSystem(new WindowsPc(input, () => View.Bounds));

    public ScreenView View { get; private set; } = ScreenView.AtCursor(1920);
    public Px Cursor => View.FromScreen(Win32.CursorPosition());

    public void SelectScreen() => View = ScreenView.AtCursor(maxEdge());

    public Task<Shot> CaptureAsync(CancellationToken ct) => PatientlyAsync(Capture, Patience, ct);

    private Shot Capture()
    {
        View = View.Current(maxEdge());
        return View.Capture();
    }

    /// <summary>Keeps trying while the screen can't be seen, so that answering a permission prompt doesn't end the task.</summary>
    internal static async Task<T> PatientlyAsync<T>(Func<T> look, TimeSpan patience, CancellationToken ct)
    {
        for (var clock = Stopwatch.StartNew(); ;)
        {
            try { return look(); }
            catch (InvalidOperationException) when (clock.Elapsed < patience) { await Task.Delay(250, ct); }
        }
    }

    public Task<Shot> CaptureCloseUpAsync(Px a, Px b, CancellationToken ct) => Task.FromResult(View.CaptureRegion(a, b));

    public async Task<Shot> CaptureSettledAsync(CancellationToken ct)
    {
        await Task.Delay(120, ct);
        var previous = await PatientlyAsync(() => View.Thumbprint(), Patience, ct);
        var clock = Stopwatch.StartNew();
        // Videos and spinners never settle, so there is a limit.
        while (clock.ElapsedMilliseconds < 1500)
        {
            await Task.Delay(120, ct);
            var current = await PatientlyAsync(() => View.Thumbprint(), Patience, ct);
            var changed = 0;
            for (var i = 0; i < current.Length; i++)
                if (Math.Abs(current[i] - previous[i]) > 12) changed++;
            if (changed < current.Length / 200) break;
            previous = current;
        }
        return await CaptureAsync(ct);
    }

    public Task<string> UseSystemAsync(ComputerAction action, CancellationToken ct) => System.UseAsync(action, ct);

    public Task<ActionTarget> InspectAsync(ComputerAction action)
    {
        if (action.Kind == ActionKind.System) return System.InspectAsync(action);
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
            // Otherwise it could change its own settings, such as what it has to ask about.
            if (action.Kind is ActionKind.Click or ActionKind.Drag or ActionKind.MouseDown && Win32.IsOwnToClickAt(from ?? at ?? Win32.CursorPosition()))
                throw new ArgumentException("That's a window of Cloudive itself, which only the user may operate. Work in another one, or ask them.");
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
