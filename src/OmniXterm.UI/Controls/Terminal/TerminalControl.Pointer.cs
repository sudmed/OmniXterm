using Avalonia;
using Avalonia.Input;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.UI.Controls.Terminal;

public sealed partial class TerminalControl
{
    private bool _bypassedMouseReportRightClick;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();

        IScreenBuffer? buffer = _screenBuffer;
        if (buffer is null)
        {
            return;
        }

        PointerPoint pointerPoint = e.GetCurrentPoint(this);
        if (pointerPoint.Properties.IsRightButtonPressed)
        {
            _bypassedMouseReportRightClick = false;
        }

        if (TryForwardMousePress(pointerPoint, e.KeyModifiers, buffer))
        {
            _bypassedMouseReportRightClick = false;
            e.Handled = true;
            return;
        }

        if (pointerPoint.Properties.IsRightButtonPressed)
        {
            HandleRightPointerPress();
            e.Handled = true;
            return;
        }

        if (pointerPoint.Properties.IsLeftButtonPressed)
        {
            HandleLeftPointerPress(pointerPoint.Position, e.ClickCount, e.KeyModifiers, buffer);
            e.Pointer.Capture(this);
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        IScreenBuffer? buffer = _screenBuffer;
        if (buffer is null)
        {
            return;
        }

        PointerPoint pointerPoint = e.GetCurrentPoint(this);
        if (_selection.IsSelecting)
        {
            TerminalPoint point = HitTestAbsolutePoint(pointerPoint.Position, buffer);
            _selection.UpdateSelection(point);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (TryForwardMouseMove(pointerPoint, e.KeyModifiers, buffer))
        {
            e.Handled = true;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        IScreenBuffer? buffer = _screenBuffer;
        if (buffer is null)
        {
            return;
        }

        PointerPoint pointerPoint = e.GetCurrentPoint(this);
        if (_selection.IsSelecting)
        {
            CompleteActiveSelection(e.Pointer);
            e.Handled = true;
            return;
        }

        bool isRightRelease =
            pointerPoint.Properties.PointerUpdateKind == PointerUpdateKind.RightButtonReleased ||
            e.InitialPressMouseButton == MouseButton.Right;

        if (isRightRelease && _bypassedMouseReportRightClick)
        {
            _bypassedMouseReportRightClick = false;
            e.Handled = true;
            return;
        }

        if (TryForwardMouseRelease(pointerPoint, e.KeyModifiers, buffer))
        {
            e.Handled = true;
            return;
        }

        if (e.Pointer.Captured == this)
        {
            e.Pointer.Capture(null);
        }

        if (isRightRelease)
        {
            e.Handled = true;
        }
    }

    private void CompleteActiveSelection(IPointer pointer)
    {
        if (pointer.Captured == this)
        {
            pointer.Capture(null);
        }

        _selection.EndSelection();
        InvalidateVisual();
        if (_options.CopyOnSelect && _selection.HasSelection)
        {
            RunObservedAsync(CopySelectionAsync);
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        IScreenBuffer? buffer = _screenBuffer;
        if (buffer is null)
        {
            return;
        }

        bool shiftHeld = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        if (!shiftHeld && TerminalKeyEncoder.IsMouseReportingActive(buffer.ActiveModes))
        {
            (int col, int row) = _metrics.HitTestCell(e.GetPosition(this), buffer.Columns, buffer.Rows);
            int buttonCode = e.Delta.Y >= 0 ? 64 : 65;
            EmitInput(TerminalKeyEncoder.EncodeMouseSgr(buttonCode, col + 1, row + 1, isRelease: false, e.KeyModifiers));
            e.Handled = true;
            return;
        }

        int lines = (int)Math.Round(e.Delta.Y * 3.0);
        if (lines != 0)
        {
            ScrollByLines(lines);
            e.Handled = true;
        }
    }

    private void HandleRightPointerPress()
    {
        _bypassedMouseReportRightClick = true;
        if (HasActiveSelection())
        {
            RunObservedAsync(CopyAndClearSelectionAsync);
            return;
        }

        if (_options.RightClickPaste)
        {
            RunObservedAsync(PasteFromClipboardAsync);
        }
    }

    private void HandleLeftPointerPress(Point position, int clickCount, KeyModifiers modifiers, IScreenBuffer buffer)
    {
        TerminalPoint target = HitTestAbsolutePoint(position, buffer);
        if (clickCount >= 3)
        {
            _selection.SelectLine(buffer, target.AbsoluteLine);
            if (_options.CopyOnSelect && _selection.HasSelection)
            {
                RunObservedAsync(CopySelectionAsync);
            }
        }
        else if (clickCount == 2)
        {
            _selection.SelectWord(buffer, target);
            if (_options.CopyOnSelect && _selection.HasSelection)
            {
                RunObservedAsync(CopySelectionAsync);
            }
        }
        else
        {
            SelectionMode mode = (modifiers & KeyModifiers.Alt) != 0 ? SelectionMode.Block : SelectionMode.Stream;
            _selection.StartSelection(target, mode);
        }

        InvalidateVisual();
    }

    private bool TryForwardMousePress(PointerPoint pointerPoint, KeyModifiers modifiers, IScreenBuffer buffer)
    {
        if ((modifiers & KeyModifiers.Shift) != 0 || !TerminalKeyEncoder.IsMouseReportingActive(buffer.ActiveModes))
        {
            return false;
        }

        int buttonCode = GetPressedMouseButtonCode(pointerPoint.Properties);
        if (buttonCode < 0)
        {
            return false;
        }

        (int col, int row) = _metrics.HitTestCell(pointerPoint.Position, buffer.Columns, buffer.Rows);
        EmitInput(TerminalKeyEncoder.EncodeMouseSgr(buttonCode, col + 1, row + 1, isRelease: false, modifiers));
        return true;
    }

    private bool TryForwardMouseMove(PointerPoint pointerPoint, KeyModifiers modifiers, IScreenBuffer buffer)
    {
        TerminalModeFlags modes = buffer.ActiveModes;
        if ((modifiers & KeyModifiers.Shift) != 0)
        {
            return false;
        }

        bool anyEvent = (modes & TerminalModeFlags.MouseAnyEvent) != 0;
        bool buttonEvent = (modes & TerminalModeFlags.MouseButtonEvent) != 0;
        if (!anyEvent && !buttonEvent)
        {
            return false;
        }

        int pressedButton = GetPressedMouseButtonCode(pointerPoint.Properties);
        if (!anyEvent && pressedButton < 0)
        {
            return false;
        }

        int motionCode = (pressedButton < 0 ? 3 : pressedButton) | 32;
        (int col, int row) = _metrics.HitTestCell(pointerPoint.Position, buffer.Columns, buffer.Rows);
        EmitInput(TerminalKeyEncoder.EncodeMouseSgr(motionCode, col + 1, row + 1, isRelease: false, modifiers));
        return true;
    }

    private bool TryForwardMouseRelease(PointerPoint pointerPoint, KeyModifiers modifiers, IScreenBuffer buffer)
    {
        if ((modifiers & KeyModifiers.Shift) != 0 || !TerminalKeyEncoder.IsMouseReportingActive(buffer.ActiveModes))
        {
            return false;
        }

        int buttonCode = pointerPoint.Properties.PointerUpdateKind switch
        {
            PointerUpdateKind.LeftButtonReleased => 0,
            PointerUpdateKind.MiddleButtonReleased => 1,
            PointerUpdateKind.RightButtonReleased => 2,
            _ => -1,
        };

        if (buttonCode < 0)
        {
            return false;
        }

        (int col, int row) = _metrics.HitTestCell(pointerPoint.Position, buffer.Columns, buffer.Rows);
        EmitInput(TerminalKeyEncoder.EncodeMouseSgr(buttonCode, col + 1, row + 1, isRelease: true, modifiers));
        return true;
    }

    private TerminalPoint HitTestAbsolutePoint(Point position, IScreenBuffer buffer)
    {
        (int col, int row) = _metrics.HitTestCell(position, buffer.Columns, buffer.Rows);
        long absoluteLine = Math.Clamp(GetTopVisibleAbsoluteLine() + row, 0, Math.Max(0, buffer.TotalLines - 1));
        return new TerminalPoint(absoluteLine, col);
    }

    private static int GetPressedMouseButtonCode(PointerPointProperties properties)
    {
        if (properties.IsLeftButtonPressed)
        {
            return 0;
        }

        if (properties.IsMiddleButtonPressed)
        {
            return 1;
        }

        if (properties.IsRightButtonPressed)
        {
            return 2;
        }

        return -1;
    }
}
