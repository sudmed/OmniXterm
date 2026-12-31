using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Buffer;
using OmniXterm.Terminal.Core.Parsing;
using OmniXterm.UI.Controls.Terminal;
using Xunit;

namespace OmniXterm.UiTests;

public sealed class TerminalInputAndSelectionTests
{
    [AvaloniaFact]
    public void Keyboard_Input_Routes_Printable_Arrows_AppCursor_Ctrl_And_Function_Keys()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var parser = new VtTerminalParser(buffer);
        var control = new TerminalControl { ScreenBuffer = buffer, Width = 640, Height = 360 };
        var received = new List<string>();
        control.InputGenerated += data => received.Add(Encoding.UTF8.GetString(data.Span));

        var window = new Window { Width = 640, Height = 360, Content = control };
        window.Show();
        control.Focus();

        window.KeyTextInput("ls");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control);
        window.KeyPressQwerty(PhysicalKey.F5, RawInputModifiers.None);

        // Enable Application Cursor Keys (?1h)
        parser.Feed("\x1b[?1h"u8);
        window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);

        Assert.Equal("ls", received[0]);
        Assert.Equal("\r", received[1]);
        Assert.Equal("\x1b[A", received[2]);
        Assert.Equal("\x03", received[3]);
        Assert.Equal("\x1b[15~", received[4]);
        Assert.Equal("\x1bOA", received[5]);

        window.Close();
    }

    [AvaloniaFact]
    public void Mouse_Drag_Selection_With_CopyOnSelect_Copies_Selected_Text()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var parser = new VtTerminalParser(buffer);
        parser.Feed("Hello OmniXterm World"u8);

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

        Point start = CellCenter(control.Metrics, 6, 0);
        Point end = CellCenter(control.Metrics, 14, 0);

        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end);
        window.MouseUp(end, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.NotNull(control.CurrentSelection);
        Assert.Equal("OmniXterm", clipboard.Text);
        Assert.Equal(1, clipboard.SetCalls);

        window.Close();
    }

    [AvaloniaFact]
    public void CopyOnSelect_Disabled_Does_Not_AutoCopy_Until_CtrlShiftC()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var parser = new VtTerminalParser(buffer);
        parser.Feed("Alpha Beta Gamma"u8);

        var clipboard = new InMemoryTerminalClipboard();
        var control = new TerminalControl
        {
            ScreenBuffer = buffer,
            Clipboard = clipboard,
            Options = new TerminalViewOptions(CopyOnSelect: false),
            Width = 640,
            Height = 360,
        };

        var window = new Window { Width = 640, Height = 360, Content = control };
        window.Show();

        Point start = CellCenter(control.Metrics, 6, 0);
        Point end = CellCenter(control.Metrics, 9, 0);

        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end);
        window.MouseUp(end, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(0, clipboard.SetCalls);

        window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(1, clipboard.SetCalls);
        Assert.Equal("Beta", clipboard.Text);

        window.Close();
    }

    [AvaloniaFact]
    public void RightClickPaste_Option_Controls_Right_Click_Paste_Behavior()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var clipboard = new InMemoryTerminalClipboard { Text = "pwd" };
        var received = new List<string>();
        var control = new TerminalControl
        {
            ScreenBuffer = buffer,
            Clipboard = clipboard,
            Options = new TerminalViewOptions(RightClickPaste: false),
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
        Assert.Empty(received);

        control.Options = new TerminalViewOptions(RightClickPaste: true);
        window.MouseDown(pt, MouseButton.Right);
        window.MouseUp(pt, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();

        Assert.Single(received);
        Assert.Equal("pwd", received[0]);

        window.Close();
    }

    [AvaloniaFact]
    public void Mouse_Wheel_Scrolls_Scrollback_Or_Sends_Sgr1006_When_Mouse_Reporting_Enabled()
    {
        using var buffer = new TerminalScreenBuffer(80, 5);
        var parser = new VtTerminalParser(buffer);
        for (int i = 0; i < 20; i++)
        {
            parser.Feed(Encoding.UTF8.GetBytes($"Line {i}\r\n"));
        }

        var received = new List<string>();
        var control = new TerminalControl { ScreenBuffer = buffer, Width = 640, Height = 200 };
        control.InputGenerated += data => received.Add(Encoding.UTF8.GetString(data.Span));

        var window = new Window { Width = 640, Height = 200, Content = control };
        window.Show();

        Point pt = CellCenter(control.Metrics, 3, 2);
        window.MouseWheel(pt, new Vector(0, 1));
        Assert.True(control.ScrollOffset > 0);
        Assert.Empty(received);

        // Enable normal mouse reporting + SGR 1006 (?1000h ?1006h)
        parser.Feed("\x1b[?1000h\x1b[?1006h"u8);
        window.MouseDown(pt, MouseButton.Left);
        window.MouseUp(pt, MouseButton.Left);

        Assert.Equal(2, received.Count);
        Assert.Equal("\x1b[<0;4;3M", received[0]);
        Assert.Equal("\x1b[<0;4;3m", received[1]);

        window.Close();
    }

    [Fact]
    public void TerminalSelectionModel_Supports_Word_Line_And_Block_Selection()
    {
        using var buffer = new TerminalScreenBuffer(40, 5);
        var parser = new VtTerminalParser(buffer);
        parser.Feed("first_word second_word\r\nthird line here"u8);

        var model = new TerminalSelectionModel();
        model.SelectWord(buffer, new TerminalPoint(0, 14));
        Assert.Equal("second_word", buffer.ExtractText(model.CurrentSelection!.Value));

        model.SelectLine(buffer, 1);
        Assert.Equal("third line here", buffer.ExtractText(model.CurrentSelection!.Value));

        model.StartSelection(new TerminalPoint(0, 0), OmniXterm.Contracts.Terminal.SelectionMode.Block);
        model.UpdateSelection(new TerminalPoint(1, 4));
        model.EndSelection();
        Assert.True(model.IsCellSelected(0, 4));
        Assert.True(model.IsCellSelected(1, 0));
        Assert.False(model.IsCellSelected(0, 5));
    }

    [AvaloniaFact]
    public void TerminalSearchBar_Raises_Query_Navigation_And_Close_Events_For_F3_And_ShiftF3()
    {
        var searchBar = new TerminalSearchBar();
        var queries = new List<TerminalSearchOptions>();
        int nextCount = 0;
        int prevCount = 0;
        int closeCount = 0;
        searchBar.QueryChanged += opts => queries.Add(opts);
        searchBar.NextRequested += () => nextCount++;
        searchBar.PreviousRequested += () => prevCount++;
        searchBar.CloseRequested += () => closeCount++;

        var window = new Window { Width = 640, Height = 120, Content = searchBar };
        window.Show();

        searchBar.Open("ERROR");
        Dispatcher.UIThread.RunJobs();
        Assert.True(searchBar.IsVisible);
        Assert.Equal("ERROR", searchBar.QueryText);
        Assert.NotEmpty(queries);
        Assert.Equal("ERROR", queries[^1].Query);

        searchBar.IsCaseSensitive = true;
        searchBar.IsRegex = true;
        TerminalSearchOptions built = searchBar.BuildOptions();
        Assert.True(built.CaseSensitive);
        Assert.True(built.IsRegex);

        searchBar.UpdateMatchStatus(1, 4);
        Assert.Contains("2", searchBar.MatchStatusText, StringComparison.Ordinal);
        Assert.Contains("4", searchBar.MatchStatusText, StringComparison.Ordinal);

        TextBox queryBox = searchBar.GetVisualDescendants().OfType<TextBox>().First();
        queryBox.Focus();
        window.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.Shift);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(1, nextCount);
        Assert.Equal(1, prevCount);
        Assert.Equal(1, closeCount);

        window.Close();
    }

    [AvaloniaFact]
    public void F3_Passes_Through_When_Search_Inactive_And_Navigates_When_Search_Active()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var control = new TerminalControl { ScreenBuffer = buffer, Width = 640, Height = 360 };
        var received = new List<string>();
        var reverseNavigation = new List<bool>();
        int searchRequests = 0;

        control.InputGenerated += data => received.Add(Encoding.UTF8.GetString(data.Span));
        control.SearchRequested += () => searchRequests++;
        control.SearchNavigationRequested += backwards => reverseNavigation.Add(backwards);

        var window = new Window { Width = 640, Height = 360, Content = control };
        window.Show();
        control.Focus();

        // Inactive search: F3 must pass through as VT F3 (\x1bOR) to the terminal session.
        Assert.False(control.IsSearchActive);
        window.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.None);
        Assert.Single(received);
        Assert.Equal("\x1bOR", received[0]);
        Assert.Empty(reverseNavigation);

        // Ctrl+Shift+F requests opening search bar without sending bytes.
        window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal(1, searchRequests);
        Assert.Single(received);

        // Active search: F3 navigates forward (backwards=false), Shift+F3 backward (backwards=true), no bytes sent.
        control.IsSearchActive = true;
        window.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.Shift);
        Assert.Single(received);
        Assert.Equal([false, true], reverseNavigation);

        window.Close();
    }

    private static Point CellCenter(TerminalCellMetrics metrics, int col, int row)
    {
        Point origin = metrics.GetCellOrigin(col, row);
        return new Point(origin.X + (metrics.CellWidth * 0.5), origin.Y + (metrics.CellHeight * 0.5));
    }
}
