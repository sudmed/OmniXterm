using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using OmniXterm.Contracts.Layout;
using OmniXterm.UI.Controls.Layout;
using OmniXterm.UI.Controls.Terminal;
using OmniXterm.UI.Views;
using Xunit;
using static OmniXterm.UiTests.WorkspaceUiTestHelpers;

namespace OmniXterm.UiTests;

public sealed class WorkspaceLifecycleRegressionQaTests
{
    [AvaloniaFact]
    public async Task Inactive_Tab_SubThreshold_Drag_Routed_Through_WorkspaceHostView_Resets_On_Release()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var window = CreateTestWindow(coordinator);
        window.Show();
        FlushUi();

        try
        {
            WorkspaceTab tab1 = Assert.Single(window.Workspace.Tabs);
            FakePtySession s1 = await AttachFakeSessionAsync(tab1.ActiveTerminalHost!);
            WorkspaceTab tab2 = window.Workspace.CreateNewTab("Tab Two");
            await AttachFakeSessionAsync(tab2.ActiveTerminalHost!);
            FlushUi();

            var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);
            Assert.NotSame(tab1, window.Workspace.ActiveTab);
            Border tab1Border = Assert.IsType<Border>(window.Workspace.TryGetTabItemBorder(tab1.TabId));

            RaiseTabPress(tab1Border, window.Workspace, pointer, new Point(20, 10), timestamp: 1);
            Assert.NotSame(tab1Border, window.Workspace.TryGetTabItemBorder(tab1.TabId));
            Assert.Same(window.Workspace, pointer.Captured);

            double subThresholdY = 10 + (WorkspaceHostView.TearOffDragThreshold * 0.4);
            RaiseWorkspaceMove(window.Workspace, pointer, new Point(20, subThresholdY), timestamp: 2);
            RaiseWorkspaceRelease(window.Workspace, pointer, new Point(20, subThresholdY), timestamp: 3);
            FlushUi();

            Assert.Same(tab1, window.Workspace.ActiveTab);
            Assert.Single(coordinator.Windows);
            Assert.Null(pointer.Captured);

            RaiseWorkspaceMove(window.Workspace, pointer, new Point(20, 10 + WorkspaceHostView.TearOffDragThreshold + 24), timestamp: 4);
            FlushUi();
            Assert.Single(coordinator.Windows);
            Assert.False(s1.IsDisposed);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task Inactive_Tab_OverThreshold_Drag_Routed_Through_WorkspaceHostView_Tears_Off_Live_Session()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var window1 = CreateTestWindow(coordinator);
        window1.Show();
        FlushUi();

        MainWindow? tornWindow = null;
        try
        {
            WorkspaceTab tab1 = Assert.Single(window1.Workspace.Tabs);
            TerminalHostView tab1Host = tab1.ActiveTerminalHost!;
            FakePtySession s1 = await AttachFakeSessionAsync(tab1Host);
            window1.Workspace.CreateNewTab("Tab Two");
            FlushUi();

            var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);
            Assert.NotSame(tab1, window1.Workspace.ActiveTab);
            Border tab1Border = Assert.IsType<Border>(window1.Workspace.TryGetTabItemBorder(tab1.TabId));

            RaiseTabPress(tab1Border, window1.Workspace, pointer, new Point(20, 10), timestamp: 1);
            Assert.NotSame(tab1Border, window1.Workspace.TryGetTabItemBorder(tab1.TabId));
            Assert.Same(window1.Workspace, pointer.Captured);

            RaiseWorkspaceMove(window1.Workspace, pointer, new Point(20, 10 + WorkspaceHostView.TearOffDragThreshold + 16), timestamp: 2);
            FlushUi();

            Assert.Equal(2, coordinator.Windows.Count);
            tornWindow = coordinator.Windows.First(w => !ReferenceEquals(w, window1));
            Assert.Same(tab1, tornWindow.Workspace.ActiveTab);
            Assert.Null(pointer.Captured);
            Assert.False(s1.IsDisposed);
            Assert.Equal(0, s1.DisposeCallCount);

            s1.EmitOutput("INACTIVE_DRAG_TEAROFF_OK");
            FlushUi();
            Assert.Contains("INACTIVE_DRAG_TEAROFF_OK", ReadRowText(tab1Host, 0));
        }
        finally
        {
            if (tornWindow is not null && tornWindow.IsVisible)
            {
                await CloseWindowAndWaitAsync(tornWindow);
            }

            if (window1.IsVisible)
            {
                await CloseWindowAndWaitAsync(window1);
            }
        }
    }

    [AvaloniaFact]
    public async Task TearOffTab_With_Throwing_WindowFactory_Restores_Tab_Without_Disposing_Session()
    {
        var coordinator = new WorkspaceWindowCoordinator(
            windowFactory: (_, _) => throw new InvalidOperationException("Simulated windowFactory failure"));
        var window1 = CreateTestWindow(coordinator);
        window1.Show();
        FlushUi();

        try
        {
            WorkspaceTab tab1 = Assert.Single(window1.Workspace.Tabs);
            FakePtySession s1 = await AttachFakeSessionAsync(tab1.ActiveTerminalHost!);
            WorkspaceTab tab2 = window1.Workspace.CreateNewTab("RestoreTab");
            TerminalHostView tab2Host = tab2.ActiveTerminalHost!;
            FakePtySession s2 = await AttachFakeSessionAsync(tab2Host);
            FlushUi();

            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                () => coordinator.TearOffTab(window1, tab2.TabId, showWindow: true));
            Assert.Contains("Simulated windowFactory failure", ex.Message);
            FlushUi();

            Assert.Single(coordinator.Windows);
            Assert.Equal(2, window1.Workspace.Tabs.Count);
            Assert.Contains(tab2, window1.Workspace.Tabs);
            Assert.Same(tab2, window1.Workspace.ActiveTab);
            Assert.False(s2.IsDisposed);
            Assert.Equal(0, s2.DisposeCallCount);

            s2.EmitOutput("RESTORED_AFTER_FACTORY_THROW");
            FlushUi();
            Assert.Contains("RESTORED_AFTER_FACTORY_THROW", ReadRowText(tab2Host, 0));

            await CloseWindowAndWaitAsync(window1);
            Assert.True(s1.IsDisposed);
            Assert.True(s2.IsDisposed);
        }
        finally
        {
            if (window1.IsVisible)
            {
                await CloseWindowAndWaitAsync(window1);
            }
        }
    }

    [AvaloniaFact]
    public async Task DockTabInto_Targeting_Closing_Or_Closed_Window_Rejects_Without_Detaching_Tab()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var sourceWindow = CreateTestWindow(coordinator);
        var targetWindow = CreateTestWindow(coordinator);
        sourceWindow.Show();
        targetWindow.Show();
        FlushUi();

        var disposeGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var targetClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        targetWindow.Closed += (_, _) => targetClosed.TrySetResult();

        try
        {
            WorkspaceTab sourceTab = Assert.Single(sourceWindow.Workspace.Tabs);
            TerminalHostView sourceHost = sourceTab.ActiveTerminalHost!;
            FakePtySession sourceSession = await AttachFakeSessionAsync(sourceHost);
            await AttachFakeSessionAsync(targetWindow.Workspace.Tabs[0].ActiveTerminalHost!, disposeGate: disposeGate);
            FlushUi();

            targetWindow.Close();
            FlushUi();
            Assert.False(targetClosed.Task.IsCompleted);

            Assert.False(coordinator.DockTabInto(sourceWindow, sourceTab.TabId, targetWindow));
            Assert.True(sourceWindow.IsVisible);
            Assert.Same(sourceTab, Assert.Single(sourceWindow.Workspace.Tabs));
            Assert.False(sourceSession.IsDisposed);

            disposeGate.SetResult();
            await WaitForTaskWithUiFlushAsync(targetClosed.Task);
            Assert.True(targetClosed.Task.IsCompleted);

            Assert.False(coordinator.DockTabInto(sourceWindow, sourceTab.TabId, targetWindow));
            Assert.Single(coordinator.Windows);
            Assert.Same(sourceTab, Assert.Single(sourceWindow.Workspace.Tabs));
            Assert.Equal(0, sourceSession.DisposeCallCount);

            sourceSession.EmitOutput("SURVIVED_REJECTED_DOCK");
            FlushUi();
            Assert.Contains("SURVIVED_REJECTED_DOCK", ReadRowText(sourceHost, 0));
        }
        finally
        {
            disposeGate.TrySetResult();
            if (targetWindow.IsVisible)
            {
                await CloseWindowAndWaitAsync(targetWindow);
            }

            if (sourceWindow.IsVisible)
            {
                await CloseWindowAndWaitAsync(sourceWindow);
            }
        }
    }

    [AvaloniaFact]
    public async Task WorkspaceTab_DisposeAsync_Fault_Still_Disposes_All_Remaining_Sessions_Before_Rethrowing()
    {
        var tab = new WorkspaceTab("FaultTab");
        string pane0 = tab.FocusedPaneId;
        string pane1 = tab.SplitFocusedPane(SplitOrientation.Horizontal);
        string pane2 = tab.SplitFocusedPane(SplitOrientation.Vertical);

        FakePtySession failingSession = await AttachFakeSessionAsync(
            tab.GetHost(pane0),
            disposeException: new InvalidOperationException("Pane0 dispose boom"));
        FakePtySession sibling1 = await AttachFakeSessionAsync(tab.GetHost(pane1));
        FakePtySession sibling2 = await AttachFakeSessionAsync(tab.GetHost(pane2));

        Exception? caught = null;
        try
        {
            await tab.DisposeAsync();
        }
        catch (Exception ex)
        {
            caught = ex;
        }

        Assert.Equal(1, failingSession.DisposeCallCount);
        Assert.True(sibling1.IsDisposed);
        Assert.Equal(1, sibling1.DisposeCallCount);
        Assert.True(sibling2.IsDisposed);
        Assert.Equal(1, sibling2.DisposeCallCount);
        Assert.NotNull(caught);
        Assert.Contains("Pane0 dispose boom", caught!.ToString());
    }

    [AvaloniaFact]
    public async Task Closing_MainWindow_With_Throwing_Session_Dispose_Still_Disposes_All_Remaining_Sessions()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var window = CreateTestWindow(coordinator);
        window.Show();
        FlushUi();

        try
        {
            WorkspaceTab tab1 = Assert.Single(window.Workspace.Tabs);
            string tab1Pane0 = tab1.FocusedPaneId;
            string tab1Pane1 = tab1.SplitFocusedPane(SplitOrientation.Horizontal);
            FakePtySession failingSession = await AttachFakeSessionAsync(
                tab1.GetHost(tab1Pane0),
                disposeException: new InvalidOperationException("Tab1 pane0 dispose boom"));
            FakePtySession tab1Sibling = await AttachFakeSessionAsync(tab1.GetHost(tab1Pane1));

            WorkspaceTab tab2 = window.Workspace.CreateNewTab("HealthyTab");
            string tab2Pane0 = tab2.FocusedPaneId;
            string tab2Pane1 = tab2.SplitFocusedPane(SplitOrientation.Vertical);
            FakePtySession tab2Session0 = await AttachFakeSessionAsync(tab2.GetHost(tab2Pane0));
            FakePtySession tab2Session1 = await AttachFakeSessionAsync(tab2.GetHost(tab2Pane1));
            FlushUi();

            await CloseWindowAndWaitAsync(window);

            Assert.Equal(1, failingSession.DisposeCallCount);
            Assert.True(tab1Sibling.IsDisposed);
            Assert.Equal(1, tab1Sibling.DisposeCallCount);
            Assert.True(tab2Session0.IsDisposed);
            Assert.Equal(1, tab2Session0.DisposeCallCount);
            Assert.True(tab2Session1.IsDisposed);
            Assert.Equal(1, tab2Session1.DisposeCallCount);
        }
        finally
        {
            if (window.IsVisible)
            {
                await CloseWindowAndWaitAsync(window);
            }
        }
    }

    private static async Task<FakePtySession> AttachFakeSessionAsync(
        TerminalHostView host,
        TaskCompletionSource? disposeGate = null,
        Exception? disposeException = null)
    {
        var session = new FakePtySession { DisposeGate = disposeGate, DisposeException = disposeException };
        await host.SessionController.AttachAndStartAsync(session);
        return session;
    }

    private static void RaiseTabPress(Border tabBorder, WorkspaceHostView workspace, Pointer pointer, Point point, ulong timestamp)
    {
        tabBorder.RaiseEvent(new PointerPressedEventArgs(
            tabBorder,
            pointer,
            workspace,
            point,
            timestamp,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
            KeyModifiers.None));
    }

    private static void RaiseWorkspaceMove(WorkspaceHostView workspace, Pointer pointer, Point point, ulong timestamp)
    {
        workspace.RaiseEvent(new PointerEventArgs(
            InputElement.PointerMovedEvent,
            workspace,
            pointer,
            workspace,
            point,
            timestamp,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other),
            KeyModifiers.None));
    }

    private static void RaiseWorkspaceRelease(WorkspaceHostView workspace, Pointer pointer, Point point, ulong timestamp)
    {
        workspace.RaiseEvent(new PointerReleasedEventArgs(
            workspace,
            pointer,
            workspace,
            point,
            timestamp,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
            KeyModifiers.None,
            MouseButton.Left));
    }

    private static async Task WaitForTaskWithUiFlushAsync(Task task)
    {
        for (int i = 0; i < 40 && !task.IsCompleted; i++)
        {
            FlushUi();
            await Task.Delay(10);
        }
    }
}
