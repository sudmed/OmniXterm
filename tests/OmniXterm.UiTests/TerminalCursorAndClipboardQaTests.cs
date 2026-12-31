using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using OmniXterm.Contracts.Terminal;
using OmniXterm.UI.Controls.Terminal;
using Xunit;

namespace OmniXterm.UiTests;

public sealed class TerminalCursorAndClipboardQaTests
{
    [AvaloniaFact]
    public async Task Live_Pty_Dectcem_Decscusr_All_Styles_KeyDown_Recovery_And_HighContrast()
    {
        await using var host = new TerminalHostView();
        var session = new FakePtySession();
        await host.SessionController.AttachAndStartAsync(session);

        TerminalControl control = host.TerminalControl;
        control.Options = new TerminalViewOptions(DefaultCursorStyle: CursorStyle.BlinkingBlock);
        Window window = ShowFocusedWindow(host);

        try
        {
            VerifyLiveDectcemAndKeyDownRecovery(window, session, control);
            VerifyAllDecscusrStyles(window, session, control);

            session.EmitOutput("\x1b[48;2;255;255;255mW");
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(window.CaptureRenderedFrame());
            AssertHighContrastCursorColors();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RightClick_Copy_Handled_And_Paste_Into_Active_PtySession_With_Bracketed_And_MultiLine_Guard()
    {
        await using var host = new TerminalHostView();
        var session = new FakePtySession();
        await host.SessionController.AttachAndStartAsync(session);

        var clipboard = new InMemoryTerminalClipboard();
        var confirmer = new StubMultiLinePasteConfirmer { Approve = false };
        TerminalControl control = host.TerminalControl;
        control.Clipboard = clipboard;
        control.MultiLinePasteConfirmer = confirmer;

        var leakCounter = new RightClickLeakCounter();
        Border wrapper = leakCounter.Wrap(host);
        Window window = ShowFocusedWindow(wrapper, control);

        try
        {
            session.EmitOutput("\x1b[44mLineOne    \x1b[0m\r\n\x1b[44mLineTwo   \x1b[0m");
            Dispatcher.UIThread.RunJobs();

            Point end = DragSelectCells(window, control, 0, 0, 20, 1);
            RightClick(window, end);

            Assert.Equal("LineOne\nLineTwo", clipboard.Text);
            Assert.Null(control.CurrentSelection);
            Assert.Equal(0, leakCounter.PressLeaks);
            Assert.Equal(0, leakCounter.ReleaseLeaks);
            Assert.Equal(string.Empty, session.GetWrittenUtf8());

            session.EmitOutput("\x1b[?2004h");
            Dispatcher.UIThread.RunJobs();

            RightClick(window, end);
            Assert.Equal(1, confirmer.CallCount);
            Assert.Equal(2, confirmer.LastLineCount);
            Assert.Equal(string.Empty, session.GetWrittenUtf8());

            confirmer.Approve = true;
            RightClick(window, end);
            Assert.Equal(2, confirmer.CallCount);
            Assert.Equal("\x1b[200~LineOne\rLineTwo\x1b[201~", session.GetWrittenUtf8());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task All_Clipboard_Shortcuts_And_CopyOnSelect_Work_With_Trimming_And_Bracketed_Paste()
    {
        await using var host = new TerminalHostView();
        var session = new FakePtySession();
        await host.SessionController.AttachAndStartAsync(session);

        var clipboard = new InMemoryTerminalClipboard();
        TerminalControl control = host.TerminalControl;
        control.Clipboard = clipboard;
        control.Options = new TerminalViewOptions(CopyOnSelect: false);
        Window window = ShowFocusedWindow(host, control);

        try
        {
            session.EmitOutput("CopyTrim    \r\nSecondRow   \x1b[?2004h");
            Dispatcher.UIThread.RunJobs();

            DragSelectCells(window, control, 0, 0, 11, 0);
            Assert.Equal(0, clipboard.SetCalls);

            window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("CopyTrim", clipboard.Text);

            window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control | RawInputModifiers.Shift);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("\x1b[200~CopyTrim\x1b[201~", session.GetWrittenUtf8());

            clipboard.Text = null;
            DragSelectCells(window, control, 0, 1, 11, 1);
            window.KeyPressQwerty(PhysicalKey.Insert, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("SecondRow", clipboard.Text);

            window.KeyPressQwerty(PhysicalKey.Insert, RawInputModifiers.Shift);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("\x1b[200~CopyTrim\x1b[201~\x1b[200~SecondRow\x1b[201~", session.GetWrittenUtf8());

            clipboard.Text = null;
            control.Options = control.Options with { CopyOnSelect = true };
            DragSelectCells(window, control, 0, 0, 11, 0);
            Assert.Equal("CopyTrim", clipboard.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task MouseReporting_Forwards_Normal_Clicks_And_Motion_While_Shift_Bypasses_For_Local_Copy_Paste()
    {
        await using var host = new TerminalHostView();
        var session = new FakePtySession();
        await host.SessionController.AttachAndStartAsync(session);

        var clipboard = new InMemoryTerminalClipboard { Text = "EXISTING" };
        TerminalControl control = host.TerminalControl;
        control.Clipboard = clipboard;
        Window window = ShowFocusedWindow(host, control);

        try
        {
            session.EmitOutput("BypassText   \x1b[?1000h\x1b[?1002h\x1b[?1003h\x1b[?1006h");
            Dispatcher.UIThread.RunJobs();

            Point p0 = CellCenter(control, 0, 0);
            Point p1 = CellCenter(control, 4, 0);
            Point pEnd = CellCenter(control, 12, 0);

            AssertNormalMouseReportsForwarded(window, session, control, p0, p1);
            AssertShiftBypassSelectionCopyPaste(window, session, control, clipboard, p0, pEnd);

            int chunksAfterPaste = session.WrittenChunks.Count;
            window.MouseDown(pEnd, MouseButton.Right, RawInputModifiers.Shift);
            Dispatcher.UIThread.RunJobs();

            int chunksBeforeNormalRight = session.WrittenChunks.Count;
            RightClick(window, p1);
            string resumed = string.Concat(session.WrittenChunks.Skip(chunksBeforeNormalRight).Select(Encoding.UTF8.GetString));
            Assert.Contains("\x1b[<2;5;1M", resumed, StringComparison.Ordinal);
            Assert.Contains("\x1b[<2;5;1m", resumed, StringComparison.Ordinal);
            Assert.True(chunksBeforeNormalRight >= chunksAfterPaste);
        }
        finally
        {
            window.Close();
        }
    }

    private static void VerifyLiveDectcemAndKeyDownRecovery(
        Window window,
        FakePtySession session,
        TerminalControl control)
    {
        session.EmitOutput("PS> ");
        Dispatcher.UIThread.RunJobs();
        Assert.True(control.IsCursorVisibleInBuffer);
        Assert.True(control.IsCursorRendered);

        session.EmitOutput("\x1b[?25l");
        Dispatcher.UIThread.RunJobs();
        Assert.False(control.IsCursorVisibleInBuffer);
        Assert.False(control.IsCursorRendered);

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.True(control.IsCursorRendered);
        Assert.True(control.IsCursorBlinkPhaseVisible);

        session.EmitOutput("\x1b[?25l\x1b[?25h");
        Dispatcher.UIThread.RunJobs();
        Assert.True(control.IsCursorVisibleInBuffer);
        Assert.True(control.IsCursorRendered);
    }

    private static void VerifyAllDecscusrStyles(Window window, FakePtySession session, TerminalControl control)
    {
        AssertDecscusr(window, session, control, "\x1b[1 q", CursorStyle.BlinkingBlock);
        AssertDecscusr(window, session, control, "\x1b[2 q", CursorStyle.SteadyBlock);
        AssertDecscusr(window, session, control, "\x1b[3 q", CursorStyle.BlinkingUnderline);
        AssertDecscusr(window, session, control, "\x1b[4 q", CursorStyle.SteadyUnderline);
        AssertDecscusr(window, session, control, "\x1b[5 q", CursorStyle.BlinkingBar);
        AssertDecscusr(window, session, control, "\x1b[6 q", CursorStyle.SteadyBar);
        AssertDecscusr(window, session, control, "\x1b[0 q", CursorStyle.BlinkingBlock);
    }

    private static void AssertHighContrastCursorColors()
    {
        var palette = new TerminalPalette();
        palette.ResolveHighContrastCursorColors(Colors.White, out Color onWhiteFill, out Color onWhiteFg);
        palette.ResolveHighContrastCursorColors(Color.FromRgb(0x1E, 0x1E, 0x1E), out Color onDarkFill, out _);
        Assert.NotEqual(Colors.White, onWhiteFill);
        Assert.NotEqual(onWhiteFill, onWhiteFg);
        Assert.NotEqual(Color.FromRgb(0x1E, 0x1E, 0x1E), onDarkFill);
    }

    private static void AssertNormalMouseReportsForwarded(
        Window window,
        FakePtySession session,
        TerminalControl control,
        Point p0,
        Point p1)
    {
        window.MouseDown(p0, MouseButton.Left);
        window.MouseMove(p1, RawInputModifiers.LeftMouseButton);
        window.MouseUp(p1, MouseButton.Left);
        RightClick(window, p1);

        string reports = session.GetWrittenUtf8();
        Assert.Contains("\x1b[<0;1;1M", reports, StringComparison.Ordinal);
        Assert.Contains("\x1b[<32;5;1M", reports, StringComparison.Ordinal);
        Assert.Contains("\x1b[<0;5;1m", reports, StringComparison.Ordinal);
        Assert.Contains("\x1b[<2;5;1M", reports, StringComparison.Ordinal);
        Assert.Contains("\x1b[<2;5;1m", reports, StringComparison.Ordinal);
        Assert.Null(control.CurrentSelection);
    }

    private static void AssertShiftBypassSelectionCopyPaste(
        Window window,
        FakePtySession session,
        TerminalControl control,
        InMemoryTerminalClipboard clipboard,
        Point p0,
        Point pEnd)
    {
        int chunksBeforeShift = session.WrittenChunks.Count;

        window.MouseDown(p0, MouseButton.Left, RawInputModifiers.Shift);
        window.MouseMove(pEnd, RawInputModifiers.LeftMouseButton);
        window.MouseUp(pEnd, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(chunksBeforeShift, session.WrittenChunks.Count);
        Assert.NotNull(control.CurrentSelection);

        RightClick(window, pEnd, RawInputModifiers.Shift, RawInputModifiers.None);
        Assert.Equal(chunksBeforeShift, session.WrittenChunks.Count);
        Assert.Null(control.CurrentSelection);
        Assert.Equal("BypassText", clipboard.Text);

        RightClick(window, pEnd, RawInputModifiers.Shift, RawInputModifiers.Shift);
        Assert.Equal(chunksBeforeShift + 1, session.WrittenChunks.Count);
        Assert.Equal("BypassText", Encoding.UTF8.GetString(session.WrittenChunks[^1]));
    }

    private static Window ShowFocusedWindow(Control content, TerminalControl? focusTarget = null)
    {
        var window = new Window { Width = 640, Height = 360, Content = content };
        window.Show();
        (focusTarget ?? (content as TerminalHostView)?.TerminalControl)?.Focus();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static void AssertDecscusr(Window window, FakePtySession session, TerminalControl control, string seq, CursorStyle expected)
    {
        session.EmitOutput(seq);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(expected, control.EffectiveCursorStyle);
        WriteableBitmap? frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
    }

    private static Point DragSelectCells(Window window, TerminalControl control, int c0, int r0, int c1, int r1)
    {
        Point start = CellCenter(control, c0, r0);
        Point end = CellCenter(control, c1, r1);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        return end;
    }

    private static void RightClick(Window window, Point point, RawInputModifiers down = RawInputModifiers.None, RawInputModifiers up = RawInputModifiers.None)
    {
        window.MouseDown(point, MouseButton.Right, down);
        window.MouseUp(point, MouseButton.Right, up);
        Dispatcher.UIThread.RunJobs();
    }

    private static Point CellCenter(TerminalControl control, int col, int row)
    {
        Point origin = control.Metrics.GetCellOrigin(col, row);
        return new Point(origin.X + (control.Metrics.CellWidth * 0.5), origin.Y + (control.Metrics.CellHeight * 0.5));
    }

    private sealed class RightClickLeakCounter
    {
        public int PressLeaks { get; private set; }

        public int ReleaseLeaks { get; private set; }

        public Border Wrap(Control child)
        {
            var border = new Border { Child = child };
            border.PointerPressed += (_, e) => PressLeaks += e.GetCurrentPoint(border).Properties.IsRightButtonPressed ? 1 : 0;
            border.PointerReleased += (_, e) => ReleaseLeaks += e.InitialPressMouseButton == MouseButton.Right ? 1 : 0;
            return border;
        }
    }
}
