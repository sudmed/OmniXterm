using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using OmniXterm.Contracts.Layout;
using OmniXterm.Contracts.Protocols;
using OmniXterm.UI.Controls.Layout;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.Views;
using Xunit;
using static OmniXterm.UiTests.WorkspaceUiTestHelpers;

namespace OmniXterm.UiTests;

public sealed class WorkspacePtyAndShellPickerTests
{
    [AvaloniaFact]
    public async Task Unified_Pty_Factory_Starts_Focuses_And_Disposes_Tabs_And_Splits()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var detector = new StubLocalShellDetector(StubLocalShellDetector.CreateSampleShells());
        var factory = new SpyPtySessionFactory();
        var window = CreateInjectedWindow(coordinator, detector, factory);

        window.Show();
        await PumpAsync();

        try
        {
            WorkspaceTab tab1 = Assert.Single(window.Workspace.Tabs);
            AssertRunningOutput(factory.Created[0].Session, tab1.ActiveTerminalHost!, "INIT_PANE_READY");
            Assert.True(tab1.ActiveTerminalHost!.TerminalControl.IsFocused);

            WorkspaceTab tab2 = window.Workspace.CreateNewTab();
            await PumpAsync();
            Assert.Equal(2, factory.Created.Count);
            Assert.True(factory.Created[1].Session.IsRunning);
            Assert.False(window.Workspace.HasPendingSessionStarts);
            Assert.True(tab2.ActiveTerminalHost!.TerminalControl.IsFocused);

            string splitH = window.Workspace.SplitActivePane(SplitOrientation.Horizontal);
            await PumpAsync();
            Assert.Equal(3, factory.Created.Count);
            Assert.True(tab2.GetHost(splitH).TerminalControl.IsFocused);
            AssertRunningOutput(factory.Created[2].Session, tab2.GetHost(splitH), "SPLIT_H_OK");

            string splitV = window.Workspace.SplitActivePane(SplitOrientation.Vertical);
            await PumpAsync();
            Assert.Equal(4, factory.Created.Count);
            Assert.True(tab2.GetHost(splitV).TerminalControl.IsFocused);

            Assert.True(await window.Workspace.CloseActivePaneAsync());
            await PumpAsync();
            Assert.True(factory.Created[3].Session.IsDisposed);

            Assert.True(await window.Workspace.CloseTabAsync(tab2.TabId));
            await PumpAsync();
            Assert.True(factory.Created[1].Session.IsDisposed);
            Assert.False(factory.Created[0].Session.IsDisposed);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
        }

        AssertAllSessionsDisposedOnce(factory);
    }

    [AvaloniaFact]
    public async Task Unified_Pty_Factory_Starts_All_Grid_Presets_And_Disposes_On_Contraction()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var detector = new StubLocalShellDetector(StubLocalShellDetector.CreateSampleShells());
        var factory = new SpyPtySessionFactory();
        var window = CreateInjectedWindow(coordinator, detector, factory);

        window.Show();
        await PumpAsync();

        try
        {
            WorkspaceTab tab = Assert.Single(window.Workspace.Tabs);
            await window.Workspace.ApplyGridPresetAsync(GridLayoutPreset.TwoHorizontal);
            await PumpAsync();
            Assert.Equal(2, tab.PaneCount);
            Assert.Equal(2, factory.Created.Count);

            await window.Workspace.ApplyGridPresetAsync(GridLayoutPreset.Grid2x2);
            await PumpAsync();
            Assert.Equal(4, tab.PaneCount);
            Assert.Equal(4, factory.Created.Count);

            await window.Workspace.ApplyGridPresetAsync(GridLayoutPreset.Grid3x2);
            await PumpAsync();
            Assert.Equal(6, tab.PaneCount);
            Assert.Equal(6, factory.Created.Count);

            await window.Workspace.ApplyGridPresetAsync(GridLayoutPreset.Grid3x3);
            await PumpAsync();
            Assert.Equal(9, tab.PaneCount);
            Assert.Equal(9, factory.Created.Count);
            Assert.All(factory.Created, e => Assert.True(e.Session.IsRunning));

            await window.Workspace.ApplyGridPresetAsync(GridLayoutPreset.Single);
            await PumpAsync();
            Assert.Equal(1, tab.PaneCount);
            Assert.True(factory.Created[8].Session.IsDisposed);
            Assert.False(factory.Created[0].Session.IsDisposed);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
        }

        AssertAllSessionsDisposedOnce(factory);
    }

    [AvaloniaFact]
    public async Task Shell_Picker_Dropdown_And_Sidebar_Sessions_Launch_Chosen_Shells()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        IReadOnlyList<LocalShellInfo> sampleShells = StubLocalShellDetector.CreateSampleShells();
        var detector = new StubLocalShellDetector(sampleShells);
        var factory = new SpyPtySessionFactory();
        var window = CreateInjectedWindow(coordinator, detector, factory);

        window.Show();
        await PumpAsync();

        try
        {
            Assert.Equal(sampleShells.Count, window.DetectedShells.Count);
            Assert.Equal(sampleShells.Count, window.LocalShellsPanel.Children.Count);

            ClickFlyoutShellItem(window, "ShellMenuItem_cmd");
            await PumpAsync();
            Assert.Equal("Command Prompt", window.Workspace.ActiveTab!.Title);
            Assert.Equal(@"C:\Windows\System32\cmd.exe", factory.Created[^1].Options.ExecutablePath);

            ClickSidebarButton(window, "SidebarShellButton_wsl:Ubuntu");
            await PumpAsync();
            Assert.Equal("WSL: Ubuntu (WSL2)", window.Workspace.ActiveTab!.Title);
            Assert.Equal("-d Ubuntu", factory.Created[^1].Options.Arguments);

            ClickSidebarButton(window, "SidebarShellSplitH_git-bash");
            await PumpAsync();
            Assert.Equal(2, window.Workspace.ActiveTab!.PaneCount);
            Assert.Equal("--login -i", factory.Created[^1].Options.Arguments);

            window.Workspace.SelectedDefaultShell = sampleShells.Single(s => s.Id == "git-bash");
            window.Workspace.CreateNewTab();
            await PumpAsync();
            Assert.Equal(@"C:\Program Files\Git\bin\bash.exe", factory.Created[^1].Options.ExecutablePath);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
        }

        AssertAllSessionsDisposedOnce(factory);
    }

    [AvaloniaFact]
    public async Task TornOff_Window_Preserves_Running_Session_And_Starts_Pty_For_New_Splits()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var detector = new StubLocalShellDetector(StubLocalShellDetector.CreateSampleShells());
        var factory = new SpyPtySessionFactory();
        var window1 = CreateInjectedWindow(coordinator, detector, factory);

        window1.Show();
        await PumpAsync();

        MainWindow? window2 = null;
        try
        {
            WorkspaceTab tab2 = window1.Workspace.CreateNewTab("Torn Live Tab");
            await PumpAsync();
            FakePtySession tornSession = factory.Created[1].Session;

            window2 = coordinator.TearOffTab(window1, tab2.TabId, showWindow: true);
            await PumpAsync();
            Assert.NotNull(window2);
            Assert.False(tornSession.IsDisposed);

            window2!.Workspace.SplitActivePane(SplitOrientation.Horizontal);
            await PumpAsync();
            Assert.Equal(3, factory.Created.Count);
            Assert.True(factory.Created[2].Session.IsRunning);
        }
        finally
        {
            if (window2 is not null && window2.IsVisible)
            {
                await CloseWindowAndWaitAsync(window2);
            }

            await CloseWindowAndWaitAsync(window1);
        }

        AssertAllSessionsDisposedOnce(factory);
    }

    private static MainWindow CreateInjectedWindow(
        WorkspaceWindowCoordinator coordinator,
        StubLocalShellDetector detector,
        SpyPtySessionFactory factory) =>
        new(
            isPortableMode: false,
            coordinator: coordinator,
            initialTab: null,
            terminalHostFactory: null,
            shellDetector: detector,
            ptySessionFactory: factory)
        {
            AutoStartLocalShell = true,
            DataContext = new MainWindowViewModel(),
        };

    private static void AssertRunningOutput(
        FakePtySession session,
        OmniXterm.UI.Controls.Terminal.TerminalHostView host,
        string marker)
    {
        Assert.True(session.IsRunning);
        session.EmitOutput(marker);
        FlushUi();
        Assert.Contains(marker, ReadRowText(host, 0));
    }

    private static void ClickFlyoutShellItem(MainWindow window, string automationId)
    {
        MenuItem item = Assert.Single(
            window.Workspace.ShellPickerFlyout.Items.OfType<MenuItem>(),
            m => AutomationProperties.GetAutomationId(m) == automationId);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    private static void ClickSidebarButton(MainWindow window, string automationId)
    {
        Button button = Assert.Single(
            window.LocalShellsPanel.GetVisualDescendants().OfType<Button>(),
            b => AutomationProperties.GetAutomationId(b) == automationId);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void AssertAllSessionsDisposedOnce(SpyPtySessionFactory factory)
    {
        Assert.All(factory.Created, entry =>
        {
            Assert.True(entry.Session.IsDisposed);
            Assert.Equal(1, entry.Session.DisposeCallCount);
        });
    }

    private static async Task PumpAsync()
    {
        FlushUi();
        await Task.Delay(15);
        FlushUi();
    }
}
