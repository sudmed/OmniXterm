using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Terminal.Core.Buffer;

public sealed partial class TerminalScreenBuffer
{
    public void PutRune(int rune, byte width)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (width == 0)
        {
            return;
        }

        ScreenGrid grid = ActiveGrid;
        byte effectiveWidth = width >= 2 && grid.Columns >= 2 ? (byte)2 : (byte)1;

        PrepareCursorForWrite(grid, effectiveWidth);

        if (HasMode(TerminalModeFlags.InsertMode))
        {
            InsertCharactersOnRow(grid, grid.CursorY, grid.CursorX, effectiveWidth);
        }

        WriteRuneCells(grid, rune, effectiveWidth);
        grid.MarkRowDirty(grid.CursorY);
        AdvanceCursorAfterWrite(grid, effectiveWidth);
        _version++;
    }

    public void PutAsciiRun(ReadOnlySpan<byte> asciiBytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (asciiBytes.IsEmpty)
        {
            return;
        }

        if (HasMode(TerminalModeFlags.InsertMode))
        {
            for (int i = 0; i < asciiBytes.Length; i++)
            {
                PutRune(asciiBytes[i], 1);
            }

            return;
        }

        WriteAsciiRunFast(ActiveGrid, asciiBytes);
        _version++;
    }

    private void WriteRuneCells(ScreenGrid grid, int rune, byte effectiveWidth)
    {
        TerminalCell fill = CreateBlankCell();
        CellAttributes attrs = GetEffectiveAttributes();
        grid.ClearSplitWideCell(grid.CursorY, grid.CursorX, fill);

        ScreenRow row = grid.GetRow(grid.CursorY);
        if (effectiveWidth == 2)
        {
            grid.ClearSplitWideCell(grid.CursorY, grid.CursorX + 1, fill);
            row.Cells[grid.CursorX] = new TerminalCell(
                rune,
                _currentStyle.ForegroundRgba,
                _currentStyle.BackgroundRgba,
                attrs,
                2);
            row.Cells[grid.CursorX + 1] = new TerminalCell(
                0,
                _currentStyle.ForegroundRgba,
                _currentStyle.BackgroundRgba,
                attrs | CellAttributes.WideContinuation,
                0);
        }
        else
        {
            row.Cells[grid.CursorX] = new TerminalCell(
                rune,
                _currentStyle.ForegroundRgba,
                _currentStyle.BackgroundRgba,
                attrs,
                1);
        }
    }

    private void WriteAsciiRunFast(ScreenGrid grid, ReadOnlySpan<byte> asciiBytes)
    {
        CellAttributes attrs = GetEffectiveAttributes();
        uint fg = _currentStyle.ForegroundRgba;
        uint bg = _currentStyle.BackgroundRgba;
        bool autoWrap = HasMode(TerminalModeFlags.AutoWrap);
        TerminalCell fill = CreateBlankCell();

        int offset = 0;
        while (offset < asciiBytes.Length)
        {
            if (grid.PendingWrap)
            {
                PerformAutoWrap(grid);
            }

            int rowIdx = grid.CursorY;
            int col = grid.CursorX;
            if (!autoWrap && col == grid.Columns - 1)
            {
                grid.ClearSplitWideCell(rowIdx, col, fill);
                grid.GetRow(rowIdx).Cells[col] = new TerminalCell(asciiBytes[^1], fg, bg, attrs, 1);
                grid.MarkRowDirty(rowIdx);
                return;
            }

            int chunkLen = Math.Min(asciiBytes.Length - offset, grid.Columns - col);
            WriteAsciiRowChunk(grid, rowIdx, col, asciiBytes.Slice(offset, chunkLen), fg, bg, attrs, fill);
            offset += chunkLen;

            int nextCol = col + chunkLen;
            grid.CursorX = nextCol >= grid.Columns ? grid.Columns - 1 : nextCol;
            grid.PendingWrap = nextCol >= grid.Columns && autoWrap;
        }
    }

    private static void WriteAsciiRowChunk(
        ScreenGrid grid,
        int rowIdx,
        int startCol,
        ReadOnlySpan<byte> chunk,
        uint fg,
        uint bg,
        CellAttributes attrs,
        TerminalCell fill)
    {
        TerminalCell[] cells = grid.GetRow(rowIdx).Cells;
        grid.ClearSplitWideCell(rowIdx, startCol, fill);
        grid.ClearSplitWideCell(rowIdx, startCol + chunk.Length - 1, fill);

        for (int i = 0; i < chunk.Length; i++)
        {
            cells[startCol + i] = new TerminalCell(chunk[i], fg, bg, attrs, 1);
        }

        grid.MarkRowDirty(rowIdx);
    }

    private void PrepareCursorForWrite(ScreenGrid grid, byte width)
    {
        if (grid.PendingWrap)
        {
            PerformAutoWrap(grid);
        }

        if (width != 2 || grid.CursorX != grid.Columns - 1)
        {
            return;
        }

        if (HasMode(TerminalModeFlags.AutoWrap))
        {
            TerminalCell fill = CreateBlankCell();
            grid.ClearSplitWideCell(grid.CursorY, grid.CursorX, fill);
            grid.GetRow(grid.CursorY).Cells[grid.CursorX] = fill;
            grid.MarkRowDirty(grid.CursorY);
            PerformAutoWrap(grid);
        }
        else
        {
            grid.CursorX = Math.Max(0, grid.Columns - 2);
        }
    }

    private void AdvanceCursorAfterWrite(ScreenGrid grid, byte width)
    {
        int nextCol = grid.CursorX + width;
        if (nextCol >= grid.Columns)
        {
            grid.CursorX = grid.Columns - 1;
            grid.PendingWrap = HasMode(TerminalModeFlags.AutoWrap);
        }
        else
        {
            grid.CursorX = nextCol;
        }
    }

    private void PerformAutoWrap(ScreenGrid grid)
    {
        grid.GetRow(grid.CursorY).IsWrapped = true;
        grid.PendingWrap = false;
        grid.CursorX = 0;
        IndexDown(grid);
    }
}
