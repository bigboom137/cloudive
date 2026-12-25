using System.Runtime.InteropServices;
using static Cloudive.Native.Win32;

namespace Cloudive.Native;

/// <summary>
/// Sends mouse and keyboard input. Everything sent carries <see cref="Signature"/>, which is how
/// <see cref="UserInputMonitor"/> tells the agent's input from the person's.
/// </summary>
/// <param name="send">Gives it to Windows, and returns whether Windows took it. Tests swap in a fake.</param>
internal sealed class InputSender(Func<INPUT, bool>? send = null)
{
    public static readonly nuint Signature = 0xC10D17E;

    private readonly object _sync = new();
    private readonly HashSet<ushort> _keysDown = [];
    private readonly HashSet<MouseButton> _buttonsDown = [];

    public void MoveTo(Px p)
    {
        var x = ToAbsolute(p.X, GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_CXVIRTUALSCREEN));
        var y = ToAbsolute(p.Y, GetSystemMetrics(SM_YVIRTUALSCREEN), GetSystemMetrics(SM_CYVIRTUALSCREEN));
        Mouse(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK, 0, x, y);
    }

    /// <summary>Absolute positions run from 0 to 65535 over the virtual desktop. Rounding up lands on the exact pixel.</summary>
    internal static int ToAbsolute(int pixel, int start, int size) => (int)(((long)(pixel - start) * 65536 + size - 1) / size);

    public async Task GlideToAsync(Px target, TimeSpan duration, CancellationToken ct)
    {
        var from = CursorPosition();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed < duration && from != target)
        {
            ct.ThrowIfCancellationRequested();
            var t = clock.Elapsed / duration;
            var eased = 1 - Math.Pow(1 - t, 3);
            MoveTo(new Px((int)(from.X + (target.X - from.X) * eased), (int)(from.Y + (target.Y - from.Y) * eased)));
            await Task.Delay(8, ct);
        }
        MoveTo(target);
    }

    public void ButtonDown(MouseButton button)
    {
        lock (_sync) _buttonsDown.Add(button);
        Mouse(button switch
        {
            MouseButton.Left => MOUSEEVENTF_LEFTDOWN,
            MouseButton.Right => MOUSEEVENTF_RIGHTDOWN,
            _ => MOUSEEVENTF_MIDDLEDOWN,
        });
    }

    // What's let go of only counts as that once Windows has taken it.
    public void ButtonUp(MouseButton button)
    {
        Mouse(button switch
        {
            MouseButton.Left => MOUSEEVENTF_LEFTUP,
            MouseButton.Right => MOUSEEVENTF_RIGHTUP,
            _ => MOUSEEVENTF_MIDDLEUP,
        });
        lock (_sync) _buttonsDown.Remove(button);
    }

    public void Wheel(int clicks, bool horizontal) =>
        Mouse(horizontal ? MOUSEEVENTF_HWHEEL : MOUSEEVENTF_WHEEL, unchecked((uint)(clicks * 120)));

    public void KeyDown(ushort vk)
    {
        lock (_sync) _keysDown.Add(vk);
        Key(vk, 0, KeyNames.IsExtended(vk) ? KEYEVENTF_EXTENDEDKEY : 0);
    }

    public void KeyUp(ushort vk)
    {
        Key(vk, 0, KEYEVENTF_KEYUP | (KeyNames.IsExtended(vk) ? KEYEVENTF_EXTENDEDKEY : 0));
        lock (_sync) _keysDown.Remove(vk);
    }

    public void PressChord(ushort[] keys)
    {
        foreach (var key in keys) KeyDown(key);
        foreach (var key in keys.Reverse()) KeyUp(key);
    }

    public async Task TypeAsync(string text, CancellationToken ct)
    {
        var sent = 0;
        foreach (var ch in text.ReplaceLineEndings("\n"))
        {
            ct.ThrowIfCancellationRequested();
            switch (ch)
            {
                case '\n': PressChord([0x0D]); break;
                case '\t': PressChord([0x09]); break;
                default:
                    Key(0, ch, KEYEVENTF_UNICODE);
                    Key(0, ch, KEYEVENTF_UNICODE | KEYEVENTF_KEYUP);
                    break;
            }
            // Some apps drop characters when a long string arrives all at once.
            if (++sent % 12 == 0) await Task.Delay(8, ct);
        }
    }

    /// <summary>
    /// Lets go of anything still held, so stopping mid-drag doesn't leave the mouse stuck. While Windows is showing its lock
    /// screen or a permission prompt it takes no input, so what's left then is let go of as soon as that's over.
    /// </summary>
    public void ReleaseAll()
    {
        if (!TryReleaseAll() && Interlocked.Exchange(ref _releasing, 1) == 0) _ = ReleaseLaterAsync();
    }

    private int _releasing;

    private async Task ReleaseLaterAsync()
    {
        do await Task.Delay(300);
        while (!TryReleaseAll());
        _releasing = 0;
    }

    private bool TryReleaseAll()
    {
        ushort[] keys;
        MouseButton[] buttons;
        lock (_sync)
        {
            keys = [.. _keysDown];
            buttons = [.. _buttonsDown];
        }
        try
        {
            foreach (var button in buttons) ButtonUp(button);
            foreach (var key in keys) KeyUp(key);
            return true;
        }
        catch (InvalidOperationException) { return false; }
    }

    /// <summary>Moves nothing. Windows only lets a program bring a window to the front if the last input came from it, and this counts.</summary>
    public void Nudge() => Mouse(0);

    private void Mouse(uint flags, uint data = 0, int x = 0, int y = 0) => Send(new INPUT
    {
        type = INPUT_MOUSE,
        u = new INPUTUNION { mi = new MOUSEINPUT { dx = x, dy = y, mouseData = data, dwFlags = flags, dwExtraInfo = Signature } },
    });

    private void Key(ushort vk, ushort scan, uint flags) => Send(new INPUT
    {
        type = INPUT_KEYBOARD,
        u = new INPUTUNION { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags, dwExtraInfo = Signature } },
    });

    private void Send(INPUT input)
    {
        if (!(send?.Invoke(input) ?? SendInput(1, [input], Marshal.SizeOf<INPUT>()) != 0))
            throw new InvalidOperationException("Windows blocked the input. The screen may be locked, or a security prompt may be open.");
    }
}
