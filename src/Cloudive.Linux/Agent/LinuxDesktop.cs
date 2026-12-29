using System.Diagnostics;
using System.Drawing;
using Cloudive.Native;
using SkiaSharp;
using Monitor = Cloudive.Native.Monitor;

namespace Cloudive.Agent;

/// <summary>What Cloudive itself has on the screen, which mustn't be in the pictures or in the way.</summary>
internal interface IOverlays
{
    /// <summary>Takes everything of Cloudive's off the screen until what it returns is disposed. That's done once the compositor has shown it like that.</summary>
    Task<IAsyncDisposable> HideAsync();
    /// <summary>Which parts of the desktop have something of Cloudive's in them.</summary>
    Task<IReadOnlyList<Rectangle>> CoveredAsync();
    /// <summary>Lets clicks through to what's underneath, and gives up the keyboard.</summary>
    Task StepAsideAsync();
    /// <summary>Takes clicks again.</summary>
    void Return();
}

internal sealed class LinuxDesktop(Hyprland hyprland, Screen screen, InputSender input, TargetProbe probe, IOverlays overlays, Func<int> maxEdge) : IDesktop
{
    /// <summary>Raised with the position just before the agent acts there.</summary>
    public event Action<Px>? ActingAt;
    /// <summary>It works on another monitor now, because something was opened there.</summary>
    public event Action? Moved;

    /// <summary>How long to wait for the person to be done with the lock screen.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(1);

    private PcSystem? _system;
    private PcSystem System => _system ??= new PcSystem(new LinuxPc(hyprland, Follow));

    public ScreenView View { get; private set; } = new(new Rectangle(0, 0, 1920, 1080), 1920);
    public Px Cursor => View.FromScreen(hyprland.Cursor());

    public void SelectScreen()
    {
        var at = hyprland.Cursor();
        var monitors = hyprland.Monitors();
        input.Measure();
        View = ScreenView.Of(monitors.FirstOrDefault(m => m.Bounds.Contains(at.X, at.Y)) ?? monitors.FirstOrDefault() ?? throw new InvalidOperationException("There's no monitor to work on."), maxEdge());
    }

    private void Follow(string monitor)
    {
        if (monitor == View.Monitor || hyprland.Monitors().FirstOrDefault(m => m.Name == monitor) is not { } there) return;
        View = ScreenView.Of(there, maxEdge());
        Moved?.Invoke();
    }

    /// <exception cref="InvalidOperationException">It is.</exception>
    private void RefuseIfLocked()
    {
        if (hyprland.Locked) throw new InvalidOperationException("The screen is locked. Unlock it, then say continue.");
    }

    /// <summary>The monitor as it is now. It may have got another resolution or been turned, or been unplugged, and then it's another one.</summary>
    private Monitor Current()
    {
        // Pictures of the lock screen say nothing, and it's not for the AI to use.
        RefuseIfLocked();
        var monitors = hyprland.Monitors();
        var now = monitors.FirstOrDefault(m => m.Name == View.Monitor) ?? monitors.FirstOrDefault() ?? throw new InvalidOperationException("There's no monitor to work on.");
        if (now.Bounds != View.Bounds || now.Name != View.Monitor)
        {
            View = ScreenView.Of(now, maxEdge());
            input.Measure();
        }
        return now;
    }

    /// <summary>Keeps trying while the screen can't be seen, so that locking it for a moment doesn't end the task.</summary>
    internal static async Task<T> PatientlyAsync<T>(Func<Task<T>> look, TimeSpan patience, CancellationToken ct)
    {
        for (var clock = Stopwatch.StartNew(); ;)
        {
            try { return await look(); }
            catch (InvalidOperationException) when (clock.Elapsed < patience) { await Task.Delay(250, ct); }
        }
    }

    // ----- looking

    public Task<Shot> CaptureAsync(CancellationToken ct) => PatientlyAsync(async () =>
    {
        var monitor = Current();
        await using var _ = await overlays.HideAsync();
        using var picture = await screen.GrabAsync(monitor, new Rectangle(Point.Empty, monitor.Bounds.Size), ct);
        return Screen.Encode(picture, View.ShotWidth, View.ShotHeight);
    }, Patience, ct);

    public async Task<Shot> CaptureCloseUpAsync(Px a, Px b, CancellationToken ct)
    {
        var (region, width, height) = View.CloseUp(a, b);
        var monitor = Current();
        region.Offset(-monitor.Bounds.X, -monitor.Bounds.Y);
        await using var _ = await overlays.HideAsync();
        using var picture = await screen.GrabAsync(monitor, region, ct);
        return Screen.Encode(picture, width, height);
    }

    public async Task<Shot> CaptureSettledAsync(CancellationToken ct)
    {
        await Task.Delay(120, ct);
        var previous = await PatientlyAsync(() => ThumbprintAsync(ct), Patience, ct);
        var clock = Stopwatch.StartNew();
        // Videos and spinners never settle, so there is a limit.
        while (clock.ElapsedMilliseconds < 1500)
        {
            await Task.Delay(120, ct);
            var current = await PatientlyAsync(() => ThumbprintAsync(ct), Patience, ct);
            var changed = 0;
            for (var i = 0; i < current.Length; i++)
                if (Math.Abs(current[i] - previous[i]) > 12) changed++;
            if (changed < current.Length / 200) break;
            previous = current;
        }
        return await CaptureAsync(ct);
    }

    /// <summary>Without hiding anything, because that would make it flicker. What's Cloudive's is left out instead.</summary>
    private async Task<byte[]> ThumbprintAsync(CancellationToken ct)
    {
        var monitor = Current();
        using var picture = await screen.GrabAsync(monitor, new Rectangle(Point.Empty, monitor.Bounds.Size), ct);
        var whole = monitor.Bounds;
        return Screen.Thumbprint(picture, (await overlays.CoveredAsync()).Select(area =>
            new RectangleF((area.X - whole.X) / (float)whole.Width, (area.Y - whole.Y) / (float)whole.Height, area.Width / (float)whole.Width, area.Height / (float)whole.Height)));
    }

    // ----- doing

    public Task<string> UseSystemAsync(ComputerAction action, CancellationToken ct) => System.UseAsync(action, ct);

    public async Task<ActionTarget> InspectAsync(ComputerAction action)
    {
        if (action.Kind == ActionKind.System) return await System.InspectAsync(action);
        Px? at = action.At is { } p ? View.ToScreen(p) : null;
        RefuseIfLocked();
        await overlays.StepAsideAsync();
        try
        {
            hyprland.Restore();
            // Only now, because Hyprland may have moved the mouse along with the keyboard.
            Px? click = action.Kind is ActionKind.Click ? at ?? hyprland.Cursor() : action.Kind is ActionKind.MouseDown ? hyprland.Cursor() : null;
            return await probe.InspectAsync(click);
        }
        finally { overlays.Return(); }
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
        foreach (var key in modifiers.Concat(chord)) LinuxKeys.Code(key);
        Px? at = action.At is { } a ? View.ToScreen(a) : null, from = action.From is { } f ? View.ToScreen(f) : null;

        var glide = TimeSpan.FromMilliseconds(speed switch { Speed.Deliberate => 350, Speed.Balanced => 130, _ => 0 });
        RefuseIfLocked();
        await overlays.StepAsideAsync();
        try
        {
            // That can take a moment, and the person may have stopped it or taken over.
            ct.ThrowIfCancellationRequested();
            var free = hyprland.Restore();
            if (!free && action.Kind is ActionKind.Type or ActionKind.Key or ActionKind.HoldKey)
                throw new ArgumentException("A window of Cloudive itself has the keyboard, which only the user may operate. Click in another window first, or ask them to close it.");
            // Another monitor may have been plugged in, which changes what positions mean.
            input.Measure();
            // Otherwise it could change its own settings, such as what it has to ask about.
            if (action.Kind is ActionKind.Click or ActionKind.Drag or ActionKind.MouseDown && hyprland.At(from ?? at ?? hyprland.Cursor()) is { Ours: true })
                throw new ArgumentException("That's a window of Cloudive itself, which only the user may operate. Work in another one, or ask them.");
            ct.ThrowIfCancellationRequested();
            if ((from ?? at) is { } first) ActingAt?.Invoke(first);
            foreach (var key in modifiers) input.KeyDown(key);

            switch (action.Kind)
            {
                case ActionKind.Move:
                    await input.GlideToAsync(at!.Value, glide, ct);
                    break;

                case ActionKind.Click:
                    if (at is { } target)
                    {
                        await input.GlideToAsync(target, glide, ct);
                        input.MakeSureAt(target);
                    }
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
                    input.MakeSureAt(from.Value);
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
        finally { overlays.Return(); }
        await Task.Delay(speed switch { Speed.Deliberate => 400, Speed.Balanced => 60, _ => 10 }, ct);
    }

    public void ReleaseAll() => input.ReleaseAll();
}
