namespace Cloudive.Native;

/// <summary>Turns key names as models write them ("Return", "ctrl+s", "cmd", "Page_Down") into virtual key codes.</summary>
internal static partial class KeyNames
{
    private static readonly Dictionary<string, ushort> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = 0x11, ["control"] = 0x11, ["control_l"] = 0x11, ["control_r"] = 0xA3,
        ["shift"] = 0x10, ["shift_l"] = 0x10, ["shift_r"] = 0xA1,
        ["alt"] = 0x12, ["alt_l"] = 0x12, ["alt_r"] = 0xA5, ["option"] = 0x12, ["menu"] = 0x12,
        ["super"] = 0x5B, ["super_l"] = 0x5B, ["win"] = 0x5B, ["windows"] = 0x5B, ["meta"] = 0x5B, ["cmd"] = 0x5B, ["command"] = 0x5B,
        ["return"] = 0x0D, ["enter"] = 0x0D, ["kp_enter"] = 0x0D,
        ["escape"] = 0x1B, ["esc"] = 0x1B, ["tab"] = 0x09, ["space"] = 0x20, ["spacebar"] = 0x20,
        ["backspace"] = 0x08, ["delete"] = 0x2E, ["del"] = 0x2E, ["insert"] = 0x2D, ["ins"] = 0x2D,
        ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["page_up"] = 0x21, ["prior"] = 0x21,
        ["pagedown"] = 0x22, ["page_down"] = 0x22, ["next"] = 0x22,
        ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
        ["arrowleft"] = 0x25, ["arrowup"] = 0x26, ["arrowright"] = 0x27, ["arrowdown"] = 0x28,
        ["capslock"] = 0x14, ["caps_lock"] = 0x14, ["numlock"] = 0x90, ["num_lock"] = 0x90,
        ["printscreen"] = 0x2C, ["print"] = 0x2C, ["pause"] = 0x13, ["apps"] = 0x5D, ["contextmenu"] = 0x5D,
        ["volumeup"] = 0xAF, ["volumedown"] = 0xAE, ["volumemute"] = 0xAD, ["playpause"] = 0xB3,
        ["plus"] = 0xBB, ["equal"] = 0xBB, ["minus"] = 0xBD, ["comma"] = 0xBC, ["period"] = 0xBE,
        ["slash"] = 0xBF, ["backslash"] = 0xDC, ["semicolon"] = 0xBA, ["apostrophe"] = 0xDE, ["grave"] = 0xC0,
        ["bracketleft"] = 0xDB, ["bracketright"] = 0xDD,
    };

    // Keys on the navigation cluster and the Windows key need the extended flag, or they act as numpad keys.
    private static readonly HashSet<ushort> Extended =
        [0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x5B, 0x5D, 0xA3, 0xA5, 0xAD, 0xAE, 0xAF, 0xB3];

    public static bool IsExtended(ushort vk) => Extended.Contains(vk);

    /// <summary>Parses "ctrl+shift+t" into the keys to hold down, in order.</summary>
    /// <exception cref="ArgumentException">A name isn't a key.</exception>
    public static ushort[] ParseChord(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0) throw new ArgumentException("No key given.");
        if (trimmed == "+") return ParseOne("+");

        // "ctrl++" means ctrl and plus.
        var plusKey = trimmed.EndsWith("++", StringComparison.Ordinal);
        if (plusKey) trimmed = trimmed[..^2];

        var keys = trimmed.Split(['+', ' '], StringSplitOptions.RemoveEmptyEntries).SelectMany(ParseOne).ToList();
        if (plusKey) keys.Add(0xBB);
        return keys.Distinct().ToArray();
    }

    private static ushort[] ParseOne(string name)
    {
        if (Map.TryGetValue(name, out var vk)) return [vk];

        if (name.Length is 2 or 3 && name[0] is 'f' or 'F' && int.TryParse(name[1..], out var f) && f is >= 1 and <= 24)
            return [(ushort)(0x6F + f)];

        if (name.Length == 1)
        {
            // An upper-case letter in a chord names the key, not Shift: "ctrl+S" is Save, not Save As.
            var scan = ScanKey(char.ToLowerInvariant(name[0]));
            if (scan != -1)
            {
                var key = (ushort)(scan & 0xFF);
                // On many layouts, characters such as @ take AltGr, which is Ctrl and Alt together.
                return [.. new[] { (0x100, (ushort)0x10), (0x200, (ushort)0x11), (0x400, (ushort)0x12) }.Where(with => (scan & with.Item1) != 0).Select(with => with.Item2), key];
            }
        }

        throw new ArgumentException($"Unknown key \"{name}\".");
    }
}
