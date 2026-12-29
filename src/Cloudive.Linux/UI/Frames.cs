using System.Runtime.CompilerServices;

namespace Cloudive.UI;

/// <summary>Tells when what a window has now has really made it to the screen.</summary>
internal static class Frames
{
    private sealed class Waiting
    {
        public nint Clock;
        public List<(TaskCompletionSource Done, int Left)> For = [];
    }

    // One for each window, because every time somebody starts listening to GTK, a little stays behind.
    private static readonly ConditionalWeakTable<Gtk.Widget, Waiting> Windows = [];

    /// <param name="window">A window or a menu, which has to be on the screen.</param>
    public static Task ShownAsync(Gtk.Widget window)
    {
        if (window is not Gtk.Native native || native.GetSurface() is not { } surface) return Task.CompletedTask;
        var clock = surface.GetFrameClock();
        var waiting = Windows.GetOrCreateValue(window);
        if (waiting.Clock != clock.Handle.DangerousGetHandle())
        {
            waiting.Clock = clock.Handle.DangerousGetHandle();
            var about = new WeakReference<Gtk.Widget>(window);
            clock.OnAfterPaint += (_, _) => OnDrawn(about, waiting);
        }
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // GTK can only draw a second time once the compositor has shown the first. Having been given it isn't enough,
        // because it waits for the graphics card to be done with it.
        waiting.For.Add((done, 2));
        window.QueueDraw();
        return done.Task;
    }

    private static void OnDrawn(WeakReference<Gtk.Widget> window, Waiting waiting)
    {
        if (waiting.For.Count == 0) return;
        foreach (var (done, left) in waiting.For) if (left <= 1) done.TrySetResult();
        waiting.For = waiting.For.Where(one => one.Left > 1).Select(one => (one.Done, one.Left - 1)).ToList();
        if (waiting.For.Count > 0 && window.TryGetTarget(out var still)) still.QueueDraw();
    }
}
