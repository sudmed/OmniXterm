using System.Text;
using Avalonia;
using Avalonia.Media;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.UI.Controls.Terminal;

public sealed partial class TerminalControl
{
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.FillRectangle(_palette.GetBrush(_palette.DefaultBackground), new Rect(Bounds.Size));

        IScreenBuffer? buffer = _screenBuffer;
        if (buffer is null || buffer.Columns <= 0 || buffer.Rows <= 0)
        {
            return;
        }

        EnsureRowScratchBuffers(buffer.Columns);
        long topAbsoluteLine = GetTopVisibleAbsoluteLine();
        int visibleRows = Math.Min(buffer.Rows, (int)Math.Ceiling(Bounds.Height / Math.Max(1.0, _metrics.CellHeight)) + 1);

        for (int row = 0; row < visibleRows; row++)
        {
            long absoluteLine = topAbsoluteLine + row;
            if (absoluteLine >= buffer.TotalLines)
            {
                break;
            }

            RenderRow(context, buffer, absoluteLine, row);
        }

        RenderCursor(context, buffer);
        buffer.ClearDirtyFlags();
    }

    private void RenderRow(DrawingContext context, IScreenBuffer buffer, long absoluteLine, int viewportRow)
    {
        int copied = buffer.CopyLine(absoluteLine, _rowCellBuffer.AsSpan(0, buffer.Columns));
        if (copied <= 0)
        {
            return;
        }

        Span<TerminalCell> rowCells = _rowCellBuffer.AsSpan(0, copied);
        ApplyRowHighlights(rowCells);

        RenderRowBackgrounds(context, rowCells, viewportRow);
        RenderRowSelectionOverlay(context, absoluteLine, viewportRow, copied);
        RenderRowSearchOverlays(context, absoluteLine, viewportRow, copied);
        RenderRowTextAndDecorations(context, rowCells, absoluteLine, viewportRow);
    }

    private void ApplyRowHighlights(Span<TerminalCell> rowCells)
    {
        ITerminalHighlightEngine? engine = _highlightEngine;
        if (engine is null || engine.Rules.Count == 0)
        {
            return;
        }

        int charCount = ExtractRowChars(rowCells, _rowCharBuffer);
        if (charCount > 0)
        {
            engine.ApplyHighlights(_rowCharBuffer.AsSpan(0, charCount), rowCells);
        }
    }

    private void RenderRowBackgrounds(DrawingContext context, ReadOnlySpan<TerminalCell> rowCells, int viewportRow)
    {
        int col = 0;
        while (col < rowCells.Length)
        {
            _palette.ResolveCellColors(rowCells[col], out _, out Color bg);
            if (bg == _palette.DefaultBackground)
            {
                col++;
                continue;
            }

            int runStart = col;
            col++;
            while (col < rowCells.Length)
            {
                _palette.ResolveCellColors(rowCells[col], out _, out Color nextBg);
                if (nextBg != bg)
                {
                    break;
                }

                col++;
            }

            Rect rect = _metrics.GetCellRect(runStart, viewportRow, col - runStart);
            context.FillRectangle(_palette.GetBrush(bg), rect);
        }
    }

    private void RenderRowTextAndDecorations(
        DrawingContext context,
        ReadOnlySpan<TerminalCell> rowCells,
        long absoluteLine,
        int viewportRow)
    {
        bool hasSelection = _selection.HasSelection;
        _palette.ResolveSelectionColors(out _, out Color selectionFg);

        int col = 0;
        while (col < rowCells.Length)
        {
            TerminalCell cell = rowCells[col];
            bool cellSelected = hasSelection && _selection.IsCellSelected(absoluteLine, col);
            if (ShouldSkipCellForText(cell))
            {
                DrawCellDecorations(context, cell, col, viewportRow, cellSelected, selectionFg);
                col++;
                continue;
            }

            Color fg = ResolveRenderedForeground(cell, cellSelected, selectionFg);
            CellAttributes styleAttrs = cell.Attributes & (CellAttributes.Bold | CellAttributes.Italic);
            IGlyphTypeface? glyphTypeface = _textShaper.ResolveGlyphTypeface(cell.Rune, styleAttrs);
            int runStart = col;
            col++;

            while (col < rowCells.Length)
            {
                bool nextSelected = hasSelection && _selection.IsCellSelected(absoluteLine, col);
                if (!CanExtendTextRun(rowCells[col], nextSelected, selectionFg, fg, styleAttrs, glyphTypeface))
                {
                    break;
                }

                col++;
            }

            DrawTextRun(context, rowCells, runStart, col - runStart, viewportRow, fg, glyphTypeface);
            for (int d = runStart; d < col; d++)
            {
                bool decSelected = hasSelection && _selection.IsCellSelected(absoluteLine, d);
                DrawCellDecorations(context, rowCells[d], d, viewportRow, decSelected, selectionFg);
            }
        }
    }

    private Color ResolveRenderedForeground(TerminalCell cell, bool isSelected, Color selectionFg)
    {
        if (isSelected)
        {
            return selectionFg;
        }

        _palette.ResolveCellColors(cell, out Color fg, out _);
        return fg;
    }

    private bool CanExtendTextRun(
        TerminalCell candidate,
        bool candidateSelected,
        Color selectionFg,
        Color expectedFg,
        CellAttributes expectedStyle,
        IGlyphTypeface? expectedTypeface)
    {
        if ((candidate.Attributes & CellAttributes.WideContinuation) != 0)
        {
            return true;
        }

        if (ShouldSkipCellForText(candidate))
        {
            return false;
        }

        Color candidateFg = ResolveRenderedForeground(candidate, candidateSelected, selectionFg);
        if (candidateFg != expectedFg)
        {
            return false;
        }

        CellAttributes candidateStyle = candidate.Attributes & (CellAttributes.Bold | CellAttributes.Italic);
        if (candidateStyle != expectedStyle)
        {
            return false;
        }

        IGlyphTypeface? candidateTypeface = _textShaper.ResolveGlyphTypeface(candidate.Rune, candidateStyle);
        return ReferenceEquals(candidateTypeface, expectedTypeface);
    }

    private void DrawTextRun(
        DrawingContext context,
        ReadOnlySpan<TerminalCell> rowCells,
        int runStart,
        int runLength,
        int viewportRow,
        Color foreground,
        IGlyphTypeface? glyphTypeface)
    {
        if (glyphTypeface is null)
        {
            return;
        }

        Point origin = _metrics.GetCellOrigin(runStart, viewportRow);
        Point baselineOrigin = new(origin.X, origin.Y + _metrics.BaselineOffset);
        using GlyphRun? glyphRun = _textShaper.ShapeRun(
            rowCells,
            runStart,
            runLength,
            glyphTypeface,
            _metrics,
            _options.EnableLigatures,
            baselineOrigin);

        if (glyphRun is not null)
        {
            context.DrawGlyphRun(_palette.GetBrush(foreground), glyphRun);
        }
    }

    private void EnsureRowScratchBuffers(int columns)
    {
        if (_rowCellBuffer.Length < columns)
        {
            _rowCellBuffer = new TerminalCell[columns];
        }

        int neededChars = columns * 2;
        if (_rowCharBuffer.Length < neededChars)
        {
            _rowCharBuffer = new char[neededChars];
        }
    }

    private static bool ShouldSkipCellForText(TerminalCell cell)
    {
        return (cell.Attributes & (CellAttributes.WideContinuation | CellAttributes.Hidden)) != 0 ||
               cell.Rune is 0 or ' ';
    }

    private static int ExtractRowChars(ReadOnlySpan<TerminalCell> cells, char[] destination)
    {
        int written = 0;
        for (int i = 0; i < cells.Length && written < destination.Length; i++)
        {
            TerminalCell cell = cells[i];
            if ((cell.Attributes & CellAttributes.WideContinuation) != 0 || cell.Width == 0)
            {
                continue;
            }

            int runeValue = cell.Rune == 0 ? ' ' : cell.Rune;
            if (Rune.TryCreate(runeValue, out Rune scalar) && written + scalar.Utf16SequenceLength <= destination.Length)
            {
                written += scalar.EncodeToUtf16(destination.AsSpan(written));
            }
            else
            {
                destination[written++] = ' ';
            }
        }

        return written;
    }
}
