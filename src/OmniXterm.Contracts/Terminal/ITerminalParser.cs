namespace OmniXterm.Contracts.Terminal;

public interface ITerminalParser
{
    TerminalModeFlags ActiveModes { get; }

    TerminalCellStyle CurrentStyle { get; }

    void Feed(ReadOnlySpan<byte> utf8Bytes);

    void Reset();

    event Action<string>? TitleChanged;

    event Action<string>? WorkingDirectoryChanged;

    event Action<string>? ClipboardWriteRequested;

    event Action<TerminalHyperlink?>? HyperlinkChanged;

    event Action<TerminalModeFlags, bool>? ModeChanged;

    event Action<ReadOnlyMemory<byte>>? ResponseGenerated;

    event Action? BellRang;
}

public interface ITerminalCommandSink
{
    void PutRune(int rune, byte width);

    void ExecuteControl(byte controlByte);

    void SetStyle(in TerminalCellStyle style);

    void MoveCursorRelative(int deltaColumns, int deltaRows);

    void SetCursorPosition(int column, int row);

    void SaveCursor();

    void RestoreCursor();

    void SetCursorStyle(CursorStyle style);

    void EraseDisplay(EraseMode mode);

    void EraseLine(EraseMode mode);

    void EraseCharacters(int count);

    void InsertLines(int count);

    void DeleteLines(int count);

    void InsertCharacters(int count);

    void DeleteCharacters(int count);

    void ScrollUp(int lines);

    void ScrollDown(int lines);

    void SetScrollRegion(int topRow, int bottomRow);

    void SetMode(TerminalModeFlags mode, bool enabled);

    void SetHyperlink(TerminalHyperlink? hyperlink);

    void Reset();
}
