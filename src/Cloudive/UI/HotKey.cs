using System.Windows.Interop;
using Cloudive.Native;

namespace Cloudive.UI;

/// <summary>A system-wide keyboard shortcut.</summary>
internal sealed class HotKey : IDisposable
{
    private const int Id = 1;
    private const uint NoRepeat = 0x4000;
    private readonly HwndSource _window = new(new HwndSourceParameters("Cloudive shortcut") { ParentWindow = -3 });

    public event Action? Pressed;

    public HotKey() => _window.AddHook((nint _, int message, nint _, nint _, ref bool handled) =>
    {
        if (message == Win32.WM_HOTKEY)
        {
            handled = true;
            Pressed?.Invoke();
        }
        return 0;
    });

    /// <summary>Switches to a new shortcut. Returns false if another app already has it.</summary>
    public bool Set(string text)
    {
        Clear();
        return TryParse(text, out var modifiers, out var key) && Win32.RegisterHotKey(_window.Handle, Id, modifiers | NoRepeat, key);
    }

    public void Clear() => Win32.UnregisterHotKey(_window.Handle, Id);

    /// <summary>Accepts at least one of Ctrl, Alt or Win, plus one other key.</summary>
    public static bool TryParse(string text, out uint modifiers, out uint key)
    {
        (modifiers, key) = (0, 0);
        ushort[] keys;
        try { keys = KeyNames.ParseChord(text.Replace(" ", "")); }
        catch (ArgumentException) { return false; }

        foreach (var vk in keys)
        {
            switch (vk)
            {
                case 0x12: modifiers |= 1; break;
                case 0x11: modifiers |= 2; break;
                case 0x10: modifiers |= 4; break;
                case 0x5B: modifiers |= 8; break;
                default:
                    if (key != 0) return false;
                    key = vk;
                    break;
            }
        }
        return key != 0 && (modifiers & ~4u) != 0;
    }

    public void Dispose()
    {
        Clear();
        _window.Dispose();
    }
}
