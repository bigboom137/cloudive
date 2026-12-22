using System.Runtime.InteropServices;
using System.Windows.Threading;
using static Cloudive.Native.Win32;

namespace Cloudive.Native;

public enum UserActivity { Move, Click, Key }

/// <summary>
/// Watches for the person using their own mouse and keyboard. It ignores input the agent sent, and
/// input aimed at Cloudive's own windows. Nothing about which keys were pressed leaves this class.
/// </summary>
internal sealed class UserInputMonitor : IDisposable
{
    private const int MoveThreshold = 40;
    private static readonly TimeSpan MoveWindow = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan DoubleEsc = TimeSpan.FromMilliseconds(500);

    private readonly HookProc _mouseProc, _keyProc;
    private readonly Thread _thread;
    private Dispatcher? _dispatcher;
    private nint _mouseHook, _keyHook;

    private Px _last;
    private double _travel;
    private uint _travelStart;
    private uint _lastEsc;

    /// <summary>The person moved, clicked or typed outside Cloudive. Raised on a thread-pool thread.</summary>
    public event Action<UserActivity>? Activity;

    /// <summary>The person pressed Esc twice. Raised on a thread-pool thread.</summary>
    public event Action? StopRequested;

    public UserInputMonitor()
    {
        _mouseProc = OnMouse;
        _keyProc = OnKey;
        // Low-level hooks stall the whole system's input if their thread is busy, so they get their own.
        _thread = new Thread(Run) { IsBackground = true, Name = "Input monitor", Priority = ThreadPriority.AboveNormal };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    private void Run()
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
        _last = CursorPosition();
        var module = GetModuleHandleW(null);
        _mouseHook = SetWindowsHookExW(WH_MOUSE_LL, _mouseProc, module, 0);
        _keyHook = SetWindowsHookExW(WH_KEYBOARD_LL, _keyProc, module, 0);
        Dispatcher.Run();
        UnhookWindowsHookEx(_mouseHook);
        UnhookWindowsHookEx(_keyHook);
    }

    private nint OnMouse(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            var at = new Px(info.pt.X, info.pt.Y);
            var mine = info.dwExtraInfo == InputSender.Signature;

            if ((int)wParam == WM_MOUSEMOVE)
            {
                if (!mine)
                {
                    if (info.time - _travelStart > MoveWindow.TotalMilliseconds) (_travel, _travelStart) = (0, info.time);
                    _travel += Math.Abs(at.X - _last.X) + Math.Abs(at.Y - _last.Y);
                    if (_travel > MoveThreshold)
                    {
                        _travel = 0;
                        Raise(UserActivity.Move);
                    }
                }
                _last = at;
            }
            else if (!mine && (int)wParam is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN or WM_MOUSEWHEEL && !IsOwnWindowAt(at))
            {
                Raise((int)wParam == WM_MOUSEWHEEL ? UserActivity.Move : UserActivity.Click);
            }
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    private nint OnKey(int code, nint wParam, nint lParam)
    {
        if (code >= 0 && (int)wParam is WM_KEYDOWN or WM_SYSKEYDOWN)
        {
            var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            if (info.dwExtraInfo != InputSender.Signature)
            {
                if (info.vkCode == 0x1B)
                {
                    if (_lastEsc != 0 && info.time - _lastEsc < DoubleEsc.TotalMilliseconds)
                    {
                        _lastEsc = 0;
                        ThreadPool.QueueUserWorkItem(_ => StopRequested?.Invoke());
                    }
                    else _lastEsc = info.time;
                }
                // A lone modifier is usually the start of Cloudive's own shortcut, not someone taking over.
                else if (info.vkCode is not (>= 0x10 and <= 0x12 or >= 0xA0 and <= 0xA5 or 0x5B or 0x5C) && !IsOwnWindow(GetForegroundWindow()))
                {
                    Raise(UserActivity.Key);
                }
            }
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    private void Raise(UserActivity activity) => ThreadPool.QueueUserWorkItem(_ => Activity?.Invoke(activity));

    public void Dispose() => _dispatcher?.InvokeShutdown();
}
