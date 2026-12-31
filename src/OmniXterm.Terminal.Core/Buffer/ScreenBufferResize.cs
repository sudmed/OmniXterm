using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Scrollback;

namespace OmniXterm.Terminal.Core.Buffer;

internal static class ScreenBufferResize
{
    public static void ResizeAlternate(ScreenGrid grid, int newColumns, int newRows)
    {
        ScreenRow[] nextRows = ScreenGrid.CreateEmptyRows(newColumns, newRows);
        int copyRows = Math.Min(grid.Rows, newRows);
        int copyCols = Math.Min(grid.Columns, newColumns);

        for (int r = 0; r < copyRows; r++)
        {
            ScreenRow src = grid.GetRow(r);
            ScreenRow dst = nextRows[r];
            src.Cells.AsSpan(0, copyCols).CopyTo(dst.Cells);
            FixTruncatedTrailingWideCell(dst.Cells);
            dst.IsWrapped = false;
        }

        grid.ReplaceGrid(nextRows, newColumns, grid.CursorX, grid.CursorY);
    }

    public static void ResizePrimary(
        ScreenGrid grid,
        ScrollbackStore scrollback,
        int newColumns,
        int newRows)
    {
        if (newColumns == grid.Columns)
        {
            ResizePrimaryHeightOnly(grid, scrollback, newRows);
            return;
        }

        ScreenBufferReflow.ReflowPrimaryWidth(grid, scrollback, newColumns, newRows);
    }

    internal static int FindLastNonEmptyRow(ScreenGrid grid)
    {
        for (int r = grid.Rows - 1; r >= 0; r--)
        {
            if (ScrollbackLine.GetTrimmedLength(grid.GetRow(r).Cells) > 0)
            {
                return r;
            }
        }

        return 0;
    }

    internal static void FixTruncatedTrailingWideCell(TerminalCell[] cells)
    {
        if (cells.Length > 0 && cells[^1].Width == 2)
        {
            cells[^1] = TerminalCell.Empty;
        }
    }

    private static void ResizePrimaryHeightOnly(
        ScreenGrid grid,
        ScrollbackStore scrollback,
        int newRows)
    {
        int oldRows = grid.Rows;
        int columns = grid.Columns;
        int newCursorY = grid.CursorY;
        ScreenRow[] nextRows = ScreenGrid.CreateEmptyRows(columns, newRows);

        if (newRows < oldRows)
        {
            int contentBottom = Math.Max(grid.CursorY, FindLastNonEmptyRow(grid));
            int linesToScroll = Math.Max(0, contentBottom - (newRows - 1));
            for (int i = 0; i < linesToScroll; i++)
            {
                ScreenRow evicted = grid.GetRow(i);
                scrollback.Push(evicted.Cells, evicted.IsWrapped);
            }

            int keepCount = Math.Min(newRows, oldRows - linesToScroll);
            for (int r = 0; r < keepCount; r++)
            {
                CopyRow(grid.GetRow(linesToScroll + r), nextRows[r]);
            }

            newCursorY = Math.Max(0, grid.CursorY - linesToScroll);
        }
        else
        {
            int extraRows = newRows - oldRows;
            int pulled = PullScrollbackLines(scrollback, nextRows, extraRows, columns);
            for (int r = 0; r < oldRows; r++)
            {
                CopyRow(grid.GetRow(r), nextRows[pulled + r]);
            }

            newCursorY = Math.Min(newRows - 1, grid.CursorY + pulled);
        }

        grid.ReplaceGrid(nextRows, columns, grid.CursorX, newCursorY);
    }

    private static int PullScrollbackLines(
        ScrollbackStore scrollback,
        ScreenRow[] destination,
        int maxCount,
        int columns)
    {
        var popped = new List<ScrollbackLine>(maxCount);
        while (popped.Count < maxCount && scrollback.TryPopLast(out ScrollbackLine line))
        {
            popped.Add(line);
        }

        popped.Reverse();
        for (int i = 0; i < popped.Count; i++)
        {
            ScrollbackLine line = popped[i];
            int copyLen = Math.Min(line.Cells.Length, columns);
            line.Cells.AsSpan(0, copyLen).CopyTo(destination[i].Cells);
            FixTruncatedTrailingWideCell(destination[i].Cells);
            destination[i].IsWrapped = line.IsWrapped;
        }

        return popped.Count;
    }

    private static void CopyRow(ScreenRow source, ScreenRow destination)
    {
        int len = Math.Min(source.Cells.Length, destination.Cells.Length);
        source.Cells.AsSpan(0, len).CopyTo(destination.Cells);
        destination.IsWrapped = source.IsWrapped;
    }
}
