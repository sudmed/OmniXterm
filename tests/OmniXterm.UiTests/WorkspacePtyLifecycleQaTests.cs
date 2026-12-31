using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using OmniXterm.Contracts.Layout;
using OmniXterm.UI.Controls.Layout;
using OmniXterm.UI.Controls.Terminal;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.Views;
using Xunit;
using static OmniXterm.UiTests.WorkspaceUiTestHelpers;

namespace OmniXterm.UiTests;

public sealed class WorkspacePtyLifecycleQaTests
{
    [AvaloniaFact]
    public async Task Toolbar_NewTab_SplitH_SplitV_ClosePane_And_TabCloseButton_Manage_Pty_Lifecycle_And_Focus()
    {
        var factory = new SpyPtySessionFactory();
        MainWindow window = await ShowInjectedWindowAsync(factory);

        try
        {
            WorkspaceTab tab1 = Assert.Single(window.Workspace.Tabs);
            AssertRunningOutputAndFocus(factory.Created[0].Session, tab1.ActiveTerminalHost!, "PANE_INIT_0");

            await ClickAndAssertNewPaneAsync(window, "NewTabButton", factory, 2, "PANE_TAB_1");
            WorkspaceTab tab2 = window.Workspace.ActiveTab!;
            Assert.NotEqual(tab1.TabId, tab2.TabId);

            await ClickAndAssertNewPaneAsync(window, "SplitHButton", factory, 3, "PANE_SPLITH_2");
            await ClickAndAssertNewPaneAsync(window, "SplitVButton", factory, 4, "PANE_SPLITV_3");

            ClickToolbarButton(window, "ClosePaneButton");
            await PumpAsync();
            Assert.Equal(2, tab2.PaneCount);
            AssertDisposedOnce(factory.Created[3].Session);
            Assert.False(factory.Created[2].Session.IsDisposed);

            ClickToolbarButton(window, $"CloseTabButton_{tab2.TabId}");
            await PumpAsync();
            Assert.Single(window.Workspace.Tabs);
            AssertDisposedOnce(factory.Created[1].Session);
            AssertDisposedOnce(factory.Created[2].Session);
            Assert.False(factory.Created[0].Session.IsDisposed);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
        }

        AssertAllSessionsDisposedOnce(factory);
    }

    [AvaloniaFact]
    public async Task Toolbar_GridPresets_2_4_6_9_Start_Bind_Output_Focus_And_Dispose_On_Contraction()
    {
        var factory = new SpyPtySessionFactory();
        MainWindow window = await ShowInjectedWindowAsync(factory);

        try
        {
            WorkspaceTab tab = Assert.Single(window.Workspace.Tabs);
            await ExpandPresetsAndVerifyAsync(window, tab, factory);

            ClickToolbarButton(window, "Preset1Button");
            await PumpAsync();
            Assert.Equal(1, tab.PaneCount);
            Assert.False(factory.Created[0].Session.IsDisposed);
            for (int i = 1; i < 9; i++)
            {
                AssertDisposedOnce(factory.Created[i].Session);
            }
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
        }

        AssertAllSessionsDisposedOnce(factory);
    }

    [AvaloniaFact]
    public async Task TearOff_And_WindowClose_Isolates_Running_Sessions_And_Disposes_Per_Window()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var factory = new SpyPtySessionFactory();
        MainWindow window1 = await ShowInjectedWindowAsync(factory, coordinator);

        MainWindow? window2 = null;
        try
        {
            WorkspaceTab tab1 = window1.Workspace.ActiveTab!;
            WorkspaceTab tab2 = window1.Workspace.CreateNewTab("Torn Split Tab");
            await PumpAsync();
            string splitPaneId = window1.Workspace.SplitActivePane(SplitOrientation.Horizontal);
            await PumpAsync();

            window2 = coordinator.TearOffTab(window1, tab2.TabId, showWindow: true);
            await PumpAsync();
            Assert.NotNull(window2);
            Assert.False(factory.Created[1].Session.IsDisposed);
            AssertRunningOutput(factory.Created[2].Session, tab2.GetHost(splitPaneId), "TORN_SPLIT_LIVE");

            await ClickAndAssertNewPaneAsync(window2!, "SplitVButton", factory, 4, "TORN_NEW_SPLIT");
            await CloseWindowAndWaitAsync(window2!);
            AssertDisposedOnce(factory.Created[1].Session);
            AssertDisposedOnce(factory.Created[2].Session);
            AssertDisposedOnce(factory.Created[3].Session);

            Assert.False(factory.Created[0].Session.IsDisposed);
            AssertRunningOutput(factory.Created[0].Session, tab1.ActiveTerminalHost!, "WIN1_STILL_ALIVE");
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

    private static async Task<MainWindow> ShowInjectedWindowAsync(
        SpyPtySessionFactory factory,
        WorkspaceWindowCoordinator? coordinator = null)
    {
        var detector = new StubLocalShellDetector(StubLocalShellDetector.CreateSampleShells());
        var window = new MainWindow(
            isPortableMode: false,
            coordinator: coordinator ?? new WorkspaceWindowCoordinator(),
            initialTab: null,
            terminalHostFactory: null,
            shellDetector: detector,
            ptySessionFactory: factory)
        {
            AutoStartLocalShell = true,
            DataContext = new MainWindowViewModel(),
        };
        window.Show();
        await PumpAsync();
        return window;
    }

    private static async Task ClickAndAssertNewPaneAsync(
        MainWindow window,
        string buttonId,
        SpyPtySessionFactory factory,
        int expectedCount,
        string marker)
    {
        ClickToolbarButton(window, buttonId);
        await PumpAsync();
        Assert.Equal(expectedCount, factory.Created.Count);
        AssertRunningOutputAndFocus(factory.Created[^1].Session, window.Workspace.ActiveTerminalHost!, marker);
    }

    private static async Task ExpandPresetsAndVerifyAsync(
        MainWindow window,
        WorkspaceTab tab,
        SpyPtySessionFactory factory)
    {
        int verifiedCount = 1;
        foreach ((string buttonId, int expectedCount) in new[]
        {
            ("Preset2Button", 2),
            ("Preset4Button", 4),
            ("Preset6Button", 6),
            ("Preset9Button", 9),
        })
        {
            ClickToolbarButton(window, buttonId);
            await PumpAsync();
            Assert.Equal(expectedCount, tab.PaneCount);
            Assert.Equal(expectedCount, factory.Created.Count);
            Assert.True(tab.ActiveTerminalHost!.TerminalControl.IsFocused);
            VerifyAllNewGridPanesReceiveOutput(tab, factory, verifiedCount);
            verifiedCount = expectedCount;
        }
    }

    private static void VerifyAllNewGridPanesReceiveOutput(
        WorkspaceTab tab,
        SpyPtySessionFactory factory,
        int startIndex)
    {
        List<TerminalHostView> hosts = tab.GetLeaves().Select(l => tab.GetHost(l.PaneId)).ToList();
        for (int i = startIndex; i < factory.Created.Count; i++)
        {
            FakePtySession session = factory.Created[i].Session;
            string marker = $"GRID_PANE_{i}_OK";
            Assert.True(session.IsRunning);
            session.EmitOutput(marker);
            FlushUi();
            Assert.Contains(hosts, h => ReadRowText(h, 0).Contains(marker, StringComparison.Ordinal));
        }
    }

    private static void AssertRunningOutputAndFocus(FakePtySession session, TerminalHostView host, string marker)
    {
        AssertRunningOutput(session, host, marker);
        Assert.True(host.TerminalControl.IsFocused);
    }

    private static void AssertRunningOutput(FakePtySession session, TerminalHostView host, string marker)
    {
        Assert.True(session.IsRunning);
        session.EmitOutput(marker);
        FlushUi();
        Assert.Contains(marker, ReadRowText(host, 0));
    }

    private static void ClickToolbarButton(MainWindow window, string automationId)
    {
        Button button = Assert.Single(
            window.Workspace.GetVisualDescendants().OfType<Button>(),
            b => AutomationProperties.GetAutomationId(b) == automationId);
        button.Focus();
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void AssertDisposedOnce(FakePtySession session)
    {
        Assert.True(session.IsDisposed);
        Assert.Equal(1, session.DisposeCallCount);
    }

    private static void AssertAllSessionsDisposedOnce(SpyPtySessionFactory factory) =>
        Assert.All(factory.Created, entry => AssertDisposedOnce(entry.Session));

    private static async Task PumpAsync()
    {
        FlushUi();
        await Task.Delay(15);
        FlushUi();
    }
}
