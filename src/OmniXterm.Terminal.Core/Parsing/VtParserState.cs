using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Terminal.Core.Parsing;

public interface ITerminalAsciiRunSink : ITerminalCommandSink
{
    void PutAsciiRun(ReadOnlySpan<byte> asciiBytes);
}

public enum VtParserState : byte
{
    Ground = 0,
    Escape = 1,
    EscapeIntermediate = 2,
    CsiEntry = 3,
    CsiParam = 4,
    CsiIntermediate = 5,
    CsiIgnore = 6,
    DcsEntry = 7,
    DcsParam = 8,
    DcsIntermediate = 9,
    DcsPassthrough = 10,
    DcsIgnore = 11,
    OscString = 12,
    SosPmApcString = 13,
}

internal enum VtAction : byte
{
    None = 0,
    Print = 1,
    Execute = 2,
    Collect = 3,
    Param = 4,
    EscDispatch = 5,
    CsiDispatch = 6,
    Put = 7,
    OscPut = 8,
    OscEnd = 9,
    OscCancel = 10,
}

internal enum CharsetDesignation : byte
{
    Ascii = 0,
    DecSpecialGraphics = 1,
}

public static class VtControlBytes
{
    public const byte Bel = 0x07;
    public const byte Bs = 0x08;
    public const byte Ht = 0x09;
    public const byte Lf = 0x0A;
    public const byte Vt = 0x0B;
    public const byte Ff = 0x0C;
    public const byte Cr = 0x0D;
    public const byte So = 0x0E;
    public const byte Si = 0x0F;
    public const byte Can = 0x18;
    public const byte Sub = 0x1A;
    public const byte Esc = 0x1B;
    public const byte Ind = 0x84;
    public const byte Nel = 0x85;
    public const byte Hts = 0x88;
    public const byte Ri = 0x8D;
    public const byte St = 0x9C;
}
