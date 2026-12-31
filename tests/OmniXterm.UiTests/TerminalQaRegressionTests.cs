using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Buffer;
using OmniXterm.Terminal.Core.Parsing;
using OmniXterm.UI.Controls.Terminal;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.Views;
using Xunit;

namespace OmniXterm.UiTests;

public sealed class TerminalQaRegressionTests
{
    [AvaloniaTheory]
    [InlineData("pre\x1b[20\x1b[201~1~post", "prepost")]
    [InlineData("pre\x1b[20\x1b[200~1~post", "prepost")]
    [InlineData("pre\x1b[20\x1b[200~0~post", "prepost")]
    [InlineData("a\u009b200~b\u009b201~c", "abc")]
    [InlineData("x\u009b20\u009b201~1~y", "xy")]
    [InlineData("l1\n\x1b[20\x1b[201~1~\u009b200~l2\u009b201~", "l1\rl2")]
    public async Task BracketedPaste_Sanitizes_Nested_Reconstruction_And_C1_Csi_Markers(
        string clipboardText,
        string expectedInner)
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var parser = new VtTerminalParser(buffer);
        parser.Feed("\x1b[?2004h"u8);

        var clipboard = new InMemoryTerminalClipboard { Text = clipboardText };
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

        bool pasted = await control.PasteFromClipboardAsync();

        Assert.True(pasted);
        Assert.Single(received);
        Assert.Equal($"\x1b[200~{expectedInner}\x1b[201~", received[0]);

        string inner = received[0].Substring("\x1b[200~".Length, received[0].Length - "\x1b[200~".Length - "\x1b[201~".Length);
        Assert.DoesNotContain("\x1b[200~", inner, StringComparison.Ordinal);
        Assert.DoesNotContain("\x1b[201~", inner, StringComparison.Ordinal);
        Assert.DoesNotContain("\u009b200~", inner, StringComparison.Ordinal);
        Assert.DoesNotContain("\u009b201~", inner, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Closing_MainWindow_After_Pty_Exited_Still_Disposes_Session()
    {
        var fakePty = new FakePtySession();
        var window = new MainWindow
        {
            AutoStartLocalShell = false,
            DataContext = new MainWindowViewModel(),
        };

        window.Show();
        await window.TerminalHost.SessionController.AttachAndStartAsync(fakePty);
        await fakePty.TerminateAsync();
        Dispatcher.UIThread.RunJobs();

        Assert.False(fakePty.IsRunning);

        window.Close();
        Dispatcher.UIThread.RunJobs();

        Assert.True(fakePty.IsDisposed);
    }

    [AvaloniaFact]
    public async Task Disposing_TerminalHostView_After_Pty_Exited_Still_Disposes_Session()
    {
        var fakePty = new FakePtySession();
        var controller = new TerminalSessionController(columns: 80, rows: 24);
        var host = new TerminalHostView(controller);

        await host.SessionController.AttachAndStartAsync(fakePty);
        await fakePty.TerminateAsync();
        Dispatcher.UIThread.RunJobs();

        Assert.False(fakePty.IsRunning);

        await host.DisposeAsync();

        Assert.True(fakePty.IsDisposed);
    }

    [AvaloniaFact]
    public async Task Failed_AttachAndStartAsync_Disposes_PtySession_Without_Leaking()
    {
        var fakePty = new FakePtySession
        {
            StartException = new InvalidOperationException("ConPTY startup failure"),
        };
        var controller = new TerminalSessionController(columns: 80, rows: 24);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.AttachAndStartAsync(fakePty));

        Assert.True(fakePty.IsDisposed);
        Assert.False(controller.HasActiveSession);

        await controller.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task Cancelled_AttachAndStartAsync_Disposes_PtySession_Without_Leaking()
    {
        var fakePty = new FakePtySession();
        var controller = new TerminalSessionController(columns: 80, rows: 24);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => controller.AttachAndStartAsync(fakePty, cts.Token));

        Assert.True(fakePty.IsDisposed);
        Assert.False(controller.HasActiveSession);

        await controller.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task F3_Routes_To_Terminal_When_Search_Closed_And_Navigates_Matches_When_Search_Active()
    {
        var fakePty = new FakePtySession();
        var controller = new TerminalSessionController(columns: 60, rows: 6);
        var host = new TerminalHostView(controller) { Width = 640, Height = 300 };

        var window = new Window { Width = 640, Height = 300, Content = host };
        window.Show();
        await host.SessionController.AttachAndStartAsync(fakePty);
        fakePty.EmitOutput("first match\r\nsecond match\r\nplain\r\n");
        Dispatcher.UIThread.RunJobs();

        host.TerminalControl.Focus();
        Assert.False(host.SearchBarControl.IsVisible);
        Assert.Empty(host.TerminalControl.SearchMatches);

        window.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("\x1bOR", fakePty.GetWrittenUtf8());

        window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control | RawInputModifiers.Shift);
        host.SearchBarControl.QueryText = "match";
        Dispatcher.UIThread.RunJobs();
        Assert.True(host.SearchBarControl.IsVisible);
        Assert.Equal("1 / 2", host.SearchBarControl.MatchStatusText);

        window.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.None);
        Assert.Equal("2 / 2", host.SearchBarControl.MatchStatusText);
        Assert.Equal(1, host.TerminalControl.ActiveSearchMatchIndex);

        window.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.Shift);
        Assert.Equal("1 / 2", host.SearchBarControl.MatchStatusText);
        Assert.Equal(0, host.TerminalControl.ActiveSearchMatchIndex);
        Assert.Equal("\x1bOR", fakePty.GetWrittenUtf8());

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.False(host.SearchBarControl.IsVisible);
        Assert.Empty(host.TerminalControl.SearchMatches);
        Assert.True(host.TerminalControl.IsFocused);

        window.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("\x1bOR\x1bOR", fakePty.GetWrittenUtf8());

        window.Close();
        await host.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task Closing_MainWindow_Twice_While_DisposeAsync_Is_Pending_Is_Reentrancy_Safe()
    {
        var disposeGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakePty = new FakePtySession { DisposeGate = disposeGate };
        var closedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int closedCount = 0;

        var window = new MainWindow { AutoStartLocalShell = false, DataContext = new MainWindowViewModel() };
        window.Closed += (_, _) =>
        {
            closedCount++;
            closedTcs.TrySetResult();
        };

        window.Show();
        await window.TerminalHost.SessionController.AttachAndStartAsync(fakePty);
        Assert.True(window.TerminalHost.SessionController.HasActiveSession);

        window.Close();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(1, fakePty.DisposeCallCount);
        Assert.False(fakePty.IsDisposed);
        Assert.False(window.TerminalHost.SessionController.HasActiveSession);
        Assert.Equal(0, closedCount);
        Assert.True(window.IsVisible);

        window.Close();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(0, closedCount);
        Assert.True(window.IsVisible);
        Assert.Equal(1, fakePty.DisposeCallCount);
        Assert.False(fakePty.IsDisposed);

        disposeGate.SetResult();
        await closedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(1, closedCount);
        Assert.Equal(1, fakePty.DisposeCallCount);
        Assert.True(fakePty.IsDisposed);
        Assert.False(window.IsVisible);
    }
}
