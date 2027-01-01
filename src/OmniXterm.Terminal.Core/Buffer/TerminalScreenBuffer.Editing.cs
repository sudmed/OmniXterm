using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Terminal.Core.Buffer;

public sealed partial class TerminalScreenBuffer
{
    public void SaveCursor()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ScreenGrid grid = ActiveGrid;
        grid.SavedCursor = new SavedCursorSnapshot(
            grid.CursorX,
            grid.CursorY,
            _currentStyle,
            HasMode(TerminalModeFlags.OriginMode),
            HasMode(TerminalModeFlags.AutoWrap),
            grid.PendingWrap);
    }

    public void RestoreCursor()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ScreenGrid grid = ActiveGrid;
        if (grid.SavedCursor is not SavedCursorSnapshot saved)
        {
            return;
        }

        grid.CursorX = Math.Clamp(saved.CursorX, 0, grid.Columns - 1);
        grid.CursorY = Math.Clamp(saved.CursorY, 0, grid.Rows - 1);
        grid.PendingWrap = saved.PendingWrap;
        _currentStyle = saved.Style;

        _activeModes = saved.OriginMode
            ? _activeModes | TerminalModeFlags.OriginMode
            : _activeModes & ~TerminalModeFlags.OriginMode;
        _activeModes = saved.AutoWrap
            ? _activeModes | TerminalModeFlags.AutoWrap
            : _activeModes & ~TerminalModeFlags.AutoWrap;
        _version++;
    }

    public void EraseDisplay(EraseMode mode)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ScreenGrid grid = ActiveGrid;
        TerminalCell fill = CreateBlankCell();

        switch (mode)
        {
            case EraseMode.ToEnd:
                EraseRowRange(grid, grid.CursorY, grid.CursorX, grid.Columns - grid.CursorX, fill);
                grid.GetRow(grid.CursorY).IsWrapped = false;
                for (int r = grid.CursorY + 1; r < grid.Rows; r++)
                {
                    grid.GetRow(r).Clear(fill);
                }

                grid.MarkRangeDirty(grid.CursorY, grid.Rows - 1);
                break;
            case EraseMode.ToBeginning:
                for (int r = 0; r < grid.CursorY; r++)
                {
                    grid.GetRow(r).Clear(fill);
                }

                EraseRowRange(grid, grid.CursorY, 0, grid.CursorX + 1, fill);
                grid.MarkRangeDirty(0, grid.CursorY);
                break;
            case EraseMode.Entire:
                grid.ClearAll(fill);
                break;
            case EraseMode.EntireAndScrollback:
                grid.ClearAll(fill);
                if (!IsAltScreen)
                {
                    _scrollback.Clear();
                    _semanticCommands.Clear();
                }

                break;
        }

        _version++;
    }

    public void EraseLine(EraseMode mode)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ScreenGrid grid = ActiveGrid;
        TerminalCell fill = CreateBlankCell();
        int row = grid.CursorY;

        switch (mode)
        {
            case EraseMode.ToEnd:
                EraseRowRange(grid, row, grid.CursorX, grid.Columns - grid.CursorX, fill);
                grid.GetRow(row).IsWrapped = false;
                break;
            case EraseMode.ToBeginning:
                EraseRowRange(grid, row, 0, grid.CursorX + 1, fill);
                break;
            case EraseMode.Entire:
            case EraseMode.EntireAndScrollback:
                grid.GetRow(row).Clear(fill);
                break;
        }

        grid.MarkRowDirty(row);
        _version++;
    }

    public void EraseCharacters(int count)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ScreenGrid grid = ActiveGrid;
        int n = Math.Max(1, count);
        EraseRowRange(grid, grid.CursorY, grid.CursorX, n, CreateBlankCell());
        grid.MarkRowDirty(grid.CursorY);
        _version++;
    }

    public void InsertLines(int count)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ScreenGrid grid = ActiveGrid;
        if (grid.CursorY < grid.ScrollTop || grid.CursorY > grid.ScrollBottom)
        {
            return;
        }

        grid.PendingWrap = false;
        grid.ScrollRegionDown(grid.CursorY, grid.ScrollBottom, Math.Max(1, count), CreateBlankCell());
        _version++;
    }

    public void DeleteLines(int count)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ScreenGrid grid = ActiveGrid;
        if (grid.CursorY < grid.ScrollTop || grid.CursorY > grid.ScrollBottom)
        {
            return;
        }

        grid.PendingWrap = false;
        grid.ScrollRegionUp(grid.CursorY, grid.ScrollBottom, Math.Max(1, count), CreateBlankCell());
        _version++;
    }

    public void InsertCharacters(int count)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ScreenGrid grid = ActiveGrid;
        grid.PendingWrap = false;
        InsertCharactersOnRow(grid, grid.CursorY, grid.CursorX, Math.Max(1, count));
        grid.MarkRowDirty(grid.CursorY);
        _version++;
    }

    public void DeleteCharacters(int count)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ScreenGrid grid = ActiveGrid;
        grid.PendingWrap = false;
        DeleteCharactersOnRow(grid, grid.CursorY, grid.CursorX, Math.Max(1, count));
        grid.MarkRowDirty(grid.CursorY);
        _version++;
    }

    public void ScrollUp(int lines)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ScrollGridUp(ActiveGrid, Math.Max(1, lines));
        _version++;
    }

    public void ScrollDown(int lines)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ScreenGrid grid = ActiveGrid;
        grid.ScrollRegionDown(grid.ScrollTop, grid.ScrollBottom, Math.Max(1, lines), CreateBlankCell());
        _version++;
    }

    public void SetScrollRegion(int topRow, int bottomRow)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ScreenGrid grid = ActiveGrid;

        int top = topRow < 0 ? 0 : Math.Clamp(topRow, 0, grid.Rows - 1);
        int bottom = bottomRow < 0 ? grid.Rows - 1 : Math.Clamp(bottomRow, 0, grid.Rows - 1);

        if (top < bottom)
        {
            grid.ScrollTop = top;
            grid.ScrollBottom = bottom;
        }
        else if (topRow < 0 && bottomRow < 0)
        {
            grid.ScrollTop = 0;
            grid.ScrollBottom = grid.Rows - 1;
        }

        grid.CursorX = 0;
        grid.CursorY = HasMode(TerminalModeFlags.OriginMode) ? grid.ScrollTop : 0;
        grid.PendingWrap = false;
        _version++;
    }

    private void EraseRowRange(ScreenGrid grid, int row, int startCol, int count, TerminalCell fill)
    {
        int clampedStart = Math.Clamp(startCol, 0, grid.Columns);
        int clampedCount = Math.Clamp(count, 0, grid.Columns - clampedStart);
        if (clampedCount <= 0)
        {
            return;
        }

        grid.ClearSplitWideCell(row, clampedStart, fill);
        grid.ClearSplitWideCell(row, clampedStart + clampedCount - 1, fill);
        grid.GetRow(row).ClearRange(clampedStart, clampedCount, fill);
    }

    private void InsertCharactersOnRow(ScreenGrid grid, int row, int startCol, int count)
    {
        TerminalCell fill = CreateBlankCell();
        TerminalCell[] cells = grid.GetRow(row).Cells;
        int shift = Math.Min(count, grid.Columns - startCol);
        if (shift <= 0)
        {
            return;
        }

        grid.ClearSplitWideCell(row, startCol, fill);
        int moveCount = grid.Columns - startCol - shift;
        if (moveCount > 0)
        {
            Array.Copy(cells, startCol, cells, startCol + shift, moveCount);
        }

        cells.AsSpan(startCol, shift).Fill(fill);
        if (cells[^1].Width == 2)
        {
            cells[^1] = fill;
        }

        grid.GetRow(row).IsWrapped = false;
    }

    private void DeleteCharactersOnRow(ScreenGrid grid, int row, int startCol, int count)
    {
        TerminalCell fill = CreateBlankCell();
        TerminalCell[] cells = grid.GetRow(row).Cells;
        int shift = Math.Min(count, grid.Columns - startCol);
        if (shift <= 0)
        {
            return;
        }

        grid.ClearSplitWideCell(row, startCol, fill);
        if (startCol + shift < grid.Columns)
        {
            grid.ClearSplitWideCell(row, startCol + shift, fill);
        }

        int moveCount = grid.Columns - startCol - shift;
        if (moveCount > 0)
        {
            Array.Copy(cells, startCol + shift, cells, startCol, moveCount);
        }

        cells.AsSpan(grid.Columns - shift, shift).Fill(fill);
        grid.GetRow(row).IsWrapped = false;
    }
}
