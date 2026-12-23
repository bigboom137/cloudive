namespace Cloudive.Native;

internal static partial class KeyNames
{
    /// <summary>The Windows code of the key that types a character on a US keyboard, with 0x100 added if it needs Shift, or -1.</summary>
    private static short ScanKey(char c) => c switch
    {
        >= 'a' and <= 'z' => (short)(c - 'a' + 'A'),
        >= '0' and <= '9' => (short)c,
        '=' => 0xBB, '+' => 0x1BB, '-' => 0xBD, ',' => 0xBC, '.' => 0xBE, '/' => 0xBF,
        '\\' => 0xDC, ';' => 0xBA, '\'' => 0xDE, '`' => 0xC0, '[' => 0xDB, ']' => 0xDD,
        _ => -1,
    };
}
