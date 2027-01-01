using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Parsing;
using OmniXterm.Terminal.Core.Scrollback;
using OmniXterm.Terminal.Core.Search;

namespace OmniXterm.Terminal.Core.Buffer;

public sealed partial class TerminalScreenBuffer : IScreenBuffer, ITerminalAsciiRunSink, ISemanticPromptSink
{
    private const TerminalModeFlags DefaultModes = TerminalModeFlags.AutoWrap | TerminalModeFlags.CursorVisible;

    private readonly ScreenGrid _primaryGrid;
    private readonly ScreenGrid _altGrid;
    private readonly ScrollbackStore _scrollback;
    private readonly TerminalSearchEngine _searchEngine;
    private readonly SemanticCommandTracker _semanticCommands = new();

    private TerminalModeFlags _activeModes = DefaultModes;
    private TerminalCellStyle _currentStyle = TerminalCellStyle.Default;
    private TerminalHyperlink? _currentHyperlink;
    private CursorStyle _cursorStyle = CursorStyle.Default;
    private long _version;
    private bool _disposed;

    public TerminalScreenBuffer(
        int columns = 80,
        int rows = 24,
        ScrollbackOptions? scrollbackOptions = null,
        string? spillDirectory = null,
        TerminalSearchEngine? searchEngine = null,
        IUserOnlyPathAclProtector? aclProtector = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);

        _primaryGrid = new ScreenGrid(columns, rows);
        _altGrid = new ScreenGrid(columns, rows);
        _scrollback = new ScrollbackStore(scrollbackOptions, spillDirectory, aclProtector);
        _searchEngine = searchEngine ?? new TerminalSearchEngine();
    }

    public int Columns => ActiveGrid.Columns;

    public int Rows => ActiveGrid.Rows;

    public int CursorX => ActiveGrid.CursorX;

    public int CursorY => ActiveGrid.CursorY;

    public bool CursorVisible => HasMode(TerminalModeFlags.CursorVisible);

    public CursorStyle CursorStyle => _cursorStyle;

    public bool IsAltScreen => HasMode(TerminalModeFlags.AlternateScreen);

    public bool IsSynchronizedOutput => HasMode(TerminalModeFlags.SynchronizedOutput);

    public TerminalModeFlags ActiveModes => _activeModes;

    public TerminalCellStyle CurrentStyle => _currentStyle;

    public TerminalHyperlink? CurrentHyperlink => _currentHyperlink;

    public string CurrentTitle { get; private set; } = string.Empty;

    public int ScrollTop => ActiveGrid.ScrollTop;

    public int ScrollBottom => ActiveGrid.ScrollBottom;

    public long ScrollbackLines => IsAltScreen ? 0L : _scrollback.Count;

    public long TotalLines => ScrollbackLines + Rows;

    public long Version => _version;

    public int HotScrollbackLines => _scrollback.HotLineCount;

    public int SpilledBlockCount => _scrollback.SpilledBlockCount;

    public string? SpillFilePath => _scrollback.SpillFilePath;

    public IReadOnlyList<SemanticCommandRecord> SemanticCommands
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _semanticCommands.GetSnapshot(_scrollback.TotalEvictedLines, TotalLines);
        }
    }

    private ScreenGrid ActiveGrid => IsAltScreen ? _altGrid : _primaryGrid;

    public void Resize(int columns, int rows)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);

        if (columns == _primaryGrid.Columns && rows == _primaryGrid.Rows)
        {
            return;
        }

        ScreenBufferResize.ResizePrimary(_primaryGrid, _scrollback, columns, rows);
        ScreenBufferResize.ResizeAlternate(_altGrid, columns, rows);
        _version++;
    }

    public ReadOnlySpan<TerminalCell> GetLineSpan(long absoluteLine)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        long total = TotalLines;
        if (absoluteLine < 0 || absoluteLine >= total)
        {
            throw new ArgumentOutOfRangeException(nameof(absoluteLine));
        }

        long scrollbackCount = ScrollbackLines;
        if (absoluteLine < scrollbackCount)
        {
            return _scrollback.GetLineSpan(absoluteLine);
        }

        int viewportRow = (int)(absoluteLine - scrollbackCount);
        return ActiveGrid.GetRow(viewportRow).Cells;
    }

    public ReadOnlySpan<TerminalCell> GetViewportRowSpan(int viewportRow)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (viewportRow < 0 || viewportRow >= Rows)
        {
            throw new ArgumentOutOfRangeException(nameof(viewportRow));
        }

        return ActiveGrid.GetRow(viewportRow).Cells;
    }

    public int CopyLine(long absoluteLine, Span<TerminalCell> destination)
    {
        ReadOnlySpan<TerminalCell> source = GetLineSpan(absoluteLine);
        int count = Math.Min(source.Length, destination.Length);
        source[..count].CopyTo(destination);
        return count;
    }

    public bool IsLineWrapped(long absoluteLine)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        long total = TotalLines;
        if (absoluteLine < 0 || absoluteLine >= total)
        {
            throw new ArgumentOutOfRangeException(nameof(absoluteLine));
        }

        long scrollbackCount = ScrollbackLines;
        if (absoluteLine < scrollbackCount)
        {
            return _scrollback.IsLineWrapped(absoluteLine);
        }

        return ActiveGrid.GetRow((int)(absoluteLine - scrollbackCount)).IsWrapped;
    }

    public bool IsRowDirty(int viewportRow)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (viewportRow < 0 || viewportRow >= Rows)
        {
            throw new ArgumentOutOfRangeException(nameof(viewportRow));
        }

        return ActiveGrid.IsRowDirty(viewportRow);
    }

    public void ClearDirtyFlags()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ActiveGrid.ClearDirtyFlags();
    }

    public string ExtractText(TerminalSelection selection)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return ScreenBufferTextExtractor.Extract(this, selection);
    }

    public IReadOnlyList<SearchMatch> Search(
        string query,
        bool isRegex,
        bool caseSensitive,
        int maxMatches = 10_000)
    {
        return Search(new TerminalSearchOptions(query, isRegex, caseSensitive, WholeWord: false, maxMatches));
    }

    public IReadOnlyList<SearchMatch> Search(TerminalSearchOptions options)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _searchEngine.Search(this, options);
    }

    public void SetTitle(string? title)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CurrentTitle = OscPayloadSanitizer.SanitizeTitle(title);
    }

    public void RecordSemanticMarker(SemanticPromptMarker marker)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsAltScreen)
        {
            return;
        }

        long monotonicLine = _scrollback.TotalEvictedLines + _scrollback.Count + _primaryGrid.CursorY;
        _semanticCommands.Record(marker, monotonicLine, _primaryGrid.CursorX);
    }

    public IReadOnlyList<string> GetLastCommandOutputs(int count = 1)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _semanticCommands.GetLastCommandOutputs(this, _scrollback.TotalEvictedLines, count);
    }

    public void Reset()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _activeModes = DefaultModes;
        _currentStyle = TerminalCellStyle.Default;
        _currentHyperlink = null;
        CurrentTitle = string.Empty;
        _cursorStyle = CursorStyle.Default;

        ResetGrid(_primaryGrid);
        ResetGrid(_altGrid);
        _scrollback.Clear();
        _semanticCommands.Clear();
        _version++;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _scrollback.Dispose();
    }

    private bool HasMode(TerminalModeFlags flag) => (_activeModes & flag) == flag;

    private CellAttributes GetEffectiveAttributes() =>
        _currentHyperlink is not null
            ? _currentStyle.Attributes | CellAttributes.Hyperlink
            : _currentStyle.Attributes;

    private TerminalCell CreateBlankCell() =>
        _currentStyle.BackgroundRgba == 0u
            ? TerminalCell.Empty
            : new TerminalCell(' ', 0u, _currentStyle.BackgroundRgba, CellAttributes.None, 1);

    private void ScrollGridUp(ScreenGrid grid, int lines)
    {
        bool captureScrollback = !IsAltScreen && grid.ScrollTop == 0 && grid.ScrollBottom == grid.Rows - 1;
        grid.ScrollRegionUp(
            grid.ScrollTop,
            grid.ScrollBottom,
            lines,
            CreateBlankCell(),
            captureScrollback ? row => _scrollback.Push(row.Cells, row.IsWrapped) : null);
    }

    private static void ResetGrid(ScreenGrid grid)
    {
        grid.ClearAll(TerminalCell.Empty);
        grid.CursorX = 0;
        grid.CursorY = 0;
        grid.PendingWrap = false;
        grid.ScrollTop = 0;
        grid.ScrollBottom = grid.Rows - 1;
        grid.SavedCursor = null;
        grid.ResetTabStops();
    }
}
