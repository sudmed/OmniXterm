using System.Globalization;

namespace OmniXterm.Terminal.Core.Parsing;

public static class UnicodeWidth
{
    public static byte GetDisplayWidth(int rune)
    {
        if ((uint)(rune - 0x20) <= (0x7E - 0x20))
        {
            return 1;
        }

        if (rune < 0x20 || (rune >= 0x7F && rune < 0xA0) || rune < 0 || rune > 0x10FFFF)
        {
            return 0;
        }

        if (IsZeroWidth(rune))
        {
            return 0;
        }

        return IsWide(rune) ? (byte)2 : (byte)1;
    }

    private static bool IsZeroWidth(int rune)
    {
        if (rune is 0x00AD or 0x034F or 0x061C or 0xFEFF)
        {
            return true;
        }

        if ((rune >= 0x200B && rune <= 0x200F) ||
            (rune >= 0x202A && rune <= 0x202E) ||
            (rune >= 0x2060 && rune <= 0x206F) ||
            (rune >= 0xFE00 && rune <= 0xFE0F) ||
            (rune >= 0xE0100 && rune <= 0xE01EF))
        {
            return true;
        }

        UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(rune);
        return category is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.EnclosingMark
            or UnicodeCategory.Format;
    }

    private static bool IsWide(int rune)
    {
        if (rune < 0x1100)
        {
            return false;
        }

        return (rune <= 0x115F) ||
            rune is 0x2329 or 0x232A ||
            (rune >= 0x231A && rune <= 0x231B) ||
            (rune >= 0x23E9 && rune <= 0x23F3) ||
            (rune >= 0x25FD && rune <= 0x25FE) ||
            (rune >= 0x2600 && rune <= 0x27BF) ||
            (rune >= 0x2E80 && rune <= 0x303E) ||
            (rune >= 0x3041 && rune <= 0x33FF) ||
            (rune >= 0x3400 && rune <= 0x4DBF) ||
            (rune >= 0x4E00 && rune <= 0xA4CF) ||
            (rune >= 0xA960 && rune <= 0xA97C) ||
            (rune >= 0xAC00 && rune <= 0xD7A3) ||
            (rune >= 0xF900 && rune <= 0xFAFF) ||
            (rune >= 0xFE10 && rune <= 0xFE19) ||
            (rune >= 0xFE30 && rune <= 0xFE6F) ||
            (rune >= 0xFF01 && rune <= 0xFF60) ||
            (rune >= 0xFFE0 && rune <= 0xFFE6) ||
            (rune >= 0x1F300 && rune <= 0x1FAFF) ||
            (rune >= 0x20000 && rune <= 0x3FFFD);
    }
}
