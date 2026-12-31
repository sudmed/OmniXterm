using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Terminal.Core.Buffer;

internal sealed class ScreenRow
{
    public ScreenRow(int columns)
    {
        Cells = new TerminalCell[columns];
        Clear(TerminalCell.Empty);
    }

    public TerminalCell[] Cells { get; }

    public bool IsWrapped { get; set; }

    public void Clear(TerminalCell fill)
    {
        Array.Fill(Cells, fill);
        IsWrapped = false;
    }

    public void ClearRange(int startColumn, int count, TerminalCell fill)
    {
        int clampedStart = Math.Clamp(startColumn, 0, Cells.Length);
        int clampedCount = Math.Clamp(count, 0, Cells.Length - clampedStart);
        if (clampedCount <= 0)
        {
            return;
        }

        Cells.AsSpan(clampedStart, clampedCount).Fill(fill);
    }
}

internal readonly record struct SavedCursorSnapshot(
    int CursorX,
    int CursorY,
    TerminalCellStyle Style,
    bool OriginMode,
    bool AutoWrap,
    bool PendingWrap);

internal sealed class ScreenGrid
{
    private ScreenRow[] _rows;
    private bool[] _dirtyRows;
    private bool[] _tabStops;

    public ScreenGrid(int columns, int rows)
    {
        Columns = columns;
        Rows = rows;
        ScrollTop = 0;
        ScrollBottom = rows - 1;
        _rows = CreateEmptyRows(columns, rows);
        _dirtyRows = new bool[rows];
        Array.Fill(_dirtyRows, true);
        _tabStops = CreateDefaultTabStops(columns);
    }

    public int Columns { get; private set; }

    public int Rows { get; private set; }

    public int CursorX { get; set; }

    public int CursorY { get; set; }

    public bool PendingWrap { get; set; }

    public int ScrollTop { get; set; }

    public int ScrollBottom { get; set; }

    public SavedCursorSnapshot? SavedCursor { get; set; }

    public ScreenRow GetRow(int row) => _rows[row];

    public bool IsRowDirty(int row) => _dirtyRows[row];

    public void MarkRowDirty(int row)
    {
        if ((uint)row < (uint)_dirtyRows.Length)
        {
            _dirtyRows[row] = true;
        }
    }

    public void MarkAllDirty() => Array.Fill(_dirtyRows, true);

    public void ClearDirtyFlags() => Array.Clear(_dirtyRows);

    public void MarkRangeDirty(int startRow, int endRowInclusive)
    {
        int from = Math.Max(0, startRow);
        int to = Math.Min(Rows - 1, endRowInclusive);
        for (int r = from; r <= to; r++)
        {
            _dirtyRows[r] = true;
        }
    }

    public void SetTabStop(int column)
    {
        if ((uint)column < (uint)_tabStops.Length)
        {
            _tabStops[column] = true;
        }
    }

    public int FindNextTabStop(int currentColumn)
    {
        for (int col = currentColumn + 1; col < Columns; col++)
        {
            if (_tabStops[col])
            {
                return col;
            }
        }

        return Columns - 1;
    }

    public void ResetTabStops() => _tabStops = CreateDefaultTabStops(Columns);

    public void ClearAll(TerminalCell fill)
    {
        for (int r = 0; r < Rows; r++)
        {
            _rows[r].Clear(fill);
        }

        MarkAllDirty();
    }

    public void ClearSplitWideCell(int row, int column, TerminalCell fill)
    {
        TerminalCell[] cells = _rows[row].Cells;
        if ((uint)column >= (uint)cells.Length)
        {
            return;
        }

        TerminalCell current = cells[column];
        if ((current.Attributes & CellAttributes.WideContinuation) != 0 && column > 0)
        {
            cells[column - 1] = fill;
            cells[column] = fill;
        }
        else if (current.Width == 2 && column + 1 < cells.Length)
        {
            cells[column] = fill;
            cells[column + 1] = fill;
        }
    }

    public void ScrollRegionUp(
        int top,
        int bottom,
        int lines,
        TerminalCell fill,
        Action<ScreenRow>? onEvictedRow = null)
    {
        int height = bottom - top + 1;
        if (height <= 0 || lines <= 0)
        {
            return;
        }

        int count = Math.Min(lines, height);
        var recycled = new ScreenRow[count];

        for (int i = 0; i < count; i++)
        {
            ScreenRow evicted = _rows[top + i];
            onEvictedRow?.Invoke(evicted);
            evicted.Clear(fill);
            recycled[i] = evicted;
        }

        for (int r = top; r <= bottom - count; r++)
        {
            _rows[r] = _rows[r + count];
        }

        for (int i = 0; i < count; i++)
        {
            _rows[bottom - count + 1 + i] = recycled[i];
        }

        MarkRangeDirty(top, bottom);
    }

    public void ScrollRegionDown(int top, int bottom, int lines, TerminalCell fill)
    {
        int height = bottom - top + 1;
        if (height <= 0 || lines <= 0)
        {
            return;
        }

        int count = Math.Min(lines, height);
        var recycled = new ScreenRow[count];

        for (int i = 0; i < count; i++)
        {
            ScreenRow evicted = _rows[bottom - count + 1 + i];
            evicted.Clear(fill);
            recycled[i] = evicted;
        }

        for (int r = bottom; r >= top + count; r--)
        {
            _rows[r] = _rows[r - count];
        }

        for (int i = 0; i < count; i++)
        {
            _rows[top + i] = recycled[i];
        }

        MarkRangeDirty(top, bottom);
    }

    public void ReplaceGrid(ScreenRow[] newRows, int newColumns, int newCursorX, int newCursorY)
    {
        _rows = newRows;
        Columns = newColumns;
        Rows = newRows.Length;
        CursorX = Math.Clamp(newCursorX, 0, Columns - 1);
        CursorY = Math.Clamp(newCursorY, 0, Rows - 1);
        PendingWrap = false;
        ScrollTop = 0;
        ScrollBottom = Rows - 1;
        _dirtyRows = new bool[Rows];
        Array.Fill(_dirtyRows, true);
        _tabStops = CreateDefaultTabStops(Columns);
    }

    internal static ScreenRow[] CreateEmptyRows(int columns, int rows)
    {
        var result = new ScreenRow[rows];
        for (int r = 0; r < rows; r++)
        {
            result[r] = new ScreenRow(columns);
        }

        return result;
    }

    private static bool[] CreateDefaultTabStops(int columns)
    {
        var stops = new bool[columns];
        for (int col = 8; col < columns; col += 8)
        {
            stops[col] = true;
        }

        return stops;
    }
}
