using System.Diagnostics;

namespace Cloudive.Native;

/// <summary>
/// Notices the person using their own mouse and keyboard. No app gets to see other apps' input here, so nothing about which keys
/// were pressed even gets this far. What there is to go by is the compositor saying that somebody did something, which counts
/// Cloudive's own input too, and where the mouse is.
/// </summary>
internal sealed class UserInputMonitor : IDisposable
{
    private const int MoveThreshold = 40;
    /// <summary>How soon after Cloudive's own input something can still be about that.</summary>
    private static readonly TimeSpan Own = TimeSpan.FromMilliseconds(70);
    private static readonly TimeSpan MoveWindow = TimeSpan.FromMilliseconds(400), DoubleEsc = TimeSpan.FromMilliseconds(500);
    /// <summary>Long enough for a shortcut of Cloudive's to be pressed in full. Its first key is all that's known at first.</summary>
    private static readonly TimeSpan Doubt = TimeSpan.FromMilliseconds(180);
    /// <summary>How long after that something can still be the end of it, such as letting go of the key.</summary>
    private static readonly TimeSpan Aftermath = TimeSpan.FromMilliseconds(700);

    private readonly Hyprland _hyprland;
    private readonly InputSender _input;
    private readonly Func<bool> _ours;
    private readonly CancellationTokenSource _closed = new();
    private readonly object _sync = new();
    private Px _last;
    private double _travel;
    /// <summary>In how many looks in a row it was somewhere else.</summary>
    private int _steps;
    private long _travelStart, _lastOwn, _lastEsc, _lastMove;
    private bool _watching;
    /// <summary>Whether somebody is using a mouse or keyboard at this moment, or is only just done.</summary>
    private volatile bool _busy;
    private long _lastTheirs;

    /// <summary>The person moved, clicked or typed outside Cloudive. Raised on a thread-pool thread.</summary>
    public event Action<UserActivity>? Activity;
    /// <summary>The person pressed Esc twice. Raised on a thread-pool thread.</summary>
    public event Action? StopRequested;

    /// <param name="ours">Whether the mouse or the keyboard is in one of Cloudive's own windows now.</param>
    public UserInputMonitor(Wayland wayland, Hyprland hyprland, InputSender input, Func<bool> ours)
    {
        (_hyprland, _input, _ours) = (hyprland, input, ours);
        var seat = wayland.Bind("wl_seat", 5);
        // The second version can also tell while something, such as a video, keeps the screen from turning off.
        var version = wayland.Has("ext_idle_notifier_v1", 2) ? 2u : 1u;
        var notifier = wayland.Bind("ext_idle_notifier_v1", version);
        wayland.Create(notifier, version == 2 ? (ushort)2 : (ushort)1, (request, id) => request.Add(id).Add(20u).Add(seat), (code, _) =>
        {
            _busy = code == 1;
            if (code != 1) return;
            if (_input.Quiet >= Own) Interlocked.Exchange(ref _lastTheirs, Stopwatch.GetTimestamp());
            ThreadPool.QueueUserWorkItem(_ => OnSomething());
        });
    }

    /// <summary>Whether to look where the mouse is, which only matters during a task.</summary>
    public bool Watching
    {
        set
        {
            lock (_sync)
            {
                if (_watching == value) return;
                _watching = value;
            }
            if (value) _ = WatchMouseAsync();
        }
    }

    /// <summary>The person just did something with Cloudive itself, such as pressing its shortcut, so that wasn't them taking over.</summary>
    public void OnOwn() => Interlocked.Exchange(ref _lastOwn, Stopwatch.GetTimestamp());

    public void OnEsc()
    {
        // The AI's own don't count.
        if (_input.SinceEsc < TimeSpan.FromMilliseconds(150)) return;
        OnOwn();
        var now = Stopwatch.GetTimestamp();
        var before = Interlocked.Exchange(ref _lastEsc, now);
        if (before == 0 || Stopwatch.GetElapsedTime(before, now) > DoubleEsc) return;
        Interlocked.Exchange(ref _lastEsc, 0);
        ThreadPool.QueueUserWorkItem(_ => StopRequested?.Invoke());
    }

    /// <summary>Somebody used a mouse or keyboard after at least a moment of quiet.</summary>
    private async void OnSomething()
    {
        try
        {
            lock (_sync) if (!_watching) return;
            var at = Stopwatch.GetTimestamp();
            if (_input.Quiet < Own) return;
            var from = _hyprland.Cursor();
            await Task.Delay(Doubt);
            // The mouse moved, which is for the other half of this to judge.
            if (Interlocked.Read(ref _lastMove) >= at || _hyprland.Cursor() != from && _input.Quiet > Doubt) return;
            if (_ours() || Interlocked.Read(ref _lastOwn) is var own && own != 0 && (own >= at || Stopwatch.GetElapsedTime(own, at) < Aftermath)) return;
            Activity?.Invoke(UserActivity.Key);
        }
        catch (InvalidOperationException) { }
    }

    private async Task WatchMouseAsync()
    {
        try { _last = _hyprland.Cursor(); }
        catch (InvalidOperationException) { }
        while (!_closed.IsCancellationRequested)
        {
            await Task.Delay(50);
            lock (_sync) if (!_watching) return;
            try { Look(); }
            catch (InvalidOperationException) { }
        }
    }

    private void Look()
    {
        // The AI may move it while this is asking.
        var before = _input.At;
        var at = _hyprland.Cursor();
        var after = _input.At;
        var last = _last;
        _last = at;
        if (Near(at, before) || Near(at, after) || _input.Quiet < Own && Between(at, before, after)) return;
        var moved = Math.Abs(at.X - last.X) + Math.Abs(at.Y - last.Y);
        if (moved == 0) return;
        var now = Stopwatch.GetTimestamp();
        Interlocked.Exchange(ref _lastMove, now);
        if (Stopwatch.GetElapsedTime(_travelStart, now) > MoveWindow) (_travel, _steps, _travelStart) = (0, 0, now);
        _travel += moved;
        _steps++;
        if (_travel <= MoveThreshold) return;
        // Hyprland puts the mouse in a window that gets the keyboard, all at once. A hand takes longer, or was at least noticed.
        if (_steps < 2 && !(_busy && _input.Quiet >= Own) && Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastTheirs), now) > MoveWindow) return;
        _travel = 0;
        _input.Forget();
        ThreadPool.QueueUserWorkItem(_ => Activity?.Invoke(UserActivity.Move));
    }

    private static bool Near(Px at, Px? other) => other is { } o && Math.Abs(at.X - o.X) <= 2 && Math.Abs(at.Y - o.Y) <= 2;

    private static bool Between(Px at, Px? a, Px? b) => a is { } p && b is { } q
        && at.X >= Math.Min(p.X, q.X) - 2 && at.X <= Math.Max(p.X, q.X) + 2 && at.Y >= Math.Min(p.Y, q.Y) - 2 && at.Y <= Math.Max(p.Y, q.Y) + 2;

    public void Dispose() => _closed.Cancel();
}
