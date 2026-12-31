using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Parsing;

namespace OmniXterm.Terminal.Core.Buffer;

public sealed partial class TerminalScreenBuffer
{
    public void ExecuteControl(byte controlByte)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!ApplyControlByte(ActiveGrid, controlByte))
        {
            return;
        }

        _version++;
    }

    public void SetStyle(in TerminalCellStyle style)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _currentStyle = style;
    }

    public void SetHyperlink(TerminalHyperlink? hyperlink)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _currentHyperlink = hyperlink;
    }

    public void SetCursorStyle(CursorStyle style)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_cursorStyle != style)
        {
            _cursorStyle = style;
            _version++;
        }
    }

    public void MoveCursorRelative(int deltaColumns, int deltaRows)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ScreenGrid grid = ActiveGrid;
        grid.PendingWrap = false;

        if (deltaColumns != 0)
        {
            grid.CursorX = Math.Clamp(grid.CursorX + deltaColumns, 0, grid.Columns - 1);
        }

        if (deltaRows < 0)
        {
            int minRow = grid.CursorY >= grid.ScrollTop ? grid.ScrollTop : 0;
            grid.CursorY = Math.Max(minRow, grid.CursorY + deltaRows);
        }
        else if (deltaRows > 0)
        {
            int maxRow = grid.CursorY <= grid.ScrollBottom ? grid.ScrollBottom : grid.Rows - 1;
            grid.CursorY = Math.Min(maxRow, grid.CursorY + deltaRows);
        }

        _version++;
    }

    public void SetCursorPosition(int column, int row)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ScreenGrid grid = ActiveGrid;
        grid.PendingWrap = false;

        if (column >= 0)
        {
            grid.CursorX = Math.Clamp(column, 0, grid.Columns - 1);
        }

        if (row >= 0)
        {
            grid.CursorY = HasMode(TerminalModeFlags.OriginMode)
                ? Math.Clamp(grid.ScrollTop + row, grid.ScrollTop, grid.ScrollBottom)
                : Math.Clamp(row, 0, grid.Rows - 1);
        }

        _version++;
    }

    public void SetMode(TerminalModeFlags mode, bool enabled)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        bool wasAlt = IsAltScreen;
        bool wasOrigin = HasMode(TerminalModeFlags.OriginMode);

        _activeModes = enabled ? _activeModes | mode : _activeModes & ~mode;

        HandleAltScreenTransition(wasAlt, IsAltScreen);
        HandleOriginModeTransition(wasOrigin, HasMode(TerminalModeFlags.OriginMode));
        _version++;
    }

    private bool ApplyControlByte(ScreenGrid grid, byte controlByte)
    {
        switch (controlByte)
        {
            case VtControlBytes.Bel:
                return false;
            case VtControlBytes.Bs:
                grid.PendingWrap = false;
                grid.CursorX = Math.Max(0, grid.CursorX - 1);
                return true;
            case VtControlBytes.Ht:
                grid.PendingWrap = false;
                grid.CursorX = grid.FindNextTabStop(grid.CursorX);
                return true;
            case VtControlBytes.Lf:
            case VtControlBytes.Vt:
            case VtControlBytes.Ff:
                ExecuteLineFeed(grid, forceCarriageReturn: HasMode(TerminalModeFlags.LineFeedNewLine));
                return true;
            case VtControlBytes.Cr:
                grid.PendingWrap = false;
                grid.CursorX = 0;
                return true;
            case VtControlBytes.Ind:
                ExecuteLineFeed(grid, forceCarriageReturn: false);
                return true;
            case VtControlBytes.Nel:
                ExecuteLineFeed(grid, forceCarriageReturn: true);
                return true;
            case VtControlBytes.Hts:
                grid.SetTabStop(grid.CursorX);
                return true;
            case VtControlBytes.Ri:
                grid.PendingWrap = false;
                ReverseIndex(grid);
                return true;
            default:
                return false;
        }
    }

    private void ExecuteLineFeed(ScreenGrid grid, bool forceCarriageReturn)
    {
        grid.PendingWrap = false;
        if (forceCarriageReturn)
        {
            grid.CursorX = 0;
        }

        IndexDown(grid);
    }

    private void HandleAltScreenTransition(bool wasAlt, bool isAlt)
    {
        if (!wasAlt && isAlt)
        {
            _altGrid.ClearAll(TerminalCell.Empty);
            _altGrid.CursorX = 0;
            _altGrid.CursorY = 0;
            _altGrid.PendingWrap = false;
            _altGrid.ScrollTop = 0;
            _altGrid.ScrollBottom = _altGrid.Rows - 1;
        }
        else if (wasAlt && !isAlt)
        {
            _primaryGrid.MarkAllDirty();
        }
    }

    private void HandleOriginModeTransition(bool wasOrigin, bool isOrigin)
    {
        if (wasOrigin == isOrigin)
        {
            return;
        }

        ScreenGrid grid = ActiveGrid;
        grid.CursorX = 0;
        grid.CursorY = isOrigin ? grid.ScrollTop : 0;
        grid.PendingWrap = false;
    }

    private void IndexDown(ScreenGrid grid)
    {
        if (grid.CursorY == grid.ScrollBottom)
        {
            ScrollGridUp(grid, 1);
        }
        else if (grid.CursorY < grid.Rows - 1)
        {
            grid.CursorY++;
        }
    }

    private void ReverseIndex(ScreenGrid grid)
    {
        if (grid.CursorY == grid.ScrollTop)
        {
            grid.ScrollRegionDown(grid.ScrollTop, grid.ScrollBottom, 1, CreateBlankCell());
        }
        else if (grid.CursorY > 0)
        {
            grid.CursorY--;
        }
    }
}
