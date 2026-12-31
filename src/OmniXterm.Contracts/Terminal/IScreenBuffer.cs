namespace OmniXterm.Contracts.Terminal;

public interface IScreenBuffer : IDisposable
{
    int Columns { get; }

    int Rows { get; }

    int CursorX { get; }

    int CursorY { get; }

    bool CursorVisible { get; }

    CursorStyle CursorStyle { get; }

    bool IsAltScreen { get; }

    TerminalModeFlags ActiveModes { get; }

    long TotalLines { get; }

    long ScrollbackLines { get; }

    long Version { get; }

    void Resize(int columns, int rows);

    ReadOnlySpan<TerminalCell> GetLineSpan(long absoluteLine);

    ReadOnlySpan<TerminalCell> GetViewportRowSpan(int viewportRow);

    int CopyLine(long absoluteLine, Span<TerminalCell> destination);

    bool IsRowDirty(int viewportRow);

    void ClearDirtyFlags();

    string ExtractText(TerminalSelection selection);

    IReadOnlyList<SearchMatch> Search(
        string query,
        bool isRegex,
        bool caseSensitive,
        int maxMatches = 10_000);

    IReadOnlyList<SearchMatch> Search(TerminalSearchOptions options);
}
