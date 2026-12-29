using System.Windows.Interop;
using Cloudive.Native;

namespace Cloudive.UI;

/// <summary>A system-wide keyboard shortcut.</summary>
internal sealed partial class HotKey : IDisposable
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

    public void Dispose()
    {
        Clear();
        _window.Dispose();
    }
}
