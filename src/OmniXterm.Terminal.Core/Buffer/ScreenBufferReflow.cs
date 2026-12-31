using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Scrollback;

namespace OmniXterm.Terminal.Core.Buffer;

internal static class ScreenBufferReflow
{
    public static void ReflowPrimaryWidth(
        ScreenGrid grid,
        ScrollbackStore scrollback,
        int newColumns,
        int newRows)
    {
        List<LogicalLine> logicalLines = ExtractLogicalLines(grid, out int cursorLogicalLine, out int cursorLogicalCol);
        List<ScreenRow> physicalRows = RewrapLogicalLines(
            logicalLines,
            newColumns,
            cursorLogicalLine,
            cursorLogicalCol,
            out int newCursorX,
            out int newCursorY);

        CommitReflowedRows(grid, scrollback, physicalRows, newColumns, newRows, newCursorX, newCursorY);
    }

    private static List<LogicalLine> ExtractLogicalLines(
        ScreenGrid grid,
        out int cursorLogicalLine,
        out int cursorLogicalCol)
    {
        int lastRow = Math.Max(grid.CursorY, ScreenBufferResize.FindLastNonEmptyRow(grid));
        var result = new List<LogicalLine>();
        var currentCells = new List<TerminalCell>();

        cursorLogicalLine = 0;
        cursorLogicalCol = 0;

        for (int r = 0; r <= lastRow; r++)
        {
            ScreenRow row = grid.GetRow(r);
            int baseOffset = currentCells.Count;

            if (r == grid.CursorY)
            {
                cursorLogicalLine = result.Count;
                cursorLogicalCol = baseOffset + grid.CursorX;
            }

            AppendRowToLogical(row, grid, r, currentCells);

            if (!row.IsWrapped)
            {
                int minKeep = cursorLogicalLine == result.Count ? cursorLogicalCol : 0;
                TrimTrailingEmpty(currentCells, minKeep);
                result.Add(new LogicalLine(currentCells.ToArray()));
                currentCells.Clear();
            }
        }

        if (currentCells.Count > 0 || result.Count == 0)
        {
            int minKeep = cursorLogicalLine == result.Count ? cursorLogicalCol : 0;
            TrimTrailingEmpty(currentCells, minKeep);
            result.Add(new LogicalLine(currentCells.ToArray()));
        }

        return result;
    }

    private static void AppendRowToLogical(
        ScreenRow row,
        ScreenGrid grid,
        int rowIndex,
        List<TerminalCell> currentCells)
    {
        int takeLen = row.IsWrapped
            ? grid.Columns
            : Math.Max(ScrollbackLine.GetTrimmedLength(row.Cells), rowIndex == grid.CursorY ? grid.CursorX + 1 : 0);

        for (int c = 0; c < takeLen && c < row.Cells.Length; c++)
        {
            currentCells.Add(row.Cells[c]);
        }
    }

    private static List<ScreenRow> RewrapLogicalLines(
        List<LogicalLine> logicalLines,
        int newColumns,
        int cursorLogicalLine,
        int cursorLogicalCol,
        out int newCursorX,
        out int newCursorY)
    {
        var physical = new List<ScreenRow>();
        newCursorX = 0;
        newCursorY = 0;

        for (int lineIdx = 0; lineIdx < logicalLines.Count; lineIdx++)
        {
            TerminalCell[] cells = logicalLines[lineIdx].Cells;
            bool isCursorLine = lineIdx == cursorLogicalLine;

            if (cells.Length == 0)
            {
                if (isCursorLine)
                {
                    newCursorY = physical.Count;
                    newCursorX = 0;
                }

                physical.Add(new ScreenRow(newColumns));
                continue;
            }

            WrapSingleLogicalLine(
                cells,
                newColumns,
                isCursorLine,
                cursorLogicalCol,
                physical,
                ref newCursorX,
                ref newCursorY);
        }

        return physical;
    }

    private static void WrapSingleLogicalLine(
        TerminalCell[] cells,
        int newColumns,
        bool isCursorLine,
        int cursorLogicalCol,
        List<ScreenRow> physical,
        ref int newCursorX,
        ref int newCursorY)
    {
        var row = new ScreenRow(newColumns);
        int col = 0;
        bool cursorPlaced = false;
        int i = 0;

        while (i < cells.Length)
        {
            TerminalCell cell = cells[i];
            if ((cell.Attributes & CellAttributes.WideContinuation) != 0)
            {
                i++;
                continue;
            }

            int width = cell.Width == 2 && newColumns >= 2 ? 2 : 1;
            if (col + width > newColumns && col > 0)
            {
                row.IsWrapped = true;
                physical.Add(row);
                row = new ScreenRow(newColumns);
                col = 0;
            }

            if (isCursorLine && !cursorPlaced && i >= cursorLogicalCol)
            {
                newCursorY = physical.Count;
                newCursorX = col;
                cursorPlaced = true;
            }

            i += WriteReflowedCell(row.Cells, ref col, cells, i, width);
        }

        if (isCursorLine && !cursorPlaced)
        {
            newCursorY = physical.Count;
            newCursorX = Math.Min(col, newColumns - 1);
        }

        physical.Add(row);
    }

    private static int WriteReflowedCell(
        TerminalCell[] destCells,
        ref int col,
        TerminalCell[] sourceCells,
        int sourceIndex,
        int width)
    {
        TerminalCell cell = sourceCells[sourceIndex];
        if (width == 2)
        {
            destCells[col] = cell;
            destCells[col + 1] = new TerminalCell(
                0,
                cell.ForegroundRgba,
                cell.BackgroundRgba,
                cell.Attributes | CellAttributes.WideContinuation,
                0);
            col += 2;
            bool hasCont = sourceIndex + 1 < sourceCells.Length &&
                (sourceCells[sourceIndex + 1].Attributes & CellAttributes.WideContinuation) != 0;
            return hasCont ? 2 : 1;
        }

        destCells[col] = cell.Width == 2 ? cell with { Width = 1 } : cell;
        col++;
        return 1;
    }

    private static void CommitReflowedRows(
        ScreenGrid grid,
        ScrollbackStore scrollback,
        List<ScreenRow> physical,
        int newColumns,
        int newRows,
        int newCursorX,
        int newCursorY)
    {
        int overflow = Math.Max(0, physical.Count - newRows);
        for (int i = 0; i < overflow; i++)
        {
            scrollback.Push(physical[i].Cells, physical[i].IsWrapped);
        }

        ScreenRow[] nextRows = ScreenGrid.CreateEmptyRows(newColumns, newRows);
        int copyCount = Math.Min(newRows, physical.Count - overflow);

        for (int r = 0; r < copyCount; r++)
        {
            nextRows[r] = physical[overflow + r];
        }

        grid.ReplaceGrid(nextRows, newColumns, newCursorX, Math.Max(0, newCursorY - overflow));
    }

    private static void TrimTrailingEmpty(List<TerminalCell> cells, int minKeep)
    {
        while (cells.Count > minKeep && cells[^1].IsEmpty)
        {
            cells.RemoveAt(cells.Count - 1);
        }
    }

    private readonly record struct LogicalLine(TerminalCell[] Cells);
}
