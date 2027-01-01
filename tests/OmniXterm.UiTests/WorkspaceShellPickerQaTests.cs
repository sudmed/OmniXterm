using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using OmniXterm.Contracts.Layout;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Terminal;
using OmniXterm.UI.Controls.Layout;
using OmniXterm.UI.Controls.Terminal;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.ViewModels.Sessions;
using OmniXterm.UI.Views;
using Xunit;
using static OmniXterm.UiTests.WorkspaceUiTestHelpers;

namespace OmniXterm.UiTests;

public sealed class WorkspaceShellPickerQaTests
{
    [AvaloniaFact]
    public async Task ShellPicker_Dropdown_And_Sidebar_Populate_From_Detector_And_Propagate_Full_LocalShellInfo()
    {
        IReadOnlyList<LocalShellInfo> shells = CreateShellsWithWorkingDirs();
        var detector = new StubLocalShellDetector(shells);
        var factory = new SpyPtySessionFactory();
        MainWindow window = await ShowInjectedWindowAsync(detector, factory);

        try
        {
            Assert.True(detector.DetectCallCount >= 1);
            AssertShellsPopulatedInPickerAndSidebar(window, shells);
            await VerifyDropdownShellLaunchAndSplitsAsync(window, factory, shells);
            await VerifySidebarAndDefaultShellLaunchAsync(window, factory, shells);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
        }

        Assert.All(factory.Created, entry =>
        {
            Assert.True(entry.Session.IsDisposed);
            Assert.Equal(1, entry.Session.DisposeCallCount);
        });
    }

    [AvaloniaFact]
    public async Task Synchronous_Startup_Clears_PendingStarts_And_Concurrent_RefreshShells_With_Close_Does_Not_Throw()
    {
        var gate = new TaskCompletionSource<IReadOnlyList<LocalShellInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var detector = new GatedLocalShellDetector(gate);
        var factory = new SpyPtySessionFactory();
        var window = WorkspaceUiTestHelpers.CreateTestWindow(
            coordinator: new WorkspaceWindowCoordinator(),
            shellDetector: detector,
            ptySessionFactory: factory,
            terminalHostFactory: null,
            autoStartLocalShell: true);

        window.Show();
        FlushUi();

        Task<IReadOnlyList<LocalShellInfo>> concurrentRefresh = window.Workspace.RefreshDetectedShellsAsync();
        Task closeTask = CloseWindowAndWaitAsync(window);

        gate.TrySetResult(StubLocalShellDetector.CreateSampleShells());
        await closeTask;
        IReadOnlyList<LocalShellInfo> refreshResult = await concurrentRefresh;

        Assert.NotNull(refreshResult);
        Assert.True(window.Workspace.IsDisposed);
        Assert.False(window.Workspace.HasPendingSessionStarts);

        var syncFactory = new SpyPtySessionFactory();
        MainWindow syncWindow = await ShowInjectedWindowAsync(
            new StubLocalShellDetector(StubLocalShellDetector.CreateSampleShells()),
            syncFactory);
        try
        {
            Assert.False(syncWindow.Workspace.HasPendingSessionStarts);
            syncWindow.Workspace.CreateNewTab();
            Assert.False(syncWindow.Workspace.HasPendingSessionStarts);
        }
        finally
        {
            await CloseWindowAndWaitAsync(syncWindow);
        }
    }

    private sealed class GatedLocalShellDetector(TaskCompletionSource<IReadOnlyList<LocalShellInfo>> gate) : ILocalShellDetector
    {
        public async Task<IReadOnlyList<LocalShellInfo>> DetectAsync(CancellationToken ct = default)
        {
            using CancellationTokenRegistration reg = ct.Register(() => gate.TrySetCanceled(ct));
            return await gate.Task.ConfigureAwait(false);
        }
    }

    private static async Task<MainWindow> ShowInjectedWindowAsync(
        StubLocalShellDetector detector,
        SpyPtySessionFactory factory)
    {
        var window = WorkspaceUiTestHelpers.CreateTestWindow(
            coordinator: new WorkspaceWindowCoordinator(),
            shellDetector: detector,
            ptySessionFactory: factory,
            terminalHostFactory: null,
            autoStartLocalShell: true);
        window.Show();
        await PumpAsync();
        return window;
    }

    private static async Task VerifyDropdownShellLaunchAndSplitsAsync(
        MainWindow window,
        SpyPtySessionFactory factory,
        IReadOnlyList<LocalShellInfo> shells)
    {
        LocalShellInfo cmd = shells[1];
        ClickFlyoutItem(window.Workspace.ShellPickerFlyout.Items, $"ShellMenuItem_{cmd.Id}");
        await PumpAsync();
        Assert.Equal(cmd.DisplayName, window.Workspace.ActiveTab!.Title);
        AssertShellOptionsAndOutput(factory.Created[^1], cmd, window.Workspace.ActiveTerminalHost!, "DROP_TAB");

        LocalShellInfo gitBash = shells[2];
        ClickFlyoutSubItem(window, "ShellPickerSplitHMenu", $"ShellSplitHMenuItem_{gitBash.Id}");
        await PumpAsync();
        AssertShellOptionsAndOutput(factory.Created[^1], gitBash, window.Workspace.ActiveTerminalHost!, "DROP_SH");

        LocalShellInfo wsl = shells[3];
        ClickFlyoutSubItem(window, "ShellPickerSplitVMenu", $"ShellSplitVMenuItem_{wsl.Id}");
        await PumpAsync();
        AssertShellOptionsAndOutput(factory.Created[^1], wsl, window.Workspace.ActiveTerminalHost!, "DROP_SV");
    }

    private static async Task VerifySidebarAndDefaultShellLaunchAsync(
        MainWindow window,
        SpyPtySessionFactory factory,
        IReadOnlyList<LocalShellInfo> shells)
    {
        LocalShellInfo cmd = shells[1];
        LocalShellInfo gitBash = shells[2];
        LocalShellInfo wsl = shells[3];

        SessionTreeViewModel tree = Assert.IsType<SessionTreeViewModel>(
            Assert.IsType<MainWindowViewModel>(window.DataContext).SessionTree);
        SessionTreeNodeViewModel wslNode = Assert.Single(
            tree.VisibleNodes,
            n => n.IsLocalShell && n.LocalShell?.Id == wsl.Id);
        await tree.ActivateNodeAsync(wslNode);
        await PumpAsync();
        Assert.Equal(wsl.DisplayName, window.Workspace.ActiveTab!.Title);
        AssertShellOptionsAndOutput(factory.Created[^1], wsl, window.Workspace.ActiveTerminalHost!, "SIDE_TAB");

        tree.RequestLocalShellSplit(SplitOrientation.Vertical, cmd);
        await PumpAsync();
        AssertShellOptionsAndOutput(factory.Created[^1], cmd, window.Workspace.ActiveTerminalHost!, "SIDE_SV");

        ClickFlyoutSubItem(window, "ShellPickerDefaultMenu", $"ShellDefaultMenuItem_{gitBash.Id}");
        await PumpAsync();
        FocusAndClickButton(window.Workspace, "NewTabButton");
        await PumpAsync();
        AssertShellOptionsAndOutput(factory.Created[^1], gitBash, window.Workspace.ActiveTerminalHost!, "DEF_TAB");
    }

    private static IReadOnlyList<LocalShellInfo> CreateShellsWithWorkingDirs() =>
    [
        new LocalShellInfo("pwsh", "PowerShell 7", @"C:\Program Files\PowerShell\7\pwsh.exe", "-NoLogo", false, ShellKind.PowerShellCore, @"C:\Work\Pwsh", IsDefault: true),
        new LocalShellInfo("cmd", "Command Prompt", @"C:\Windows\System32\cmd.exe", "/K", false, ShellKind.CommandPrompt, @"C:\Work\Cmd"),
        new LocalShellInfo("git-bash", "Git Bash", @"C:\Program Files\Git\bin\bash.exe", "--login -i", false, ShellKind.GitBash, @"C:\Work\Git"),
        new LocalShellInfo("wsl:Ubuntu", "WSL: Ubuntu (WSL2)", @"C:\Windows\System32\wsl.exe", "-d Ubuntu", true, ShellKind.Wsl, @"C:\Work\Wsl"),
    ];

    private static void AssertShellsPopulatedInPickerAndSidebar(MainWindow window, IReadOnlyList<LocalShellInfo> shells)
    {
        Assert.Equal(shells.Count, window.DetectedShells.Count);
        SessionTreeViewModel tree = Assert.IsType<SessionTreeViewModel>(
            Assert.IsType<MainWindowViewModel>(window.DataContext).SessionTree);
        Assert.Equal(shells.Count, tree.LocalShells.Count);
        Assert.Contains(tree.VisibleNodes, n => n.Kind == SessionTreeNodeKind.LocalShellsRoot);

        foreach (LocalShellInfo shell in shells)
        {
            MenuItem menuItem = Assert.Single(
                window.Workspace.ShellPickerFlyout.Items.OfType<MenuItem>(),
                m => AutomationProperties.GetAutomationId(m) == $"ShellMenuItem_{shell.Id}");
            Assert.Contains(shell.DisplayName, menuItem.Header?.ToString() ?? string.Empty, StringComparison.Ordinal);

            SessionTreeNodeViewModel shellNode = Assert.Single(
                tree.VisibleNodes,
                n => n.IsLocalShell && n.LocalShell?.Id == shell.Id);
            Assert.Equal(shell.DisplayName, shellNode.DisplayName);
        }
    }

    private static void AssertShellOptionsAndOutput(
        (PtyOptions Options, FakePtySession Session) created,
        LocalShellInfo expectedShell,
        TerminalHostView host,
        string marker)
    {
        Assert.Equal(expectedShell.ExecutablePath, created.Options.ExecutablePath);
        Assert.Equal(expectedShell.Arguments, created.Options.Arguments);
        Assert.Equal(expectedShell.WorkingDirectory, created.Options.WorkingDirectory);
        Assert.True(created.Session.IsRunning);
        created.Session.EmitOutput(marker);
        FlushUi();
        Assert.Contains(marker, ReadRowText(host, 0));
        Assert.True(host.TerminalControl.IsFocused);
    }

    private static void FocusAndClickButton(Control root, string automationId)
    {
        Button button = Assert.Single(
            root.GetVisualDescendants().OfType<Button>(),
            b => AutomationProperties.GetAutomationId(b) == automationId);
        button.Focus();
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void ClickFlyoutSubItem(MainWindow window, string parentId, string childId)
    {
        MenuItem parent = Assert.Single(
            window.Workspace.ShellPickerFlyout.Items.OfType<MenuItem>(),
            m => AutomationProperties.GetAutomationId(m) == parentId);
        ClickFlyoutItem(parent.Items, childId);
    }

    private static void ClickFlyoutItem(ItemCollection items, string automationId)
    {
        MenuItem item = Assert.Single(
            items.OfType<MenuItem>(),
            m => AutomationProperties.GetAutomationId(m) == automationId);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    private static async Task PumpAsync()
    {
        FlushUi();
        await Task.Delay(15);
        FlushUi();
    }
}
