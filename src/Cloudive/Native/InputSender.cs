using System.Runtime.InteropServices;
using static Cloudive.Native.Win32;

namespace Cloudive.Native;

public enum MouseButton { Left, Right, Middle }

/// <summary>
/// Sends mouse and keyboard input. Everything sent carries <see cref="Signature"/>, which is how
/// <see cref="UserInputMonitor"/> tells the agent's input from the person's.
/// </summary>
internal sealed class InputSender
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

    public void ButtonUp(MouseButton button)
    {
        lock (_sync) _buttonsDown.Remove(button);
        Mouse(button switch
        {
            MouseButton.Left => MOUSEEVENTF_LEFTUP,
            MouseButton.Right => MOUSEEVENTF_RIGHTUP,
            _ => MOUSEEVENTF_MIDDLEUP,
        });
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
        lock (_sync) _keysDown.Remove(vk);
        Key(vk, 0, KEYEVENTF_KEYUP | (KeyNames.IsExtended(vk) ? KEYEVENTF_EXTENDEDKEY : 0));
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

    /// <summary>Lets go of anything still held, so stopping mid-drag doesn't leave the mouse stuck.</summary>
    public void ReleaseAll()
    {
        ushort[] keys;
        MouseButton[] buttons;
        lock (_sync)
        {
            keys = [.. _keysDown];
            buttons = [.. _buttonsDown];
        }
        foreach (var button in buttons) ButtonUp(button);
        foreach (var key in keys) KeyUp(key);
    }

    private static void Mouse(uint flags, uint data = 0, int x = 0, int y = 0) => Send(new INPUT
    {
        type = INPUT_MOUSE,
        u = new INPUTUNION { mi = new MOUSEINPUT { dx = x, dy = y, mouseData = data, dwFlags = flags, dwExtraInfo = Signature } },
    });

    private static void Key(ushort vk, ushort scan, uint flags) => Send(new INPUT
    {
        type = INPUT_KEYBOARD,
        u = new INPUTUNION { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags, dwExtraInfo = Signature } },
    });

    private static void Send(INPUT input)
    {
        if (SendInput(1, [input], Marshal.SizeOf<INPUT>()) == 0)
            throw new InvalidOperationException("Windows blocked the input. The screen may be locked, or a security prompt may be open.");
    }
}
