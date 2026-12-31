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
using OmniXterm.Terminal.Core.Highlighting;
using OmniXterm.Terminal.Core.Parsing;
using OmniXterm.UI.Controls.Terminal;
using Xunit;

namespace OmniXterm.UiTests;

public sealed class TerminalQaRenderingAndKeyboardTests
{
    [Theory]
    [InlineData(1.0, 10.0)]
    [InlineData(1.25, 12.0)]
    [InlineData(1.5, 14.0)]
    [InlineData(2.0, 18.0)]
    public void TerminalCellMetrics_Snaps_Grid_Across_FontSizes_And_HiDpi(double dpiScale, double fontSize)
    {
        double rawWidth = (fontSize * 0.6) + 0.13;
        double rawHeight = (fontSize * 1.25) + 0.27;
        double rawBaseline = fontSize * 0.98;

        TerminalCellMetrics metrics = TerminalCellMetrics.CreateFromRaw(
            rawWidth,
            rawHeight,
            rawBaseline,
            fontSize,
            dpiScale);

        Assert.Equal(dpiScale, metrics.DpiScale);
        Assert.Equal(Math.Round(metrics.CellWidth * dpiScale), metrics.CellWidth * dpiScale, precision: 6);
        Assert.Equal(Math.Round(metrics.CellHeight * dpiScale), metrics.CellHeight * dpiScale, precision: 6);
        Assert.True(metrics.PhysicalCellWidthPx >= 1);
        Assert.True(metrics.PhysicalCellHeightPx >= 1);
        Assert.True(metrics.StrokeThickness * dpiScale >= 1.0 - 1e-6);
    }

    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    public void TerminalControl_Renders_Mixed_Wide_Cjk_TrueColor_And_Toggles_Ligatures_At_HiDpi(double dpiScale)
    {
        using var buffer = new TerminalScreenBuffer(columns: 80, rows: 24);
        var parser = new VtTerminalParser(buffer);
        var highlightEngine = new RegexTerminalHighlightEngine(HighlightProfile.AllBuiltIn);

        string vtStream =
            "\x1b[38;2;240;80;120m\x1b[48;2;12;24;36m日本語テスト ASCII => !== >= 中文測試\r\n" +
            "\x1b[1;3;4mWARN 192.168.1.10 -> 10.0.0.1 === <=>\x1b[0m\r\n" +
            "\x1b[5 qWide: 漢字とLatin混在 12345\r\n";
        parser.Feed(Encoding.UTF8.GetBytes(vtStream));

        var control = new TerminalControl
        {
            Width = 640,
            Height = 360,
            ScreenBuffer = buffer,
            HighlightEngine = highlightEngine,
            DpiScaleOverride = dpiScale,
            Options = new TerminalViewOptions(EnableLigatures: true, DefaultCursorStyle: CursorStyle.SteadyBar),
        };

        var window = new Window { Width = 640, Height = 360, Content = control };
        window.Show();

        WriteableBitmap? frameWithLigatures = window.CaptureRenderedFrame();
        Assert.NotNull(frameWithLigatures);
        Assert.True(frameWithLigatures!.PixelSize.Width > 0);
        Assert.True(frameWithLigatures.PixelSize.Height > 0);
        Assert.Equal(dpiScale, control.Metrics.DpiScale);

        // Toggle ligatures off and hide cursor, then switch to alt screen and back
        control.Options = control.Options with { EnableLigatures = false };
        parser.Feed("\x1b[?25l\x1b[?1049hAltScreen 日本語\x1b[?1049l\x1b[?25h"u8);
        Dispatcher.UIThread.RunJobs();

        WriteableBitmap? frameWithoutLigatures = window.CaptureRenderedFrame();
        Assert.NotNull(frameWithoutLigatures);
        Assert.Equal(Math.Round(control.Metrics.CellWidth * dpiScale), control.Metrics.CellWidth * dpiScale, precision: 6);

        window.Close();
    }

    [AvaloniaFact]
    public void CtrlC_Copies_When_Selection_Active_And_Sends_Etx_When_No_Selection()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var parser = new VtTerminalParser(buffer);
        parser.Feed("CopyTarget Remaining"u8);

        var clipboard = new InMemoryTerminalClipboard();
        var received = new List<string>();
        var control = new TerminalControl
        {
            ScreenBuffer = buffer,
            Clipboard = clipboard,
            Options = new TerminalViewOptions(CopyOnSelect: false),
            Width = 640,
            Height = 360,
        };
        control.InputGenerated += data => received.Add(Encoding.UTF8.GetString(data.Span));

        var window = new Window { Width = 640, Height = 360, Content = control };
        window.Show();
        control.Focus();

        Point start = CellCenter(control.Metrics, 0, 0);
        Point end = CellCenter(control.Metrics, 9, 0);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end);
        window.MouseUp(end, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.NotNull(control.CurrentSelection);
        Assert.False(control.CurrentSelection!.Value.IsEmpty);
        Assert.Equal("CopyTarget", buffer.ExtractText(control.CurrentSelection!.Value));

        // Ctrl+C with active selection must copy text and NOT send 0x03
        window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();

        Assert.Empty(received);
        Assert.Equal(1, clipboard.SetCalls);
        Assert.Equal("CopyTarget", clipboard.Text);

        // Clear selection via single click without drag, then Ctrl+C must send 0x03
        Point clearPt = CellCenter(control.Metrics, 15, 0);
        window.MouseDown(clearPt, MouseButton.Left);
        window.MouseUp(clearPt, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(1, clipboard.SetCalls);
        Assert.Single(received);
        Assert.Equal("\x03", received[0]);

        window.Close();
    }

    [AvaloniaFact]
    public void CtrlShiftV_Pastes_SingleLine_Directly_And_Guards_MultiLine()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var clipboard = new InMemoryTerminalClipboard { Text = "echo hello" };
        var confirmer = new StubMultiLinePasteConfirmer { Approve = false };
        var received = new List<string>();
        var control = new TerminalControl
        {
            ScreenBuffer = buffer,
            Clipboard = clipboard,
            MultiLinePasteConfirmer = confirmer,
            Options = new TerminalViewOptions(ConfirmMultiLinePaste: true),
            Width = 640,
            Height = 360,
        };
        control.InputGenerated += data => received.Add(Encoding.UTF8.GetString(data.Span));

        var window = new Window { Width = 640, Height = 360, Content = control };
        window.Show();
        control.Focus();

        window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control | RawInputModifiers.Shift);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(0, confirmer.CallCount);
        Assert.Single(received);
        Assert.Equal("echo hello", received[0]);

        clipboard.Text = "cmd1\ncmd2";
        window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control | RawInputModifiers.Shift);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(1, confirmer.CallCount);
        Assert.Equal(2, confirmer.LastLineCount);
        Assert.Single(received);

        confirmer.Approve = true;
        window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control | RawInputModifiers.Shift);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(2, confirmer.CallCount);
        Assert.Equal(2, received.Count);
        Assert.Equal("cmd1\rcmd2", received[1]);

        window.Close();
    }

    [AvaloniaFact]
    public void Arrow_Keys_Switch_Between_Normal_And_Decckm_Application_Modes()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var parser = new VtTerminalParser(buffer);
        var received = new List<string>();
        var control = new TerminalControl { ScreenBuffer = buffer, Width = 640, Height = 360 };
        control.InputGenerated += data => received.Add(Encoding.UTF8.GetString(data.Span));

        var window = new Window { Width = 640, Height = 360, Content = control };
        window.Show();
        control.Focus();

        window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);

        parser.Feed("\x1b[?1h"u8);
        window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);

        parser.Feed("\x1b[?1l"u8);
        window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);

        Assert.Equal(
            ["\x1b[A", "\x1b[B", "\x1b[C", "\x1b[D", "\x1bOA", "\x1bOB", "\x1bOC", "\x1bOD", "\x1b[A", "\x1b[D"],
            received);

        window.Close();
    }

    [AvaloniaFact]
    public void Alt_Key_Combinations_Send_Escape_Prefixed_Bytes()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var received = new List<string>();
        var control = new TerminalControl { ScreenBuffer = buffer, Width = 640, Height = 360 };
        control.InputGenerated += data => received.Add(Encoding.UTF8.GetString(data.Span));

        var window = new Window { Width = 640, Height = 360, Content = control };
        window.Show();
        control.Focus();

        window.KeyPressQwerty(PhysicalKey.B, RawInputModifiers.Alt);
        window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Alt);
        window.KeyPressQwerty(PhysicalKey.X, RawInputModifiers.Alt);

        Assert.Equal(["\u001bb", "\u001bf", "\u001bx"], received);

        window.Close();
    }

    private static Point CellCenter(TerminalCellMetrics metrics, int col, int row)
    {
        Point origin = metrics.GetCellOrigin(col, row);
        return new Point(origin.X + (metrics.CellWidth * 0.5), origin.Y + (metrics.CellHeight * 0.5));
    }
}
