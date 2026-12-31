using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Buffer;
using OmniXterm.Terminal.Core.Parsing;
using OmniXterm.UI.Controls.Terminal;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.Views;
using Xunit;

namespace OmniXterm.UiTests;

public sealed class TerminalQaSelectionPasteSearchTests
{
    [AvaloniaFact]
    public void Mouse_DoubleClick_Selects_Word_And_TripleClick_Selects_Line()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var parser = new VtTerminalParser(buffer);
        parser.Feed("alpha beta_word gamma\r\nsecond full line"u8);

        var clipboard = new InMemoryTerminalClipboard();
        var control = new TerminalControl
        {
            ScreenBuffer = buffer,
            Clipboard = clipboard,
            Options = new TerminalViewOptions(CopyOnSelect: true),
            Width = 640,
            Height = 360,
        };

        var window = new Window { Width = 640, Height = 360, Content = control };
        window.Show();

        Point wordPt = CellCenter(control.Metrics, 9, 0);
        window.MouseDown(wordPt, MouseButton.Left);
        window.MouseUp(wordPt, MouseButton.Left);
        window.MouseDown(wordPt, MouseButton.Left);
        window.MouseUp(wordPt, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.NotNull(control.CurrentSelection);
        Assert.Equal("beta_word", clipboard.Text);

        Point linePt = CellCenter(control.Metrics, 4, 1);
        window.MouseDown(linePt, MouseButton.Left);
        window.MouseUp(linePt, MouseButton.Left);
        window.MouseDown(linePt, MouseButton.Left);
        window.MouseUp(linePt, MouseButton.Left);
        window.MouseDown(linePt, MouseButton.Left);
        window.MouseUp(linePt, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.NotNull(control.CurrentSelection);
        Assert.Equal("second full line", clipboard.Text);

        window.Close();
    }

    [AvaloniaFact]
    public void Mouse_AltDrag_Creates_Block_Selection()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var parser = new VtTerminalParser(buffer);
        parser.Feed("123456\r\nabcdef\r\nABCDEF"u8);

        var clipboard = new InMemoryTerminalClipboard();
        var control = new TerminalControl
        {
            ScreenBuffer = buffer,
            Clipboard = clipboard,
            Options = new TerminalViewOptions(CopyOnSelect: true),
            Width = 640,
            Height = 360,
        };

        var window = new Window { Width = 640, Height = 360, Content = control };
        window.Show();

        Point start = CellCenter(control.Metrics, 1, 0);
        Point end = CellCenter(control.Metrics, 3, 2);
        window.MouseDown(start, MouseButton.Left, RawInputModifiers.Alt);
        window.MouseMove(end, RawInputModifiers.Alt);
        window.MouseUp(end, MouseButton.Left, RawInputModifiers.Alt);
        Dispatcher.UIThread.RunJobs();

        Assert.NotNull(control.CurrentSelection);
        Assert.Equal(OmniXterm.Contracts.Terminal.SelectionMode.Block, control.CurrentSelection!.Value.Mode);
        Assert.Equal("234\nbcd\nBCD", clipboard.Text?.Replace("\r\n", "\n", StringComparison.Ordinal));

        window.Close();
    }

    [AvaloniaFact]
    public void Sgr1006_Mouse_Tracking_Encodes_Right_Middle_Wheel_And_Drag_Without_Paste()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var parser = new VtTerminalParser(buffer);
        parser.Feed("\x1b[?1002h\x1b[?1006h"u8);

        var clipboard = new InMemoryTerminalClipboard { Text = "should-not-paste" };
        var received = new List<string>();
        var control = new TerminalControl
        {
            ScreenBuffer = buffer,
            Clipboard = clipboard,
            Options = new TerminalViewOptions(RightClickPaste: true),
            Width = 640,
            Height = 360,
        };
        control.InputGenerated += data => received.Add(Encoding.UTF8.GetString(data.Span));

        var window = new Window { Width = 640, Height = 360, Content = control };
        window.Show();

        Point pt = CellCenter(control.Metrics, 4, 2);
        Point dragPt = CellCenter(control.Metrics, 6, 2);

        window.MouseDown(pt, MouseButton.Right);
        window.MouseUp(pt, MouseButton.Right);
        window.MouseDown(pt, MouseButton.Middle);
        window.MouseUp(pt, MouseButton.Middle);
        window.MouseWheel(pt, new Vector(0, 1));
        window.MouseWheel(pt, new Vector(0, -1));
        window.MouseDown(pt, MouseButton.Left);
        window.MouseMove(dragPt, RawInputModifiers.LeftMouseButton);
        window.MouseUp(dragPt, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(
            [
                "\x1b[<2;5;3M",
                "\x1b[<2;5;3m",
                "\x1b[<1;5;3M",
                "\x1b[<1;5;3m",
                "\x1b[<64;5;3M",
                "\x1b[<65;5;3M",
                "\x1b[<0;5;3M",
                "\x1b[<32;7;3M",
                "\x1b[<0;7;3m",
            ],
            received);
        Assert.Null(control.CurrentSelection);

        window.Close();
    }

    [AvaloniaFact]
    public async Task MultiLine_Paste_Sends_Unwrapped_When_Bracketed_Off_And_Bypasses_When_Guard_Disabled()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var clipboard = new InMemoryTerminalClipboard { Text = "first\rsecond" };
        var confirmer = new StubMultiLinePasteConfirmer { Approve = true };
        var received = new List<string>();
        var control = new TerminalControl
        {
            ScreenBuffer = buffer,
            Clipboard = clipboard,
            MultiLinePasteConfirmer = confirmer,
            Options = new TerminalViewOptions(ConfirmMultiLinePaste: true),
        };
        control.InputGenerated += data => received.Add(Encoding.UTF8.GetString(data.Span));

        bool approvedPaste = await control.PasteFromClipboardAsync();
        Assert.True(approvedPaste);
        Assert.Equal(1, confirmer.CallCount);
        Assert.Equal(2, confirmer.LastLineCount);
        Assert.Single(received);
        Assert.Equal("first\rsecond", received[0]);

        // Disable ConfirmMultiLinePaste -> bypasses confirmer even when Approve=false
        confirmer.Approve = false;
        control.Options = new TerminalViewOptions(ConfirmMultiLinePaste: false);
        bool unguardedPaste = await control.PasteFromClipboardAsync();

        Assert.True(unguardedPaste);
        Assert.Equal(1, confirmer.CallCount);
        Assert.Equal(2, received.Count);
        Assert.Equal("first\rsecond", received[1]);
    }

    [AvaloniaFact]
    public void RightClickPaste_MultiLine_Respects_MultiLine_Confirmation_Guard()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var clipboard = new InMemoryTerminalClipboard { Text = "drop table a\ndrop table b" };
        var confirmer = new StubMultiLinePasteConfirmer { Approve = false };
        var received = new List<string>();
        var control = new TerminalControl
        {
            ScreenBuffer = buffer,
            Clipboard = clipboard,
            MultiLinePasteConfirmer = confirmer,
            Options = new TerminalViewOptions(RightClickPaste: true, ConfirmMultiLinePaste: true),
            Width = 640,
            Height = 360,
        };
        control.InputGenerated += data => received.Add(Encoding.UTF8.GetString(data.Span));

        var window = new Window { Width = 640, Height = 360, Content = control };
        window.Show();

        Point pt = CellCenter(control.Metrics, 2, 1);
        window.MouseDown(pt, MouseButton.Right);
        window.MouseUp(pt, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(1, confirmer.CallCount);
        Assert.Equal(2, confirmer.LastLineCount);
        Assert.Empty(received);

        window.Close();
    }

    [AvaloniaFact]
    public async Task MultiLinePasteDialog_Confirm_And_Cancel_Buttons_Return_Expected_Results()
    {
        var owner = new Window { Width = 400, Height = 300 };
        owner.Show();

        var confirmDialog = new MultiLinePasteDialog("line1\nline2", 2);
        Task<bool> confirmTask = confirmDialog.ShowDialog<bool>(owner);
        Dispatcher.UIThread.RunJobs();

        Button[] confirmButtons = confirmDialog.GetVisualDescendants().OfType<Button>().ToArray();
        Assert.True(confirmButtons.Length >= 2, $"Expected >= 2 buttons on MultiLinePasteDialog, found {confirmButtons.Length}");
        Button confirmButton = confirmButtons.Single(b =>
            b.IsDefault ||
            string.Equals(b.Name, "ConfirmButton", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(b.Name, "PasteButton", StringComparison.OrdinalIgnoreCase) ||
            (b.Content?.ToString()?.Contains("Paste", StringComparison.OrdinalIgnoreCase) ?? false));
        confirmButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        Assert.True(await confirmTask);

        var cancelDialog = new MultiLinePasteDialog("line1\nline2", 2);
        Task<bool> cancelTask = cancelDialog.ShowDialog<bool>(owner);
        Dispatcher.UIThread.RunJobs();

        Button[] cancelButtons = cancelDialog.GetVisualDescendants().OfType<Button>().ToArray();
        Button cancelButton = cancelButtons.Single(b =>
            b.IsCancel ||
            string.Equals(b.Name, "CancelButton", StringComparison.OrdinalIgnoreCase) ||
            (b.Content?.ToString()?.Contains("Cancel", StringComparison.OrdinalIgnoreCase) ?? false));
        cancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        Assert.False(await cancelTask);

        owner.Close();
    }

    [AvaloniaFact]
    public async Task SearchBar_Wraps_Forward_Backward_And_Handles_Empty_NoMatch_And_InvalidRegex()
    {
        var controller = new TerminalSessionController(columns: 60, rows: 6);
        var host = new TerminalHostView(controller) { Width = 640, Height = 300 };
        host.FeedOutput("Row 01: token\r\nRow 02: plain\r\nRow 03: token\r\nRow 04: token\r\n"u8);

        var window = new Window { Width = 640, Height = 300, Content = host };
        window.Show();
        host.TerminalControl.Focus();

        window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.True(host.SearchBarControl.IsVisible);

        host.SearchBarControl.QueryText = "token";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("1 / 3", host.SearchBarControl.MatchStatusText);
        Assert.Equal(0, host.TerminalControl.ActiveSearchMatchIndex);

        // Shift+F3 at index 0 wraps backward to last match (3 / 3)
        window.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.Shift);
        Assert.Equal("3 / 3", host.SearchBarControl.MatchStatusText);
        Assert.Equal(2, host.TerminalControl.ActiveSearchMatchIndex);

        // F3 at last match wraps forward to first match (1 / 3)
        window.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.None);
        Assert.Equal("1 / 3", host.SearchBarControl.MatchStatusText);
        Assert.Equal(0, host.TerminalControl.ActiveSearchMatchIndex);

        // No matches + F3 / Shift+F3 must not crash
        host.SearchBarControl.QueryText = "does_not_exist";
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(host.TerminalControl.SearchMatches);
        window.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.Shift);

        // Invalid regex must not throw
        host.SearchBarControl.IsRegex = true;
        host.SearchBarControl.QueryText = "[unclosed(";
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(host.TerminalControl.SearchMatches);

        // Escape closes and restores focus
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.False(host.SearchBarControl.IsVisible);
        Assert.True(host.TerminalControl.IsFocused);

        window.Close();
        await host.DisposeAsync();
    }

    [AvaloniaFact]
    public void MainWindow_Immediate_Close_After_Open_Disposes_Cleanly()
    {
        var window = new MainWindow
        {
            AutoStartLocalShell = false,
            DataContext = new MainWindowViewModel(),
        };

        window.Show();
        window.Close();
        Dispatcher.UIThread.RunJobs();

        Assert.False(window.IsVisible);
        Assert.False(window.TerminalHost.HasActiveSession);
    }

    private static Point CellCenter(TerminalCellMetrics metrics, int col, int row)
    {
        Point origin = metrics.GetCellOrigin(col, row);
        return new Point(origin.X + (metrics.CellWidth * 0.5), origin.Y + (metrics.CellHeight * 0.5));
    }
}
