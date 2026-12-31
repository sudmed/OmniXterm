using System.Text;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.UI.Controls.Terminal;

public sealed class TerminalSelectionModel
{
    private TerminalPoint _dragAnchor;
    private TerminalPoint _dragActive;
    private SelectionMode _dragMode;
    private bool _hasDragged;

    public TerminalSelection? CurrentSelection { get; private set; }

    public bool IsSelecting { get; private set; }

    public bool HasSelection => CurrentSelection is { } sel && !sel.IsEmpty;

    public void StartSelection(TerminalPoint anchor, SelectionMode mode)
    {
        _dragAnchor = anchor;
        _dragActive = anchor;
        _dragMode = mode;
        _hasDragged = false;
        IsSelecting = true;
        CurrentSelection = null;
    }

    public void UpdateSelection(TerminalPoint active)
    {
        if (!IsSelecting)
        {
            return;
        }

        _dragActive = active;
        _hasDragged = true;
        CurrentSelection = BuildDragSelection(_dragAnchor, _dragActive, _dragMode);
    }

    public void EndSelection()
    {
        IsSelecting = false;
        if (!_hasDragged || CurrentSelection is { IsEmpty: true })
        {
            CurrentSelection = null;
        }
    }

    public void Clear()
    {
        IsSelecting = false;
        _hasDragged = false;
        CurrentSelection = null;
    }

    public void SelectWord(IScreenBuffer buffer, TerminalPoint point)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (buffer.TotalLines <= 0 || buffer.Columns <= 0)
        {
            Clear();
            return;
        }

        long line = Math.Clamp(point.AbsoluteLine, 0, buffer.TotalLines - 1);
        int col = Math.Clamp(point.Column, 0, buffer.Columns - 1);
        ReadOnlySpan<TerminalCell> cells = buffer.GetLineSpan(line);
        if (cells.IsEmpty)
        {
            Clear();
            return;
        }

        col = Math.Min(col, cells.Length - 1);
        int category = ClassifyCell(cells[col]);

        int start = col;
        while (start > 0 && ClassifyCell(cells[start - 1]) == category)
        {
            start--;
        }

        int end = col;
        while (end + 1 < cells.Length && ClassifyCell(cells[end + 1]) == category)
        {
            end++;
        }

        CurrentSelection = new TerminalSelection(
            new TerminalPoint(line, start),
            new TerminalPoint(line, end),
            SelectionMode.Word);
        IsSelecting = false;
        _hasDragged = false;
    }

    public void SelectLine(IScreenBuffer buffer, long absoluteLine)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (buffer.TotalLines <= 0 || buffer.Columns <= 0)
        {
            Clear();
            return;
        }

        long line = Math.Clamp(absoluteLine, 0, buffer.TotalLines - 1);
        CurrentSelection = new TerminalSelection(
            new TerminalPoint(line, 0),
            new TerminalPoint(line, buffer.Columns),
            SelectionMode.Line);
        IsSelecting = false;
        _hasDragged = false;
    }

    public bool IsCellSelected(long absoluteLine, int column)
    {
        if (CurrentSelection is not { } sel || sel.IsEmpty)
        {
            return false;
        }

        (TerminalPoint start, TerminalPoint end) = Normalize(sel);
        if (absoluteLine < start.AbsoluteLine || absoluteLine > end.AbsoluteLine)
        {
            return false;
        }

        return sel.Mode switch
        {
            SelectionMode.Line => true,
            SelectionMode.Block => IsWithinBlock(sel, column),
            SelectionMode.Word => column >= start.Column && column <= end.Column,
            _ => IsWithinStream(start, end, absoluteLine, column),
        };
    }

    public static (TerminalPoint Start, TerminalPoint End) Normalize(TerminalSelection selection)
    {
        int cmp = selection.Anchor.AbsoluteLine.CompareTo(selection.Active.AbsoluteLine);
        if (cmp == 0)
        {
            cmp = selection.Anchor.Column.CompareTo(selection.Active.Column);
        }

        return cmp <= 0
            ? (selection.Anchor, selection.Active)
            : (selection.Active, selection.Anchor);
    }

    private static TerminalSelection BuildDragSelection(
        TerminalPoint anchor,
        TerminalPoint active,
        SelectionMode mode)
    {
        if (mode == SelectionMode.Block)
        {
            long minLine = Math.Min(anchor.AbsoluteLine, active.AbsoluteLine);
            long maxLine = Math.Max(anchor.AbsoluteLine, active.AbsoluteLine);
            int minCol = Math.Min(anchor.Column, active.Column);
            int maxColExclusive = Math.Max(anchor.Column, active.Column) + 1;
            return new TerminalSelection(
                new TerminalPoint(minLine, minCol),
                new TerminalPoint(maxLine, maxColExclusive),
                SelectionMode.Block);
        }

        (TerminalPoint start, TerminalPoint end) = Normalize(new TerminalSelection(anchor, active, mode));
        return new TerminalSelection(
            start,
            new TerminalPoint(end.AbsoluteLine, end.Column + 1),
            mode);
    }

    private static bool IsWithinBlock(TerminalSelection selection, int column)
    {
        int minCol = Math.Min(selection.Anchor.Column, selection.Active.Column);
        int maxColExclusive = Math.Max(selection.Anchor.Column, selection.Active.Column);
        return column >= minCol && column < maxColExclusive;
    }

    private static bool IsWithinStream(TerminalPoint start, TerminalPoint end, long line, int column)
    {
        if (start.AbsoluteLine == end.AbsoluteLine)
        {
            return column >= start.Column && column < end.Column;
        }

        if (line == start.AbsoluteLine)
        {
            return column >= start.Column;
        }

        if (line == end.AbsoluteLine)
        {
            return column < end.Column;
        }

        return true;
    }

    private static int ClassifyCell(TerminalCell cell)
    {
        int runeValue = cell.Rune == 0 ? ' ' : cell.Rune;
        if (!Rune.TryCreate(runeValue, out Rune rune))
        {
            return 0;
        }

        if (Rune.IsWhiteSpace(rune))
        {
            return 0;
        }

        if (Rune.IsLetterOrDigit(rune) || runeValue == '_')
        {
            return 1;
        }

        return 2;
    }
}
