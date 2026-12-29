using System.Diagnostics;
using System.Drawing;
using System.Text;

namespace Cloudive.Native;

/// <summary>
/// Moves the mouse and presses keys, with a mouse and keyboard of its own that only the compositor knows about. The compositor doesn't
/// say whose input something was, so this keeps track of when it last sent any, for <see cref="UserInputMonitor"/> to compare with.
/// </summary>
internal sealed class InputSender
{
    private readonly Wayland _wayland;
    private readonly Hyprland _hyprland;
    private readonly uint _pointer, _keyboard;
    private readonly Keymap _keymap = new();
    private readonly object _sync = new();
    private readonly HashSet<ushort> _keysDown = [];
    private readonly HashSet<MouseButton> _buttonsDown = [];
    private Rectangle _desktop;
    private long _lastSent, _lastEsc;

    public InputSender(Wayland wayland, Hyprland hyprland)
    {
        (_wayland, _hyprland) = (wayland, hyprland);
        var seat = wayland.Bind("wl_seat", 5);
        var pointers = wayland.Bind("zwlr_virtual_pointer_manager_v1", 1);
        _pointer = wayland.Create(pointers, 0, (request, id) => request.Add(seat).Add(id));
        var keyboards = wayland.Bind("zwp_virtual_keyboard_manager_v1", 1);
        _keyboard = wayland.Create(keyboards, 0, (request, id) => request.Add(seat).Add(id));
        SendKeymap();
        Measure();
        wayland.Sync();
    }

    /// <summary>How long ago it last did something.</summary>
    public TimeSpan Quiet => Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastSent));
    /// <summary>How long ago it last pressed Esc.</summary>
    public TimeSpan SinceEsc => Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastEsc));
    /// <summary>Where it last put the mouse, or null if it hasn't since the person had it.</summary>
    public Px? At { get; private set; }

    /// <summary>The person has the mouse now, so it's no longer where this left it.</summary>
    public void Forget() => At = null;

    /// <summary>Finds out how large the desktop is, with all of its screens. Positions are sent as a part of that.</summary>
    public void Measure()
    {
        var monitors = _hyprland.Monitors();
        if (monitors.Count > 0) _desktop = monitors.Select(m => m.Bounds).Aggregate(Rectangle.Union);
    }

    private static uint Now => (uint)Environment.TickCount64;

    private void Sent() => Interlocked.Exchange(ref _lastSent, Stopwatch.GetTimestamp());

    private void Send(params WaylandRequest[] requests)
    {
        // Before as well as after, because the compositor may tell about it before this is through.
        Sent();
        try { foreach (var request in requests) _wayland.Send(request); }
        catch (WaylandException e) { throw new InvalidOperationException($"The mouse and keyboard can't be used right now. ({e.Message})", e); }
        Sent();
    }

    private WaylandRequest Pointer(ushort code) => _wayland.To(_pointer, code);
    private WaylandRequest Frame => Pointer(4);

    // ----- the mouse

    /// <summary>Aims for the middle of the pixel, so that rounding along the way can't make it the one next to it.</summary>
    internal static (uint X, uint Y, uint Wide, uint Tall) ToPart(Px p, Rectangle desktop) =>
        ((uint)Math.Clamp((p.X - desktop.X) * 2 + 1, 0, desktop.Width * 2), (uint)Math.Clamp((p.Y - desktop.Y) * 2 + 1, 0, desktop.Height * 2), (uint)desktop.Width * 2, (uint)desktop.Height * 2);

    public void MoveTo(Px p)
    {
        At = p;
        var (x, y, wide, tall) = ToPart(p, _desktop);
        Send(Pointer(1).Add(Now).Add(x).Add(y).Add(wide).Add(tall), Frame);
    }

    public async Task GlideToAsync(Px target, TimeSpan duration, CancellationToken ct)
    {
        var from = _hyprland.Cursor();
        var clock = Stopwatch.StartNew();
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

    /// <summary>What was checked before a click is what's at that spot, so that's where the mouse has to be.</summary>
    /// <exception cref="InvalidOperationException">It isn't.</exception>
    public void MakeSureAt(Px target)
    {
        try { _wayland.Sync(); }
        catch (WaylandException e) { throw new InvalidOperationException($"The mouse and keyboard can't be used right now. ({e.Message})", e); }
        var at = _hyprland.Cursor();
        if (Math.Abs(at.X - target.X) > 2 || Math.Abs(at.Y - target.Y) > 2) throw new InvalidOperationException("The mouse was moved on the way there, so nothing was clicked. Look at the screen again.");
    }

    private void Button(MouseButton button, bool down) =>
        Send(Pointer(2).Add(Now).Add(button switch { MouseButton.Left => 0x110u, MouseButton.Right => 0x111u, _ => 0x112u }).Add(down ? 1u : 0u), Frame);

    public void ButtonDown(MouseButton button)
    {
        // Together, so that letting go of everything can't come in between and miss it.
        lock (_sync)
        {
            _buttonsDown.Add(button);
            Button(button, down: true);
        }
    }

    public void ButtonUp(MouseButton button)
    {
        lock (_sync)
        {
            Button(button, down: false);
            _buttonsDown.Remove(button);
        }
    }

    /// <param name="clicks">Up or to the right, or the other way if it's negative.</param>
    public void Wheel(int clicks, bool horizontal)
    {
        // Down and to the right count up here.
        var step = horizontal ? clicks : -clicks;
        Send(Pointer(5).Add(0u), Pointer(7).Add(Now).Add(horizontal ? 1u : 0u).AddFixed(step * 15).Add(step), Frame);
    }

    // ----- the keyboard

    private void SendKeymap()
    {
        var bytes = Encoding.UTF8.GetBytes(_keymap.Text + "\0");
        using var file = Wayland.NewSharedFile(bytes.Length);
        RandomAccess.Write(file, bytes, 0);
        Send(_wayland.To(_keyboard, 0).Add(1u).Add(file).Add((uint)bytes.Length));
    }

    private void Key(uint code, bool down) => Send(_wayland.To(_keyboard, 1).Add(Now).Add(code).Add(down ? 1u : 0u));

    private void Modifiers(uint held) => Send(_wayland.To(_keyboard, 2).Add(held).Add(0u).Add(0u).Add(0u));

    private uint Held() => _keysDown.Aggregate(0u, (held, key) => held | LinuxKeys.Modifier(key));

    public void KeyDown(ushort key)
    {
        var code = LinuxKeys.Code(key);
        if (key == 0x1B) Interlocked.Exchange(ref _lastEsc, Stopwatch.GetTimestamp());
        lock (_sync)
        {
            _keysDown.Add(key);
            Key(code, down: true);
            if (LinuxKeys.Modifier(key) != 0) Modifiers(Held());
        }
    }

    public void KeyUp(ushort key)
    {
        lock (_sync)
        {
            Key(LinuxKeys.Code(key), down: false);
            _keysDown.Remove(key);
            if (LinuxKeys.Modifier(key) != 0) Modifiers(Held());
        }
    }

    public void PressChord(ushort[] keys)
    {
        foreach (var key in keys) KeyDown(key);
        foreach (var key in keys.Reverse()) KeyUp(key);
    }

    public async Task TypeAsync(string text, CancellationToken ct)
    {
        var sent = 0;
        var clock = Stopwatch.StartNew();
        foreach (var part in Parts(text.ReplaceLineEndings("\n"), _keymap.Room))
        {
            // The app has to have read the new keyboard before the first key on it, or it would take it for another letter.
            if (_keymap.Add([.. part.EnumerateRunes().Where(IsExtra).Distinct()]))
            {
                SendKeymap();
                await Task.Delay(60, ct);
            }
            foreach (var letter in part.EnumerateRunes())
            {
                ct.ThrowIfCancellationRequested();
                // Without a pause, nobody could tell the person's own keys from these. It's also a moment to see that this isn't going into the lock screen.
                if (clock.ElapsedMilliseconds > 500)
                {
                    await Task.Delay(130, ct);
                    if (_hyprland.Locked) throw new InvalidOperationException("The screen was locked before all of it was typed. Unlock it, then say continue.");
                    clock.Restart();
                }
                if (letter.Value == '\n') PressChord([0x0D]);
                else if (letter.Value == '\t') PressChord([0x09]);
                else if (_keymap.Find(letter) is { } extra)
                {
                    Key(extra, down: true);
                    Key(extra, down: false);
                }
                else if (letter.IsBmp && KeyNames.KeyFor((char)letter.Value) is not -1 and var key) PressChord((key & 0x100) != 0 ? [0x10, (ushort)(key & 0xFF)] : [(ushort)key]);
                // Some apps drop characters when a long string arrives all at once.
                if (++sent % 8 == 0) await Task.Delay(8, ct);
            }
        }
    }

    /// <summary>Whether it isn't on an American keyboard. What can't be seen, such as a bell, is left out.</summary>
    private static bool IsExtra(Rune letter) => letter.Value is not ('\n' or '\t') && !Rune.IsControl(letter) && !(letter.IsAscii && KeyNames.KeyFor((char)letter.Value) != -1);

    /// <summary>Cuts text so that no piece has more different letters that need a key of their own than there are keys for them.</summary>
    internal static IEnumerable<string> Parts(string text, int room)
    {
        var (part, extra) = (new StringBuilder(), new HashSet<Rune>());
        foreach (var letter in text.EnumerateRunes())
        {
            if (IsExtra(letter) && !extra.Contains(letter))
            {
                if (extra.Count == room)
                {
                    yield return part.ToString();
                    part.Clear();
                    extra.Clear();
                }
                extra.Add(letter);
            }
            part.Append(letter.ToString());
        }
        if (part.Length > 0) yield return part.ToString();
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
        try
        {
            foreach (var button in buttons) ButtonUp(button);
            foreach (var key in keys) KeyUp(key);
        }
        // Then it's gone, and what it held with it.
        catch (InvalidOperationException) { }
    }
}
