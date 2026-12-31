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

public sealed class WorkspaceTabTearOffUiTests
{
    [AvaloniaFact]
    public async Task Tabs_Create_Switch_Close_And_Preserve_Inactive_Sessions()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var window = CreateTestWindow(coordinator);
        window.Show();
        FlushUi();

        try
        {
            WorkspaceTab tab1 = Assert.Single(window.Workspace.Tabs);
            var s1 = new FakePtySession();
            await tab1.ActiveTerminalHost!.SessionController.AttachAndStartAsync(s1);

            WorkspaceTab tab2 = window.Workspace.CreateNewTab("Tab Two");
            var s2 = new FakePtySession();
            await tab2.ActiveTerminalHost!.SessionController.AttachAndStartAsync(s2);

            WorkspaceTab tab3 = window.Workspace.CreateNewTab("Tab Three");
            FlushUi();

            Assert.Equal(3, window.Workspace.Tabs.Count);
            Assert.Same(tab3, window.Workspace.ActiveTab);

            Assert.True(window.Workspace.SelectTab(tab1.TabId));
            FlushUi();
            Assert.Same(tab1, window.Workspace.ActiveTab);
            Assert.Same(tab1, window.Workspace.SplitContainer.CurrentTab);
            Assert.False(s1.IsDisposed);
            Assert.False(s2.IsDisposed);

            Assert.True(await window.Workspace.CloseTabAsync(tab2.TabId));
            FlushUi();
            Assert.Equal(2, window.Workspace.Tabs.Count);
            Assert.True(s2.IsDisposed);
            Assert.False(s1.IsDisposed);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task Tab_TearOff_And_DockIn_Preserve_Live_Sessions_And_Close_Empty_Source_Window()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var window1 = CreateTestWindow(coordinator);
        window1.Show();
        FlushUi();

        MainWindow? window2 = null;
        try
        {
            WorkspaceTab tab1 = Assert.Single(window1.Workspace.Tabs);
            var s1 = new FakePtySession();
            await tab1.ActiveTerminalHost!.SessionController.AttachAndStartAsync(s1);

            WorkspaceTab tab2 = window1.Workspace.CreateNewTab("Torn Tab");
            string tab2Pane0 = tab2.FocusedPaneId;
            string tab2Pane1 = tab2.SplitFocusedPane(SplitOrientation.Horizontal);
            TerminalHostView tab2Host0 = tab2.GetHost(tab2Pane0);
            TerminalHostView tab2Host1 = tab2.GetHost(tab2Pane1);

            var s2a = new FakePtySession();
            var s2b = new FakePtySession();
            await tab2Host0.SessionController.AttachAndStartAsync(s2a);
            await tab2Host1.SessionController.AttachAndStartAsync(s2b);
            FlushUi();

            window2 = coordinator.TearOffTab(window1, tab2.TabId, showWindow: true);
            FlushUi();

            Assert.NotNull(window2);
            Assert.Equal(2, coordinator.Windows.Count);
            Assert.Single(window1.Workspace.Tabs);
            Assert.Single(window2!.Workspace.Tabs);
            Assert.Same(tab2, window2.Workspace.ActiveTab);
            Assert.Same(tab2Host0, tab2.GetHost(tab2Pane0));
            Assert.Same(tab2Host1, tab2.GetHost(tab2Pane1));
            Assert.False(s2a.IsDisposed);
            Assert.False(s2b.IsDisposed);
            Assert.Equal(0, s2a.DisposeCallCount);
            Assert.Equal(0, s2b.DisposeCallCount);

            s2a.EmitOutput("LIVE_AFTER_TEAROFF");
            FlushUi();
            Assert.Contains("LIVE_AFTER_TEAROFF", ReadRowText(tab2Host0, 0));

            bool window2Closed = false;
            window2.Closed += (_, _) => window2Closed = true;

            bool docked = coordinator.DockTabInto(window2, tab2.TabId, window1);
            FlushUi();

            Assert.True(docked);
            Assert.True(window2Closed);
            Assert.Single(coordinator.Windows);
            Assert.Equal(2, window1.Workspace.Tabs.Count);
            Assert.Same(tab2, window1.Workspace.ActiveTab);
            Assert.False(s2a.IsDisposed);
            Assert.False(s2b.IsDisposed);
            Assert.Equal(0, s2a.DisposeCallCount);
            Assert.Equal(0, s2b.DisposeCallCount);

            s2b.EmitOutput("LIVE_AFTER_DOCKIN");
            FlushUi();
            Assert.Contains("LIVE_AFTER_DOCKIN", ReadRowText(tab2Host1, 0));

            await CloseWindowAndWaitAsync(window1);
            Assert.True(s1.IsDisposed);
            Assert.True(s2a.IsDisposed);
            Assert.True(s2b.IsDisposed);
            window2 = null;
        }
        finally
        {
            if (window2 is not null && window2.IsVisible)
            {
                await CloseWindowAndWaitAsync(window2);
            }

            if (window1.IsVisible)
            {
                await CloseWindowAndWaitAsync(window1);
            }
        }
    }

    [AvaloniaFact]
    public async Task Tab_Pointer_Drag_Exceeding_Threshold_Triggers_TearOff()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var window1 = CreateTestWindow(coordinator);
        window1.Show();
        FlushUi();

        try
        {
            WorkspaceTab tab2 = window1.Workspace.CreateNewTab("DragMe");
            FlushUi();

            Border tabBorder = Assert.IsType<Border>(window1.Workspace.TryGetTabItemBorder(tab2.TabId));
            var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);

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
                new Point(20, 10 + WorkspaceHostView.TearOffDragThreshold + 12),
                timestamp: 2,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other),
                KeyModifiers.None));
            FlushUi();

            Assert.Equal(2, coordinator.Windows.Count);
            Assert.Single(window1.Workspace.Tabs);

            MainWindow tornWindow = coordinator.Windows.First(w => !ReferenceEquals(w, window1));
            Assert.Same(tab2, tornWindow.Workspace.ActiveTab);
            await CloseWindowAndWaitAsync(tornWindow);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window1);
        }
    }

    [AvaloniaFact]
    public async Task Focus_Zen_Mode_Toggle_Hides_And_Restores_Chrome_Without_Crash()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var window = CreateTestWindow(coordinator);
        window.Show();
        FlushUi();

        try
        {
            Assert.False(window.IsFocusMode);
            Assert.True(window.IsSidebarVisible);
            Assert.True(window.IsStatusBarVisible);
            Assert.True(window.Workspace.IsTabStripVisible);

            window.KeyPressQwerty(PhysicalKey.F11, RawInputModifiers.None);
            FlushUi();

            Assert.True(window.IsFocusMode);
            Assert.False(window.IsSidebarVisible);
            Assert.False(window.IsStatusBarVisible);
            Assert.False(window.Workspace.IsTabStripVisible);

            window.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control | RawInputModifiers.Shift);
            FlushUi();

            Assert.False(window.IsFocusMode);
            Assert.True(window.IsSidebarVisible);
            Assert.True(window.IsStatusBarVisible);
            Assert.True(window.Workspace.IsTabStripVisible);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
        }
    }
}
