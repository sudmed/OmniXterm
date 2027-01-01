namespace OmniXterm.Contracts.Terminal;

[Flags]
public enum TerminalModeFlags : uint
{
    None = 0,
    AutoWrap = 1 << 0,
    CursorVisible = 1 << 1,
    ApplicationCursorKeys = 1 << 2,
    AlternateScreen = 1 << 3,
    BracketedPaste = 1 << 4,
    MouseX10 = 1 << 5,
    MouseNormal = 1 << 6,
    MouseButtonEvent = 1 << 7,
    MouseAnyEvent = 1 << 8,
    MouseSgrExtended = 1 << 9,
    OriginMode = 1 << 10,
    InsertMode = 1 << 11,
    LineFeedNewLine = 1 << 12,
    FocusReporting = 1 << 13,
    SynchronizedOutput = 1 << 14,
}

public enum CursorStyle
{
    Default = 0,
    BlinkingBlock = 1,
    SteadyBlock = 2,
    BlinkingUnderline = 3,
    SteadyUnderline = 4,
    BlinkingBar = 5,
    SteadyBar = 6,
}

public enum EraseMode
{
    ToEnd = 0,
    ToBeginning = 1,
    Entire = 2,
    EntireAndScrollback = 3,
}

public sealed record TerminalHyperlink(string? Id, string Uri);
