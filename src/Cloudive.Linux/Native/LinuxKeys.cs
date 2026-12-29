using System.Runtime.InteropServices;
using System.Text;

namespace Cloudive.Native;

internal static partial class KeyNames
{
    /// <summary>
    /// The key that types a character, with 0x100 added if it needs Shift, or -1. It's for an American keyboard, whatever the person's
    /// own is, because that's what <see cref="InputSender"/> tells the compositor its keyboard is.
    /// </summary>
    private static short ScanKey(char c)
    {
        if (c is >= 'a' and <= 'z') return (short)(c - 'a' + 0x41);
        if (c is >= 'A' and <= 'Z') return (short)(c - 'A' + 0x41 | 0x100);
        if (c is >= '0' and <= '9') return (short)c;
        const string plain = " ;=,-./`[\\]'", shifted = "\0:+<_>?~{|}\"";
        ReadOnlySpan<byte> keys = [0x20, 0xBA, 0xBB, 0xBC, 0xBD, 0xBE, 0xBF, 0xC0, 0xDB, 0xDC, 0xDD, 0xDE];
        if (plain.IndexOf(c) is >= 0 and var at) return keys[at];
        if (c != '\0' && shifted.IndexOf(c) is >= 0 and var over) return (short)(keys[over] | 0x100);
        return ")!@#$%^&*(".IndexOf(c) is >= 0 and var digit ? (short)('0' + digit | 0x100) : (short)-1;
    }

    /// <summary>The key for a character, for typing it.</summary>
    internal static short KeyFor(char c) => ScanKey(c);
}

/// <summary>What Linux calls the keys that <see cref="KeyNames"/> knows by their Windows numbers.</summary>
internal static class LinuxKeys
{
    public const uint Shift = 1, Control = 4, Alt = 8, Super = 64;

    /// <summary>The modifier a key is, or 0 if it isn't one.</summary>
    public static uint Modifier(ushort key) => key switch
    {
        0x10 or 0xA0 or 0xA1 => Shift,
        0x11 or 0xA2 or 0xA3 => Control,
        0x12 or 0xA4 or 0xA5 => Alt,
        0x5B or 0x5C => Super,
        _ => 0,
    };

    private static readonly Dictionary<ushort, (uint Code, string Name)> Keys = new()
    {
        [0x08] = (14, "BackSpace"), [0x09] = (15, "Tab"), [0x0D] = (28, "Return"), [0x13] = (119, "Pause"), [0x14] = (58, "Caps_Lock"), [0x1B] = (1, "Escape"), [0x20] = (57, "space"),
        [0x21] = (104, "Prior"), [0x22] = (109, "Next"), [0x23] = (107, "End"), [0x24] = (102, "Home"), [0x25] = (105, "Left"), [0x26] = (103, "Up"), [0x27] = (106, "Right"), [0x28] = (108, "Down"),
        [0x2C] = (99, "Print"), [0x2D] = (110, "Insert"), [0x2E] = (111, "Delete"), [0x5D] = (127, "Menu"), [0x90] = (69, "Num_Lock"),
        [0x10] = (42, "Shift_L"), [0xA1] = (54, "Shift_R"), [0x11] = (29, "Control_L"), [0xA3] = (97, "Control_R"), [0x12] = (56, "Alt_L"), [0xA5] = (100, "Alt_R"), [0x5B] = (125, "Super_L"),
        [0xAD] = (113, "XF86AudioMute"), [0xAE] = (114, "XF86AudioLowerVolume"), [0xAF] = (115, "XF86AudioRaiseVolume"), [0xB3] = (164, "XF86AudioPlay"),
        [0xBA] = (39, "semicolon"), [0xBB] = (13, "equal"), [0xBC] = (51, "comma"), [0xBD] = (12, "minus"), [0xBE] = (52, "period"), [0xBF] = (53, "slash"), [0xC0] = (41, "grave"),
        [0xDB] = (26, "bracketleft"), [0xDC] = (43, "backslash"), [0xDD] = (27, "bracketright"), [0xDE] = (40, "apostrophe"),
    };

    static LinuxKeys()
    {
        // In the order they have on the keyboard, which is how Linux numbers them.
        foreach (var (row, first) in new[] { ("1234567890", 2u), ("QWERTYUIOP", 16u), ("ASDFGHJKL", 30u), ("ZXCVBNM", 44u) })
            for (var i = 0; i < row.Length; i++) Keys[row[i]] = (first + (uint)i, char.ToLowerInvariant(row[i]).ToString());
        for (var f = 1; f <= 24; f++) Keys[(ushort)(0x6F + f)] = (f <= 10 ? 58u + (uint)f : f <= 12 ? 76u + (uint)f : 170u + (uint)f, LateName(f) ?? $"F{f}");
    }

    /// <summary>What the usual keyboard descriptions call the function keys that hardly any keyboard has.</summary>
    private static string? LateName(int f) => f switch
    {
        13 => "XF86Tools", 14 => "XF86Launch5", 15 => "XF86Launch6", 16 => "XF86Launch7", 17 => "XF86Launch8", 18 => "XF86Launch9",
        20 => "XF86AudioMicMute", 21 => "XF86TouchpadToggle", 22 => "XF86TouchpadOn", 23 => "XF86TouchpadOff", _ => null,
    };

    /// <exception cref="ArgumentException">There's no such key here.</exception>
    public static uint Code(ushort key) => Keys.TryGetValue(key, out var found) ? found.Code : throw new ArgumentException("That key can't be pressed on this PC.");

    /// <summary>What Hyprland calls it in a shortcut.</summary>
    public static string? Name(ushort key) => Keys.TryGetValue(key, out var found) ? found.Name : null;
}

/// <summary>
/// Describes a keyboard to the compositor: an American one, with keys that nothing else uses turned into whichever other
/// letters are needed at the moment, such as é, 語 or an emoji.
/// </summary>
internal sealed class Keymap
{
    private const string Keycodes = "evdev+aliases(qwerty)", Symbols = "pc+us+inet(evdev)";

    /// <summary>The keys that are free, by the number they have for Linux and the name they have in a description like this.</summary>
    private readonly List<(uint Code, string Name)> _spare = [];
    private readonly Dictionary<Rune, uint> _extra = [];
    private readonly Queue<Rune> _oldest = new();

    /// <summary>How many letters can be on it at once besides those of an American keyboard.</summary>
    public int Room => _spare.Count;
    public string Text { get; private set; }

    public Keymap()
    {
        var context = xkb_context_new(0);
        try
        {
            var plain = Compile(context, []);
            try
            {
                Text = Read(plain);
                // Those above 255 can't be used by apps that run through XWayland.
                for (var code = Math.Max(9, xkb_keymap_min_keycode(plain)); code <= Math.Min(255, xkb_keymap_max_keycode(plain)); code++)
                    if (Marshal.PtrToStringUTF8(xkb_keymap_key_get_name(plain, code)) is { Length: > 0 } name && xkb_keymap_num_layouts_for_key(plain, code) == 0) _spare.Add((code - 8, name));
            }
            finally { xkb_keymap_unref(plain); }
        }
        finally { xkb_context_unref(context); }
    }

    /// <summary>The key that types a letter that isn't on an American keyboard, if it's there now.</summary>
    public uint? Find(Rune letter) => _extra.TryGetValue(letter, out var code) ? code : null;

    /// <summary>Makes sure all of these are on it. There can't be more of them than there's <see cref="Room"/>.</summary>
    /// <returns>Whether the compositor has to be given it again.</returns>
    public bool Add(IReadOnlyCollection<Rune> letters)
    {
        var missing = letters.Where(letter => !_extra.ContainsKey(letter)).ToList();
        if (missing.Count == 0) return false;
        foreach (var letter in missing)
        {
            while (_extra.Count >= _spare.Count)
            {
                var old = _oldest.Dequeue();
                if (letters.Contains(old)) _oldest.Enqueue(old);
                else _extra.Remove(old);
            }
            _extra[letter] = _spare.First(key => !_extra.ContainsValue(key.Code)).Code;
            _oldest.Enqueue(letter);
        }
        var context = xkb_context_new(0);
        try
        {
            var keymap = Compile(context, _extra.Select(e => (_spare.First(key => key.Code == e.Value).Name, e.Key)));
            Text = Read(keymap);
            xkb_keymap_unref(keymap);
        }
        finally { xkb_context_unref(context); }
        return true;
    }

    internal static string Describe(IEnumerable<(string Name, Rune Letter)> extra) =>
        $"xkb_keymap {{ xkb_keycodes {{ include \"{Keycodes}\" }}; xkb_types {{ include \"complete\" }}; xkb_compatibility {{ include \"complete\" }}; xkb_symbols {{ include \"{Symbols}\"\n"
        + string.Concat(extra.Select(e => $"key <{e.Name}> {{ [ U{e.Letter.Value:X4} ] }};\n")) + "}; };";

    private static nint Compile(nint context, IEnumerable<(string, Rune)> extra)
    {
        var keymap = xkb_keymap_new_from_string(context, Describe(extra), 1, 0);
        return keymap != 0 ? keymap : throw new InvalidOperationException("Couldn't set up a keyboard to type with. Is the package xkb-data installed?");
    }

    private static string Read(nint keymap)
    {
        var text = xkb_keymap_get_as_string(keymap, 1);
        try { return Marshal.PtrToStringUTF8(text)!; }
        finally { free(text); }
    }

    private const string Library = "libxkbcommon.so.0";
    [DllImport(Library)] private static extern nint xkb_context_new(int flags);
    [DllImport(Library)] private static extern void xkb_context_unref(nint context);
    [DllImport(Library)] private static extern nint xkb_keymap_new_from_string(nint context, [MarshalAs(UnmanagedType.LPUTF8Str)] string text, int format, int flags);
    [DllImport(Library)] private static extern void xkb_keymap_unref(nint keymap);
    [DllImport(Library)] private static extern nint xkb_keymap_get_as_string(nint keymap, int format);
    [DllImport(Library)] private static extern uint xkb_keymap_min_keycode(nint keymap);
    [DllImport(Library)] private static extern uint xkb_keymap_max_keycode(nint keymap);
    [DllImport(Library)] private static extern nint xkb_keymap_key_get_name(nint keymap, uint code);
    [DllImport(Library)] private static extern uint xkb_keymap_num_layouts_for_key(nint keymap, uint code);
    [DllImport("libc")] private static extern void free(nint memory);
}
