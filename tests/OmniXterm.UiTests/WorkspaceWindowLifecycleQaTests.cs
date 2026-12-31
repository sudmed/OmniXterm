using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using OmniXterm.Contracts.Layout;
using OmniXterm.UI.Controls.Layout;
using OmniXterm.UI.Controls.Terminal;
using OmniXterm.UI.Views;
using Xunit;
using static OmniXterm.UiTests.WorkspaceUiTestHelpers;

namespace OmniXterm.UiTests;

public sealed class WorkspaceWindowLifecycleQaTests
{
    [AvaloniaFact]
    public async Task Pointer_Drag_Below_Threshold_Stays_And_Above_Threshold_Preserves_Session_Through_DockIn()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var window1 = CreateTestWindow(coordinator);
        window1.Show();
        FlushUi();

        MainWindow? tornWindow = null;
        try
        {
            WorkspaceTab tab2 = window1.Workspace.CreateNewTab("LiveDragTab");
            TerminalHostView tab2Host = tab2.ActiveTerminalHost!;
            var session2 = new FakePtySession();
            await tab2Host.SessionController.AttachAndStartAsync(session2);
            FlushUi();

            Border tabBorder = Assert.IsType<Border>(window1.Workspace.TryGetTabItemBorder(tab2.TabId));
            var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);

            // Sub-threshold drag + release must NOT tear off
            tabBorder.RaiseEvent(new PointerPressedEventArgs(
                tabBorder,
                pointer,
                window1.Workspace,
                new Point(20, 10),
                timestamp: 1,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
                KeyModifiers.None));
            tabBorder.RaiseEvent(new PointerEventArgs(
                InputElement.PointerMovedEvent,
                tabBorder,
                pointer,
                window1.Workspace,
                new Point(20, 10 + (WorkspaceHostView.TearOffDragThreshold * 0.4)),
                timestamp: 2,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other),
                KeyModifiers.None));
            tabBorder.RaiseEvent(new PointerReleasedEventArgs(
                tabBorder,
                pointer,
                window1.Workspace,
                new Point(20, 10 + (WorkspaceHostView.TearOffDragThreshold * 0.4)),
                timestamp: 3,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
                KeyModifiers.None,
                MouseButton.Left));
            FlushUi();

            Assert.Single(coordinator.Windows);
            Assert.Equal(2, window1.Workspace.Tabs.Count);
            Assert.False(session2.IsDisposed);

            // Drag past threshold -> tears off into new MainWindow preserving live session
            tabBorder.RaiseEvent(new PointerPressedEventArgs(
                tabBorder,
                pointer,
                window1.Workspace,
                new Point(20, 10),
                timestamp: 4,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
                KeyModifiers.None));
            tabBorder.RaiseEvent(new PointerEventArgs(
                InputElement.PointerMovedEvent,
                tabBorder,
                pointer,
                window1.Workspace,
                new Point(20, 10 + WorkspaceHostView.TearOffDragThreshold + 16),
                timestamp: 5,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other),
                KeyModifiers.None));
            FlushUi();

            Assert.Equal(2, coordinator.Windows.Count);
            tornWindow = coordinator.Windows.First(w => !ReferenceEquals(w, window1));
            Assert.Same(tab2, tornWindow.Workspace.ActiveTab);
            Assert.Same(tab2Host, tab2.ActiveTerminalHost);
            Assert.False(session2.IsDisposed);
            Assert.Equal(0, session2.DisposeCallCount);

            session2.EmitOutput("TORN_BY_DRAG_OK");
            FlushUi();
            Assert.Contains("TORN_BY_DRAG_OK", ReadRowText(tab2Host, 0));

            // Dock back into window1 -> closes empty tornWindow without disposing live session
            bool tornClosed = false;
            tornWindow.Closed += (_, _) => tornClosed = true;
            Assert.True(coordinator.DockTabInto(tornWindow, tab2.TabId, window1));
            FlushUi();

            Assert.True(tornClosed);
            Assert.Single(coordinator.Windows);
            Assert.Equal(2, window1.Workspace.Tabs.Count);
            Assert.False(session2.IsDisposed);
            Assert.Equal(0, session2.DisposeCallCount);

            session2.EmitOutput("DOCKED_BACK_OK");
            FlushUi();
            Assert.Contains("DOCKED_BACK_OK", ReadRowText(tab2Host, 0));
            tornWindow = null;
        }
        finally
        {
            if (tornWindow is not null && tornWindow.IsVisible)
            {
                await CloseWindowAndWaitAsync(tornWindow);
            }

            await CloseWindowAndWaitAsync(window1);
        }
    }

    [AvaloniaFact]
    public async Task Closing_MainWindow_With_Multiple_Tabs_And_Split_Panes_Disposes_All_Owned_Sessions()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var window = CreateTestWindow(coordinator);
        window.Show();
        FlushUi();

        var allSessions = new List<FakePtySession>();
        try
        {
            await window.Workspace.ApplyGridPresetAsync(GridLayoutPreset.Grid2x2);
            WorkspaceTab tab1 = window.Workspace.ActiveTab!;
            foreach (SplitLeafNode leaf in tab1.GetLeaves())
            {
                var session = new FakePtySession();
                await tab1.GetHost(leaf.PaneId).SessionController.AttachAndStartAsync(session);
                allSessions.Add(session);
            }

            WorkspaceTab tab2 = window.Workspace.CreateNewTab("Grid6Tab");
            await window.Workspace.ApplyGridPresetAsync(GridLayoutPreset.Grid3x2);
            foreach (SplitLeafNode leaf in tab2.GetLeaves())
            {
                var session = new FakePtySession();
                await tab2.GetHost(leaf.PaneId).SessionController.AttachAndStartAsync(session);
                allSessions.Add(session);
            }

            Assert.Equal(10, allSessions.Count);
            await CloseWindowAndWaitAsync(window);

            Assert.All(allSessions, session =>
            {
                Assert.True(session.IsDisposed);
                Assert.Equal(1, session.DisposeCallCount);
            });
        }
        finally
        {
            if (window.IsVisible)
            {
                await CloseWindowAndWaitAsync(window);
            }
        }
    }

    [AvaloniaFact]
    public async Task Repeated_MainWindow_Close_While_Async_Disposal_In_Flight_Is_Reentrant_Safe()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var window = CreateTestWindow(coordinator);
        window.Show();
        FlushUi();

        var disposeGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();

        try
        {
            WorkspaceTab tab1 = Assert.Single(window.Workspace.Tabs);
            string pane1 = window.Workspace.SplitActivePane(SplitOrientation.Horizontal);

            var gatedSession = new FakePtySession { DisposeGate = disposeGate };
            var siblingSession = new FakePtySession();
            await tab1.GetHost(tab1.GetLeaves()[0].PaneId).SessionController.AttachAndStartAsync(gatedSession);
            await tab1.GetHost(pane1).SessionController.AttachAndStartAsync(siblingSession);

            WorkspaceTab tab2 = window.Workspace.CreateNewTab("SecondTab");
            var tab2Session = new FakePtySession();
            await tab2.ActiveTerminalHost!.SessionController.AttachAndStartAsync(tab2Session);
            FlushUi();

            // Trigger repeated Close() re-entrancy while async disposal is paused on disposeGate
            window.Close();
            FlushUi();
            window.Close();
            FlushUi();
            window.Close();
            FlushUi();

            Assert.False(closed.Task.IsCompleted);
            Assert.Equal(1, gatedSession.DisposeCallCount);

            // Release gate and wait for clean completion
            disposeGate.SetResult();
            for (int i = 0; i < 40 && !closed.Task.IsCompleted; i++)
            {
                FlushUi();
                await Task.Delay(10);
            }

            Assert.True(closed.Task.IsCompleted, "Window did not finish closing after async disposal completed.");
            Assert.True(gatedSession.IsDisposed);
            Assert.Equal(1, gatedSession.DisposeCallCount);
            Assert.True(siblingSession.IsDisposed);
            Assert.Equal(1, siblingSession.DisposeCallCount);
            Assert.True(tab2Session.IsDisposed);
            Assert.Equal(1, tab2Session.DisposeCallCount);
        }
        finally
        {
            disposeGate.TrySetResult();
            if (window.IsVisible)
            {
                await CloseWindowAndWaitAsync(window);
            }
        }
    }

    [AvaloniaFact]
    public async Task Focus_Zen_Mode_Toggle_Via_F11_And_CtrlShiftZ_Preserves_Splits_And_Sessions()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var window = CreateTestWindow(coordinator);
        window.Show();
        FlushUi();

        try
        {
            await window.Workspace.ApplyGridPresetAsync(GridLayoutPreset.Grid2x2);
            WorkspaceTab tab = Assert.Single(window.Workspace.Tabs);
            IReadOnlyList<SplitLeafNode> leaves = tab.GetLeaves();

            var sessions = new List<FakePtySession>();
            foreach (SplitLeafNode leaf in leaves)
            {
                var s = new FakePtySession();
                await tab.GetHost(leaf.PaneId).SessionController.AttachAndStartAsync(s);
                sessions.Add(s);
            }

            Assert.True(tab.FocusPane(leaves[0].PaneId));
            FlushUi();

            // F11 toggles Zen mode ON and OFF cleanly
            window.KeyPressQwerty(PhysicalKey.F11, RawInputModifiers.None);
            FlushUi();
            Assert.True(window.IsFocusMode);
            Assert.False(window.IsSidebarVisible);
            Assert.False(window.IsStatusBarVisible);
            Assert.False(window.Workspace.IsTabStripVisible);

            // Directional focus and live output still work in Zen mode
            window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.Alt);
            FlushUi();
            Assert.Equal(leaves[1].PaneId, tab.FocusedPaneId);
            sessions[1].EmitOutput("ZEN_MODE_LIVE");
            FlushUi();
            Assert.Contains("ZEN_MODE_LIVE", ReadRowText(tab.GetHost(leaves[1].PaneId), 0));

            window.KeyPressQwerty(PhysicalKey.F11, RawInputModifiers.None);
            FlushUi();
            Assert.False(window.IsFocusMode);
            Assert.True(window.IsSidebarVisible);
            Assert.True(window.IsStatusBarVisible);
            Assert.True(window.Workspace.IsTabStripVisible);

            // Ctrl+Shift+Z toggles Zen mode ON and OFF cleanly
            window.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control | RawInputModifiers.Shift);
            FlushUi();
            Assert.True(window.IsFocusMode);
            Assert.False(window.Workspace.IsTabStripVisible);

            window.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control | RawInputModifiers.Shift);
            FlushUi();
            Assert.False(window.IsFocusMode);
            Assert.True(window.Workspace.IsTabStripVisible);

            Assert.All(sessions, s => Assert.False(s.IsDisposed));
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
        }
    }
}
