using static Cloudive.Native.Win32;

namespace Cloudive.Native;

/// <summary>
/// Remembers the last window in front that wasn't Cloudive. Typing in the bar takes focus away from the
/// app being worked on, and it has to go back before the agent presses any keys.
/// </summary>
internal sealed class ForegroundTracker : IDisposable
{
    private readonly WinEventProc _proc;
    private readonly nint _hook;
    private volatile nint _last;

    public ForegroundTracker()
    {
        Note(GetForegroundWindow());
        _proc = (_, _, hwnd, _, _, _, _) => Note(hwnd);
        _hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, _proc, 0, 0, 0);
    }

    private void Note(nint hwnd)
    {
        if (hwnd != 0 && !IsOwnWindow(hwnd)) _last = hwnd;
    }

    public void Restore()
    {
        var current = GetForegroundWindow();
        if (current != 0 && !IsOwnWindow(current)) return;
        var target = _last != 0 && IsWindow(_last) && IsWindowVisible(_last) ? _last : GetShellWindow();
        SetForegroundWindow(target);
    }

    public void Dispose() => UnhookWinEvent(_hook);
}
