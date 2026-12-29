using System.Drawing;
using System.Text;
using Cloudive.Native;

namespace Cloudive.Tests;

public class KeyboardTests
{
    /// <summary>The keys of an American keyboard that type something, by the numbers in linux/input-event-codes.h, with what each types alone and with Shift.</summary>
    private static readonly (uint Code, string Types)[] American =
    [
        (2, "1!"), (3, "2@"), (4, "3#"), (5, "4$"), (6, "5%"), (7, "6^"), (8, "7&"), (9, "8*"), (10, "9("), (11, "0)"), (12, "-_"), (13, "=+"),
        (16, "qQ"), (17, "wW"), (18, "eE"), (19, "rR"), (20, "tT"), (21, "yY"), (22, "uU"), (23, "iI"), (24, "oO"), (25, "pP"), (26, "[{"), (27, "]}"),
        (30, "aA"), (31, "sS"), (32, "dD"), (33, "fF"), (34, "gG"), (35, "hH"), (36, "jJ"), (37, "kK"), (38, "lL"), (39, ";:"), (40, "'\""), (41, "`~"), (43, "\\|"),
        (44, "zZ"), (45, "xX"), (46, "cC"), (47, "vV"), (48, "bB"), (49, "nN"), (50, "mM"), (51, ",<"), (52, ".>"), (53, "/?"), (57, " "),
    ];

    [Fact]
    public void Every_letter_on_the_keyboard_is_typed_with_its_own_key()
    {
        for (var c = ' '; c <= '~'; c++)
        {
            var (code, types) = American.Single(key => key.Types.Contains(c));
            var found = KeyNames.KeyFor(c);
            Assert.True(found != -1, $"There's no key for {c}.");
            Assert.Equal((c, code), (c, LinuxKeys.Code((ushort)(found & 0xFF))));
            Assert.Equal((c, types.IndexOf(c) == 1), (c, (found & 0x100) != 0));
            // AltGr isn't needed for any of them.
            Assert.Equal(0, found & 0x600);
        }
    }

    [Theory]
    [InlineData('\0')]
    [InlineData('\n')]
    [InlineData('\x7F')]
    [InlineData('é')]
    [InlineData('ß')]
    [InlineData('£')]
    [InlineData('\u00A0')]
    [InlineData('’')]
    public void Other_letters_have_no_key(char c) => Assert.Equal(-1, KeyNames.KeyFor(c));

    [Theory]
    [InlineData("Escape", 1, "Escape")]
    [InlineData("BackSpace", 14, "BackSpace")]
    [InlineData("Tab", 15, "Tab")]
    [InlineData("Return", 28, "Return")]
    [InlineData("ctrl", 29, "Control_L")]
    [InlineData("Control_R", 97, "Control_R")]
    [InlineData("shift", 42, "Shift_L")]
    [InlineData("Shift_R", 54, "Shift_R")]
    [InlineData("alt", 56, "Alt_L")]
    [InlineData("Alt_R", 100, "Alt_R")]
    [InlineData("super", 125, "Super_L")]
    [InlineData("space", 57, "space")]
    [InlineData("CapsLock", 58, "Caps_Lock")]
    [InlineData("NumLock", 69, "Num_Lock")]
    [InlineData("F1", 59, "F1")]
    [InlineData("F10", 68, "F10")]
    [InlineData("F11", 87, "F11")]
    [InlineData("F12", 88, "F12")]
    [InlineData("Print", 99, "Print")]
    [InlineData("Home", 102, "Home")]
    [InlineData("Up", 103, "Up")]
    [InlineData("Page_Up", 104, "Prior")]
    [InlineData("Left", 105, "Left")]
    [InlineData("Right", 106, "Right")]
    [InlineData("End", 107, "End")]
    [InlineData("Down", 108, "Down")]
    [InlineData("Page_Down", 109, "Next")]
    [InlineData("Insert", 110, "Insert")]
    [InlineData("Delete", 111, "Delete")]
    [InlineData("Pause", 119, "Pause")]
    [InlineData("contextmenu", 127, "Menu")]
    [InlineData("volumemute", 113, "XF86AudioMute")]
    [InlineData("volumedown", 114, "XF86AudioLowerVolume")]
    [InlineData("volumeup", 115, "XF86AudioRaiseVolume")]
    [InlineData("playpause", 164, "XF86AudioPlay")]
    [InlineData("minus", 12, "minus")]
    [InlineData("a", 30, "a")]
    [InlineData("7", 8, "7")]
    public void Knows_what_linux_calls_a_key(string name, uint code, string called)
    {
        var key = Assert.Single(KeyNames.ParseChord(name));
        Assert.Equal((code, called), (LinuxKeys.Code(key), LinuxKeys.Name(key)));
    }

    /// <summary>In X's keymaps, which Hyprland goes by, these keys were given to other things long ago.</summary>
    [Theory]
    [InlineData("F13", 183, "XF86Tools")]
    [InlineData("F14", 184, "XF86Launch5")]
    [InlineData("F18", 188, "XF86Launch9")]
    public void Function_keys_after_12_go_by_other_names(string name, uint code, string called)
    {
        var key = Assert.Single(KeyNames.ParseChord(name));
        Assert.Equal(code, LinuxKeys.Code(key));
        Assert.Equal(called, LinuxKeys.Name(key));
    }

    [Fact]
    public void Two_keys_are_never_the_same_one()
    {
        var known = Enumerable.Range(1, 255).Where(key => LinuxKeys.Name((ushort)key) is not null).ToList();
        Assert.Equal(known.Count, known.Select(key => LinuxKeys.Code((ushort)key)).Distinct().Count());
        Assert.Equal(known.Count, known.Select(key => LinuxKeys.Name((ushort)key)).Distinct().Count());
    }

    [Theory]
    [InlineData("ctrl+c")]
    [InlineData("ctrl+shift+Tab")]
    [InlineData("alt+F4")]
    [InlineData("super+shift+s")]
    [InlineData("ctrl++")]
    [InlineData("ctrl+@")]
    [InlineData("shift+?")]
    [InlineData("ctrl+[")]
    public void Every_key_the_AI_can_name_can_be_pressed(string chord) => Assert.All(KeyNames.ParseChord(chord), key => Assert.InRange(LinuxKeys.Code(key), 1u, 255u));

    [Fact]
    public void A_symbol_brings_the_shift_it_needs()
    {
        Assert.Equal([0x11, 0x10, 0x32], KeyNames.ParseChord("ctrl+@"));
        Assert.Equal([0x10, 0xBF], KeyNames.ParseChord("shift+?"));
        Assert.Equal([0x11, 0xDB], KeyNames.ParseChord("ctrl+["));
    }

    [Fact]
    public void A_key_that_isnt_there_says_so()
    {
        Assert.Throws<ArgumentException>(() => LinuxKeys.Code(0xE8));
        Assert.Null(LinuxKeys.Name(0xE8));
    }

    [Fact]
    public void Knows_what_is_held_down_by_the_bits_wayland_has_for_it()
    {
        // The order X has always had them in: Shift, Lock, Control, Mod1 to Mod5.
        Assert.Equal((1u << 0, 1u << 2, 1u << 3, 1u << 6), (LinuxKeys.Shift, LinuxKeys.Control, LinuxKeys.Alt, LinuxKeys.Super));
        Assert.Equal([LinuxKeys.Control, LinuxKeys.Shift, LinuxKeys.Alt, LinuxKeys.Super, 0u], KeyNames.ParseChord("Control_R+Shift_R+Alt_R+super+a").Select(LinuxKeys.Modifier));
    }

    // ----- the mouse

    [Theory]
    [InlineData(0, 0, 1920, 1080)]
    [InlineData(-2560, -300, 6400, 1740)]
    [InlineData(100, 0, 1707, 961)]
    public void The_mouse_lands_on_the_exact_pixel(int left, int top, int width, int height)
    {
        var desktop = new Rectangle(left, top, width, height);
        void Check(Px p)
        {
            var (x, y, wide, tall) = InputSender.ToPart(p, desktop);
            // What compositors make of it, which count in fractions of a pixel, some with less precision than others.
            Assert.Equal(p, new Px((int)Math.Floor(left + (double)x / wide * width), (int)Math.Floor(top + (double)y / tall * height)));
            Assert.Equal(p, new Px((int)MathF.Floor(left + (float)x / wide * width), (int)MathF.Floor(top + (float)y / tall * height)));
        }
        for (var x = left; x < left + width; x++) Check(new Px(x, top + height - 1));
        for (var y = top; y < top + height; y++) Check(new Px(left, y));
    }

    [Fact]
    public void The_mouse_stays_on_the_desktop()
    {
        var desktop = new Rectangle(-10, 0, 100, 50);
        Assert.Equal((0u, 0u, 200u, 100u), InputSender.ToPart(new Px(-500, -500), desktop));
        Assert.Equal((200u, 100u, 200u, 100u), InputSender.ToPart(new Px(500, 500), desktop));
    }

    // ----- typing

    private static int Extra(string part) => part.EnumerateRunes().Where(letter => !letter.IsAscii).Distinct().Count();

    [Theory]
    [InlineData("Hello, world!\n\tBye.", 3)]
    [InlineData("naïve café, über", 3)]
    [InlineData("日本語を入力する。", 2)]
    [InlineData("👩‍👩‍👧 😀😀😀 🇵🇹", 2)]
    [InlineData("ééééééé", 1)]
    [InlineData("éèéèéè", 1)]
    public void Text_is_cut_so_that_every_letter_has_a_key(string text, int room)
    {
        var parts = InputSender.Parts(text, room).ToList();
        Assert.Equal(text, string.Concat(parts));
        Assert.All(parts, part => Assert.InRange(Extra(part), 0, room));
        Assert.All(parts, Assert.NotEmpty);
        // No more pieces than it takes, because each means another keyboard.
        for (var i = 1; i < parts.Count; i++) Assert.True(Extra(parts[i - 1] + parts[i].EnumerateRunes().First()) > room);
    }

    [Fact]
    public void Nothing_to_type_is_no_pieces()
    {
        Assert.Empty(InputSender.Parts("", 5));
        Assert.Equal(new string('a', 5000), Assert.Single(InputSender.Parts(new string('a', 5000), 1)));
    }

    // ----- the keyboard the compositor is given

    [Fact]
    public void Describes_a_keyboard_with_letters_it_doesnt_have()
    {
        var text = Keymap.Describe([("I120", new Rune('é')), ("I123", new Rune(0x1F600))]);
        Assert.Contains("key <I120> { [ U00E9 ] };", text);
        Assert.Contains("key <I123> { [ U1F600 ] };", text);
        Assert.Equal(text.Count(c => c == '{'), text.Count(c => c == '}'));
    }

    [LinuxFact]
    public void Letters_that_are_needed_get_a_key_and_old_ones_make_way()
    {
        var keymap = new Keymap();
        Assert.InRange(keymap.Room, 10, 255);
        Assert.Contains("xkb_keymap", keymap.Text);
        Assert.False(keymap.Add([]));
        Assert.Null(keymap.Find(new Rune('é')));

        Assert.True(keymap.Add([new Rune('é'), new Rune(0x1F600)]));
        var first = keymap.Find(new Rune('é'))!.Value;
        Assert.NotEqual(first, keymap.Find(new Rune(0x1F600)));
        // A key that types something already would no longer do that.
        Assert.DoesNotContain(American, key => key.Code == first);
        Assert.Matches("eacute|U00E9|0xe9", keymap.Text);
        Assert.Matches("U0*1F600|0x0*101f600", keymap.Text);
        Assert.False(keymap.Add([new Rune('é')]));

        // As many as fit, of which one was there already and has to stay.
        var many = Enumerable.Range(0x4E00, keymap.Room - 1).Select(value => new Rune(value)).Append(new Rune('é')).ToList();
        Assert.True(keymap.Add(many));
        Assert.Equal(keymap.Room, many.Select(letter => keymap.Find(letter)!.Value).Distinct().Count());
        Assert.Null(keymap.Find(new Rune(0x1F600)));
        Assert.Equal(first, keymap.Find(new Rune('é')));
    }
}
