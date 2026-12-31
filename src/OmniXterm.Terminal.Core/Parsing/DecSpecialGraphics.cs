namespace OmniXterm.Terminal.Core.Parsing;

internal static class DecSpecialGraphics
{
    private static readonly int[] s_map =
    [
        0x00A0, // 0x5F '_' -> blank/NBSP
        0x25C6, // 0x60 '`' -> diamond
        0x2592, // 0x61 'a' -> checkerboard
        0x2409, // 0x62 'b' -> HT symbol
        0x240C, // 0x63 'c' -> FF symbol
        0x240D, // 0x64 'd' -> CR symbol
        0x240A, // 0x65 'e' -> LF symbol
        0x00B0, // 0x66 'f' -> degree
        0x00B1, // 0x67 'g' -> plus/minus
        0x2424, // 0x68 'h' -> NL symbol
        0x240B, // 0x69 'i' -> VT symbol
        0x2518, // 0x6A 'j' -> lower-right corner
        0x2510, // 0x6B 'k' -> upper-right corner
        0x250C, // 0x6C 'l' -> upper-left corner
        0x2514, // 0x6D 'm' -> lower-left corner
        0x253C, // 0x6E 'n' -> crossing lines
        0x23BA, // 0x6F 'o' -> horizontal line scan 1
        0x23BB, // 0x70 'p' -> horizontal line scan 3
        0x2500, // 0x71 'q' -> horizontal line scan 5
        0x23BC, // 0x72 'r' -> horizontal line scan 7
        0x23BD, // 0x73 's' -> horizontal line scan 9
        0x251C, // 0x74 't' -> left tee
        0x2524, // 0x75 'u' -> right tee
        0x2534, // 0x76 'v' -> bottom tee
        0x252C, // 0x77 'w' -> top tee
        0x2502, // 0x78 'x' -> vertical bar
        0x2264, // 0x79 'y' -> less-than-or-equal
        0x2265, // 0x7A 'z' -> greater-than-or-equal
        0x03C0, // 0x7B '{' -> pi
        0x2260, // 0x7C '|' -> not-equal
        0x00A3, // 0x7D '}' -> pound sterling
        0x00B7, // 0x7E '~' -> middle dot
    ];

    public static int Translate(byte asciiByte)
    {
        int offset = asciiByte - 0x5F;
        if ((uint)offset < (uint)s_map.Length)
        {
            return s_map[offset];
        }

        return asciiByte;
    }
}
