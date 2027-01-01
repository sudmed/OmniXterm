using Avalonia;
using Avalonia.Media;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.UI.Controls.Terminal;

public sealed partial class TerminalControl
{
    private void RenderRowSelectionOverlay(DrawingContext context, long absoluteLine, int viewportRow, int columns)
    {
        if (!_selection.HasSelection)
        {
            return;
        }

        _palette.ResolveSelectionColors(out Color selectionBg, out _);
        IBrush brush = _palette.GetBrush(selectionBg);
        int col = 0;
        while (col < columns)
        {
            if (!_selection.IsCellSelected(absoluteLine, col))
            {
                col++;
                continue;
            }

            int runStart = col;
            col++;
            while (col < columns && _selection.IsCellSelected(absoluteLine, col))
            {
                col++;
            }

            context.FillRectangle(brush, _metrics.GetCellRect(runStart, viewportRow, col - runStart));
        }
    }

    private void RenderRowSearchOverlays(DrawingContext context, long absoluteLine, int viewportRow, int columns)
    {
        if (_searchMatches.Count == 0)
        {
            return;
        }

        IBrush matchBrush = _palette.GetBrush(_palette.SearchMatchColor);
        IBrush activeBrush = _palette.GetBrush(_palette.ActiveSearchMatchColor);

        for (int i = 0; i < _searchMatches.Count; i++)
        {
            SearchMatch match = _searchMatches[i];
            if (match.AbsoluteLine != absoluteLine)
            {
                continue;
            }

            int start = Math.Clamp(match.StartColumn, 0, Math.Max(0, columns - 1));
            int len = Math.Clamp(match.Length, 1, Math.Max(1, columns - start));
            IBrush brush = i == _activeSearchMatchIndex ? activeBrush : matchBrush;
            context.FillRectangle(brush, _metrics.GetCellRect(start, viewportRow, len));
        }
    }

    private void DrawCellDecorations(
        DrawingContext context,
        TerminalCell cell,
        int column,
        int viewportRow,
        bool isSelected,
        Color selectionFg)
    {
        const CellAttributes decorationMask =
            CellAttributes.Underline |
            CellAttributes.DoubleUnderline |
            CellAttributes.Strikethrough |
            CellAttributes.Hyperlink;

        if ((cell.Attributes & decorationMask) == 0 || (cell.Attributes & CellAttributes.WideContinuation) != 0)
        {
            return;
        }

        Color lineColor;
        if (isSelected)
        {
            lineColor = selectionFg;
        }
        else
        {
            _palette.ResolveCellColors(cell, out Color fg, out _);
            lineColor = (cell.Attributes & CellAttributes.Hyperlink) != 0 ? _palette.HyperlinkColor : fg;
        }

        IBrush brush = _palette.GetBrush(lineColor);
        int span = Math.Max(1, (int)cell.Width);
        Rect cellRect = _metrics.GetCellRect(column, viewportRow, span);

        if ((cell.Attributes & (CellAttributes.Underline | CellAttributes.DoubleUnderline | CellAttributes.Hyperlink)) != 0)
        {
            double y = cellRect.Y + _metrics.UnderlineOffset;
            context.FillRectangle(brush, new Rect(cellRect.X, y, cellRect.Width, _metrics.StrokeThickness));
            if ((cell.Attributes & CellAttributes.DoubleUnderline) != 0)
            {
                double y2 = Math.Min(cellRect.Bottom - _metrics.StrokeThickness, y + (_metrics.StrokeThickness * 2.0));
                context.FillRectangle(brush, new Rect(cellRect.X, y2, cellRect.Width, _metrics.StrokeThickness));
            }
        }

        if ((cell.Attributes & CellAttributes.Strikethrough) != 0)
        {
            double y = cellRect.Y + _metrics.StrikethroughOffset;
            context.FillRectangle(brush, new Rect(cellRect.X, y, cellRect.Width, _metrics.StrokeThickness));
        }
    }
}
