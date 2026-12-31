using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using OmniXterm.UI.Controls.Terminal;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.Views;
using Xunit;

namespace OmniXterm.UiTests;

public sealed class TerminalSearchAndHostTests
{
    [AvaloniaFact]
    public async Task SearchBar_Opens_With_CtrlShiftF_Navigates_With_F3_ShiftF3_And_Closes_With_Escape()
    {
        var controller = new TerminalSessionController(columns: 60, rows: 6);
        var host = new TerminalHostView(controller) { Width = 640, Height = 300 };

        for (int i = 0; i < 30; i++)
        {
            string line = i is 2 or 15 or 27
                ? $"Row {i:D2}: needle match Needle\r\n"
                : $"Row {i:D2}: regular log line\r\n";
            host.FeedOutput(Encoding.UTF8.GetBytes(line));
        }

        var window = new Window { Width = 640, Height = 300, Content = host };
        window.Show();
        host.TerminalControl.Focus();

        // Ctrl+Shift+F opens search bar
        window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.True(host.SearchBarControl.IsVisible);

        // Case-insensitive query finds 6 matches (2 per matching row)
        host.SearchBarControl.QueryText = "needle";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("1 / 6", host.SearchBarControl.MatchStatusText);
        Assert.Equal(6, host.TerminalControl.SearchMatches.Count);
        Assert.Equal(0, host.TerminalControl.ActiveSearchMatchIndex);

        // Toggle case-sensitive -> narrows to 3 exact matches
        host.SearchBarControl.IsCaseSensitive = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("1 / 3", host.SearchBarControl.MatchStatusText);
        long firstMatchScroll = host.TerminalControl.ScrollOffset;
        Assert.True(firstMatchScroll > 0);

        // F3 -> 2 / 3
        window.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.None);
        Assert.Equal("2 / 3", host.SearchBarControl.MatchStatusText);
        Assert.Equal(1, host.TerminalControl.ActiveSearchMatchIndex);

        // F3 -> 3 / 3
        window.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.None);
        Assert.Equal("3 / 3", host.SearchBarControl.MatchStatusText);

        // Shift+F3 -> back to 2 / 3
        window.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.Shift);
        Assert.Equal("2 / 3", host.SearchBarControl.MatchStatusText);

        // Regex mode test
        host.SearchBarControl.IsCaseSensitive = false;
        host.SearchBarControl.IsRegex = true;
        host.SearchBarControl.QueryText = @"Row (02|27):";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("1 / 2", host.SearchBarControl.MatchStatusText);

        // Escape closes search bar and returns focus to TerminalControl
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.False(host.SearchBarControl.IsVisible);
        Assert.Empty(host.TerminalControl.SearchMatches);
        Assert.True(host.TerminalControl.IsFocused);

        window.Close();
        await host.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task MainWindow_Hosts_TerminalHostView_And_Disposes_Attached_Session_Cleanly_On_Close()
    {
        var fakePty = new FakePtySession();
        var window = new MainWindow
        {
            AutoStartLocalShell = false,
            DataContext = new MainWindowViewModel(),
        };

        window.Show();
        await window.TerminalHost.SessionController.AttachAndStartAsync(fakePty);
        Assert.True(window.TerminalHost.HasActiveSession);

        fakePty.EmitOutput("Welcome to OmniXterm\r\n");
        Dispatcher.UIThread.RunJobs();

        window.TerminalHost.TerminalControl.Focus();
        window.KeyTextInput("echo hi");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("echo hi", fakePty.GetWrittenUtf8());

        window.Close();
        Dispatcher.UIThread.RunJobs();

        Assert.True(fakePty.IsDisposed);
    }
}
