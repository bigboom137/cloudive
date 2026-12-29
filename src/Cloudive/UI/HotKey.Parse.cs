using Cloudive.Native;

namespace Cloudive.UI;

internal sealed partial class HotKey
{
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
}
