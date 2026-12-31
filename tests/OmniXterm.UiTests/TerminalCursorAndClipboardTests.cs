using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Buffer;
using OmniXterm.Terminal.Core.Parsing;
using OmniXterm.UI.Controls.Terminal;
using Xunit;

namespace OmniXterm.UiTests;

public sealed class TerminalCursorAndClipboardTests
{
    [AvaloniaFact]
    public void Dectcem_And_Decscusr_Control_Cursor_Visibility_And_Shapes()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var parser = new VtTerminalParser(buffer);
        var control = new TerminalControl { ScreenBuffer = buffer, Width = 640, Height = 360 };
        var window = ShowFocusedWindow(control);

        try
        {
            parser.Feed("PS C:\\> "u8);
            control.NotifyBufferUpdated();
            Assert.True(control.IsCursorVisibleInBuffer);
            Assert.True(control.IsCursorRendered);
            Assert.Equal(8, buffer.CursorX);

            parser.Feed("\x1b[?25l"u8);
            control.NotifyBufferUpdated();
            Assert.False(control.IsCursorVisibleInBuffer);
            Assert.False(control.IsCursorRendered);

            parser.Feed("\x1b[?25h"u8);
            control.NotifyBufferUpdated();
            Assert.True(control.IsCursorVisibleInBuffer);
            Assert.True(control.IsCursorRendered);
            Assert.True(control.IsCursorBlinkPhaseVisible);

            AssertDecscusrStyleRenders(window, control, parser, "\x1b[2 q", CursorStyle.SteadyBlock);
            AssertDecscusrStyleRenders(window, control, parser, "\x1b[4 q", CursorStyle.SteadyUnderline);
            AssertDecscusrStyleRenders(window, control, parser, "\x1b[6 q", CursorStyle.SteadyBar);
            AssertDecscusrStyleRenders(window, control, parser, "\x1b[5 q", CursorStyle.BlinkingBar);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Typing_Recovers_Primary_Cursor_Visibility_Without_Overriding_AltScreen()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var parser = new VtTerminalParser(buffer);
        var control = new TerminalControl { ScreenBuffer = buffer, Width = 640, Height = 360 };
        var window = ShowFocusedWindow(control);

        try
        {
            parser.Feed("PS C:\\> \x1b[?25l"u8);
            control.NotifyBufferUpdated();
            Assert.False(control.IsCursorRendered);

            window.KeyTextInput("x");
            Dispatcher.UIThread.RunJobs();
            Assert.True(control.IsCursorRendered);
            Assert.True(control.IsCursorBlinkPhaseVisible);

            parser.Feed("\x1b[?25l"u8);
            control.NotifyBufferUpdated();
            Assert.False(control.IsCursorRendered);

            parser.Feed("\x1b[?1049h\x1b[?25l"u8);
            control.NotifyBufferUpdated();
            window.KeyTextInput("j");
            Dispatcher.UIThread.RunJobs();
            Assert.False(control.IsCursorRendered);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void RightClick_Copies_Clears_Selection_Stripping_Trailing_Spaces_Then_Pastes_With_Guards()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var parser = new VtTerminalParser(buffer);
        parser.Feed("\x1b[44mHello     \x1b[0m\r\n\x1b[44mWorld   \x1b[0m"u8);

        var clipboard = new InMemoryTerminalClipboard();
        var confirmer = new StubMultiLinePasteConfirmer { Approve = false };
        var received = new List<string>();
        var control = CreateTerminalControl(buffer, clipboard, confirmer, received);
        var window = ShowFocusedWindow(control);

        try
        {
            Point end = DragSelectCells(window, control, 0, 0, 20, 1);
            RightClick(window, end);

            Assert.Equal("Hello\nWorld", clipboard.Text);
            Assert.Null(control.CurrentSelection);
            Assert.Empty(received);

            parser.Feed("\x1b[?2004h"u8);
            RightClick(window, end);
            Assert.Equal(1, confirmer.CallCount);
            Assert.Equal(2, confirmer.LastLineCount);
            Assert.Empty(received);

            confirmer.Approve = true;
            RightClick(window, end);
            Assert.Single(received);
            Assert.Equal("\x1b[200~Hello\rWorld\x1b[201~", received[0]);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Shift_Selection_And_Shift_RightClick_Bypass_Mouse_Reporting_Modes()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var parser = new VtTerminalParser(buffer);
        parser.Feed("BypassTarget   \x1b[?1000h\x1b[?1002h\x1b[?1003h\x1b[?1006h"u8);

        var clipboard = new InMemoryTerminalClipboard();
        var received = new List<string>();
        var control = CreateTerminalControl(buffer, clipboard, confirmer: null, received);
        var window = ShowFocusedWindow(control);

        try
        {
            Point start = CellCenter(control.Metrics, 0, 0);
            Point end = CellCenter(control.Metrics, 14, 0);

            window.MouseDown(start, MouseButton.Left, RawInputModifiers.Shift);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(received);
            Assert.NotNull(control.CurrentSelection);

            RightClick(window, end, RawInputModifiers.Shift, RawInputModifiers.None);
            Assert.Empty(received);
            Assert.Null(control.CurrentSelection);
            Assert.Equal("BypassTarget", clipboard.Text);

            RightClick(window, end, RawInputModifiers.Shift, RawInputModifiers.Shift);
            Assert.Single(received);
            Assert.Equal("BypassTarget", received[0]);

            // Shift+RightClick without release inside control must NOT suppress next normal right-click release report
            window.MouseDown(end, MouseButton.Right, RawInputModifiers.Shift);
            Dispatcher.UIThread.RunJobs();
            received.Clear();

            RightClick(window, end, RawInputModifiers.None, RawInputModifiers.None);
            Assert.Equal(2, received.Count);
            Assert.EndsWith("M", received[0], StringComparison.Ordinal);
            Assert.EndsWith("m", received[1], StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void CtrlInsert_ShiftInsert_And_CopyOnSelect_Strip_Trailing_Spaces()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var parser = new VtTerminalParser(buffer);
        parser.Feed("\x1b[42mShortcutText    \x1b[0m"u8);

        var clipboard = new InMemoryTerminalClipboard();
        var received = new List<string>();
        var control = CreateTerminalControl(buffer, clipboard, confirmer: null, received);
        control.Options = new TerminalViewOptions(CopyOnSelect: false);
        var window = ShowFocusedWindow(control);

        try
        {
            DragSelectCells(window, control, 0, 0, 15, 0);
            window.KeyPressQwerty(PhysicalKey.Insert, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("ShortcutText", clipboard.Text);

            window.KeyPressQwerty(PhysicalKey.Insert, RawInputModifiers.Shift);
            Dispatcher.UIThread.RunJobs();
            Assert.Single(received);
            Assert.Equal("ShortcutText", received[0]);

            clipboard.Text = null;
            control.Options = control.Options with { CopyOnSelect = true };
            DragSelectCells(window, control, 0, 0, 15, 0);
            Assert.Equal("ShortcutText", clipboard.Text);
        }
        finally
        {
            window.Close();
        }
    }

    private static Window ShowFocusedWindow(TerminalControl control)
    {
        var window = new Window { Width = 640, Height = 360, Content = control };
        window.Show();
        control.Focus();
        return window;
    }

    private static TerminalControl CreateTerminalControl(
        IScreenBuffer buffer,
        ITerminalClipboard clipboard,
        IMultiLinePasteConfirmer? confirmer,
        List<string> received)
    {
        var control = new TerminalControl
        {
            ScreenBuffer = buffer,
            Clipboard = clipboard,
            MultiLinePasteConfirmer = confirmer,
            Width = 640,
            Height = 360,
        };
        control.InputGenerated += data => received.Add(Encoding.UTF8.GetString(data.Span));
        return control;
    }

    private static void AssertDecscusrStyleRenders(
        Window window,
        TerminalControl control,
        VtTerminalParser parser,
        string sequence,
        CursorStyle expected)
    {
        parser.Feed(Encoding.ASCII.GetBytes(sequence));
        control.NotifyBufferUpdated();
        Assert.Equal(expected, control.EffectiveCursorStyle);
        WriteableBitmap? frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
    }

    private static Point DragSelectCells(
        Window window,
        TerminalControl control,
        int startCol,
        int startRow,
        int endCol,
        int endRow)
    {
        Point start = CellCenter(control.Metrics, startCol, startRow);
        Point end = CellCenter(control.Metrics, endCol, endRow);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end);
        window.MouseUp(end, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        return end;
    }

    private static void RightClick(
        Window window,
        Point point,
        RawInputModifiers downMods = RawInputModifiers.None,
        RawInputModifiers upMods = RawInputModifiers.None)
    {
        window.MouseDown(point, MouseButton.Right, downMods);
        window.MouseUp(point, MouseButton.Right, upMods);
        Dispatcher.UIThread.RunJobs();
    }

    private static Point CellCenter(TerminalCellMetrics metrics, int col, int row)
    {
        Point origin = metrics.GetCellOrigin(col, row);
        return new Point(origin.X + (metrics.CellWidth * 0.5), origin.Y + (metrics.CellHeight * 0.5));
    }
}
