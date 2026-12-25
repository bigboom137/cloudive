namespace Cloudive.Native;

internal static partial class KeyNames
{
    /// <summary>The key that types a character in the current layout, with 0x100 added if it needs Shift, 0x200 for Ctrl and 0x400 for Alt, or -1.</summary>
    private static short ScanKey(char c) => Win32.VkKeyScanW(c);
}
