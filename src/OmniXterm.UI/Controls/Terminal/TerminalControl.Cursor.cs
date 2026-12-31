using Avalonia;
using Avalonia.Media;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.UI.Controls.Terminal;

public sealed partial class TerminalControl
{
    private bool _cursorBlinkVisible = true;
    private bool _cursorRecoveredOnInput;
    private long _cursorRecoveryBufferVersion;
    private bool _lastObservedBufferCursorVisible = true;
    private int _lastObservedCursorX = -1;
    private int _lastObservedCursorY = -1;
    private bool _isAttachedToVisualTree;

    public bool IsCursorVisibleInBuffer => _screenBuffer?.CursorVisible ?? false;

    public bool IsCursorBlinkPhaseVisible => _cursorBlinkVisible;

    public CursorStyle EffectiveCursorStyle => ResolveCursorStyle();

    public bool IsCursorRendered => ShouldRenderCursor(_screenBuffer);

    public void NotifyBufferUpdated()
    {
        TrackBufferCursorState(_screenBuffer);
        SyncCursorBlinkTimer();
    }

    internal void ResetCursorVisibilityOnInput()
    {
        _cursorBlinkVisible = true;
        if (_screenBuffer is { IsAltScreen: false, CursorVisible: false } buffer)
        {
            _cursorRecoveredOnInput = true;
            _cursorRecoveryBufferVersion = buffer.Version;
        }

        RestartCursorBlinkTimer();
        InvalidateVisual();
    }

    private void ResetCursorStateForBuffer(IScreenBuffer? buffer)
    {
        _cursorBlinkVisible = true;
        _cursorRecoveredOnInput = false;
        _cursorRecoveryBufferVersion = buffer?.Version ?? 0;
        _lastObservedBufferCursorVisible = buffer?.CursorVisible ?? true;
        _lastObservedCursorX = buffer?.CursorX ?? -1;
        _lastObservedCursorY = buffer?.CursorY ?? -1;
        SyncCursorBlinkTimer();
    }

    private void TrackBufferCursorState(IScreenBuffer? buffer)
    {
        if (buffer is null)
        {
            _cursorRecoveredOnInput = false;
            return;
        }

        if (_cursorRecoveredOnInput && buffer.Version != _cursorRecoveryBufferVersion)
        {
            _cursorRecoveredOnInput = false;
        }

        bool cursorVisible = buffer.CursorVisible;
        bool becameVisible = cursorVisible && !_lastObservedBufferCursorVisible;
        bool cursorMoved = cursorVisible &&
            (buffer.CursorX != _lastObservedCursorX || buffer.CursorY != _lastObservedCursorY);

        _lastObservedBufferCursorVisible = cursorVisible;
        _lastObservedCursorX = buffer.CursorX;
        _lastObservedCursorY = buffer.CursorY;

        if (becameVisible || cursorMoved)
        {
            _cursorBlinkVisible = true;
            RestartCursorBlinkTimer();
        }
    }

    private bool ShouldRenderCursor(IScreenBuffer? buffer)
    {
        if (buffer is null || buffer.Columns <= 0 || buffer.Rows <= 0 || _scrollOffset != 0)
        {
            return false;
        }

        if (_cursorRecoveredOnInput && buffer.Version != _cursorRecoveryBufferVersion)
        {
            _cursorRecoveredOnInput = false;
        }

        bool effectiveVisible = buffer.CursorVisible || (_cursorRecoveredOnInput && !buffer.IsAltScreen);
        if (!effectiveVisible)
        {
            return false;
        }

        return !IsBlinkCursorActive() || _cursorBlinkVisible || !IsFocused;
    }

    private void SyncCursorBlinkTimer()
    {
        if (!_isAttachedToVisualTree)
        {
            return;
        }

        if (IsBlinkCursorActive())
        {
            if (!_cursorBlinkTimer.IsEnabled)
            {
                _cursorBlinkTimer.Start();
            }
        }
        else
        {
            if (_cursorBlinkTimer.IsEnabled)
            {
                _cursorBlinkTimer.Stop();
            }

            _cursorBlinkVisible = true;
        }
    }

    private void RestartCursorBlinkTimer()
    {
        if (!_isAttachedToVisualTree)
        {
            return;
        }

        if (IsBlinkCursorActive())
        {
            _cursorBlinkTimer.Stop();
            _cursorBlinkTimer.Start();
        }
        else
        {
            _cursorBlinkTimer.Stop();
        }
    }

    private void OnCursorBlinkTimerTick(object? sender, EventArgs e)
    {
        if (!IsBlinkCursorActive())
        {
            _cursorBlinkVisible = true;
            _cursorBlinkTimer.Stop();
            return;
        }

        _cursorBlinkVisible = !_cursorBlinkVisible;
        InvalidateVisual();
    }

    private bool IsBlinkCursorActive()
    {
        CursorStyle style = ResolveCursorStyle();
        return style is CursorStyle.Default
            or CursorStyle.BlinkingBlock
            or CursorStyle.BlinkingUnderline
            or CursorStyle.BlinkingBar;
    }

    private CursorStyle ResolveCursorStyle()
    {
        CursorStyle bufferStyle = _screenBuffer?.CursorStyle ?? CursorStyle.Default;
        return bufferStyle == CursorStyle.Default ? _options.DefaultCursorStyle : bufferStyle;
    }

    private void RenderCursor(DrawingContext context, IScreenBuffer buffer)
    {
        TrackBufferCursorState(buffer);
        SyncCursorBlinkTimer();
        if (!ShouldRenderCursor(buffer))
        {
            return;
        }

        int cursorCol = Math.Clamp(buffer.CursorX, 0, Math.Max(0, buffer.Columns - 1));
        int cursorRow = Math.Clamp(buffer.CursorY, 0, Math.Max(0, buffer.Rows - 1));
        ReadOnlySpan<TerminalCell> rowCells = buffer.GetViewportRowSpan(cursorRow);
        TerminalCell cursorCell = ResolveCursorCell(rowCells, buffer.Columns, ref cursorCol, out int span);

        _palette.ResolveCellColors(cursorCell, out _, out Color cellBackground);
        _palette.ResolveHighContrastCursorColors(cellBackground, out Color cursorFill, out Color cursorForeground);
        Rect cellRect = _metrics.GetCellRect(cursorCol, cursorRow, span);

        switch (ResolveCursorStyle())
        {
            case CursorStyle.BlinkingUnderline:
            case CursorStyle.SteadyUnderline:
                double underlineHeight = GetCursorBarThickness();
                DrawBarOrUnderlineCursor(
                    context,
                    new Rect(cellRect.X, cellRect.Bottom - underlineHeight, cellRect.Width, underlineHeight),
                    cursorFill);
                break;

            case CursorStyle.BlinkingBar:
            case CursorStyle.SteadyBar:
                double barWidth = GetCursorBarThickness();
                DrawBarOrUnderlineCursor(
                    context,
                    new Rect(cellRect.X, cellRect.Y, barWidth, cellRect.Height),
                    cursorFill);
                break;

            default:
                DrawBlockCursor(context, rowCells, cursorCol, span, cursorRow, cursorCell, cellRect, cursorFill, cursorForeground);
                break;
        }
    }

    private static TerminalCell ResolveCursorCell(
        ReadOnlySpan<TerminalCell> rowCells,
        int bufferColumns,
        ref int cursorCol,
        out int span)
    {
        span = 1;
        if ((uint)cursorCol >= (uint)rowCells.Length)
        {
            return TerminalCell.Empty;
        }

        TerminalCell cell = rowCells[cursorCol];
        if ((cell.Attributes & CellAttributes.WideContinuation) != 0 && cursorCol > 0)
        {
            cursorCol--;
            cell = rowCells[cursorCol];
        }

        span = Math.Clamp(cell.Width, 1, Math.Max(1, bufferColumns - cursorCol));
        return cell;
    }

    private double GetCursorBarThickness()
    {
        double scale = Math.Max(1.0, _metrics.DpiScale);
        double physicalPixels = Math.Max(2.0, Math.Ceiling(2.0 * scale));
        return physicalPixels / scale;
    }

    private void DrawBarOrUnderlineCursor(DrawingContext context, Rect rect, Color cursorFill)
    {
        Color color = IsFocused
            ? cursorFill
            : Color.FromArgb(0x88, cursorFill.R, cursorFill.G, cursorFill.B);
        context.FillRectangle(_palette.GetBrush(color), rect);
    }

    private void DrawBlockCursor(
        DrawingContext context,
        ReadOnlySpan<TerminalCell> rowCells,
        int cursorCol,
        int span,
        int cursorRow,
        TerminalCell cursorCell,
        Rect cellRect,
        Color cursorFill,
        Color cursorForeground)
    {
        if (!IsFocused)
        {
            double stroke = Math.Max(1.0, _metrics.StrokeThickness);
            context.DrawRectangle(new Pen(_palette.GetBrush(cursorFill), stroke), cellRect.Deflate(stroke * 0.5));
            return;
        }

        context.FillRectangle(_palette.GetBrush(cursorFill), cellRect);
        if (ShouldSkipCellForText(cursorCell) || (uint)cursorCol >= (uint)rowCells.Length)
        {
            return;
        }

        CellAttributes styleAttrs = cursorCell.Attributes & (CellAttributes.Bold | CellAttributes.Italic);
        IGlyphTypeface? glyphTypeface = _textShaper.ResolveGlyphTypeface(cursorCell.Rune, styleAttrs);
        int runLength = Math.Min(span, rowCells.Length - cursorCol);
        DrawTextRun(context, rowCells, cursorCol, runLength, cursorRow, cursorForeground, glyphTypeface);
    }
}
