using System.Runtime.InteropServices;

namespace OmniXterm.Contracts.Terminal;

[Flags]
public enum CellAttributes : ushort
{
    None = 0,
    Bold = 1 << 0,
    Dim = 1 << 1,
    Italic = 1 << 2,
    Underline = 1 << 3,
    Blink = 1 << 4,
    Inverse = 1 << 5,
    Hidden = 1 << 6,
    Strikethrough = 1 << 7,
    Hyperlink = 1 << 8,
    DoubleUnderline = 1 << 9,
    WideContinuation = 1 << 10,
}

public readonly record struct TerminalColor(byte R, byte G, byte B, byte A = 255)
{
    public static TerminalColor Default => new(0, 0, 0, 0);

    public bool IsDefault => A == 0;

    public uint ToRgba() => ((uint)R << 24) | ((uint)G << 16) | ((uint)B << 8) | A;

    public static TerminalColor FromRgba(uint rgba) => new(
        (byte)(rgba >> 24),
        (byte)(rgba >> 16),
        (byte)(rgba >> 8),
        (byte)rgba);
}

public readonly record struct TerminalCellStyle(
    uint ForegroundRgba,
    uint BackgroundRgba,
    CellAttributes Attributes)
{
    public static TerminalCellStyle Default => new(0u, 0u, CellAttributes.None);
}

[StructLayout(LayoutKind.Sequential)]
public readonly record struct TerminalCell(
    int Rune,
    uint ForegroundRgba,
    uint BackgroundRgba,
    CellAttributes Attributes,
    byte Width)
{
    public static TerminalCell Empty => new(' ', 0u, 0u, CellAttributes.None, 1);

    public bool IsEmpty =>
        Rune is 0 or ' ' &&
        ForegroundRgba == 0u &&
        BackgroundRgba == 0u &&
        Attributes == CellAttributes.None &&
        Width <= 1;
}
