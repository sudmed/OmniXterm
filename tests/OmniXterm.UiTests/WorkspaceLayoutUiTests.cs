using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using OmniXterm.Contracts.Layout;
using OmniXterm.UI.Controls.Layout;
using OmniXterm.UI.Controls.Terminal;
using Xunit;
using static OmniXterm.UiTests.WorkspaceUiTestHelpers;

namespace OmniXterm.UiTests;

public sealed class WorkspaceLayoutUiTests
{
    [AvaloniaFact]
    public async Task Recursive_Horizontal_And_Vertical_Splits_Preserve_Existing_TerminalHostView_Instances()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var window = CreateTestWindow(coordinator);
        window.Show();
        FlushUi();

        try
        {
            WorkspaceTab tab = Assert.Single(window.Workspace.Tabs);
            string pane0 = tab.FocusedPaneId;
            TerminalHostView host0 = tab.GetHost(pane0);
            var session0 = new FakePtySession();
            await host0.SessionController.AttachAndStartAsync(session0);

            string pane1 = window.Workspace.SplitActivePane(SplitOrientation.Horizontal, 0.45);
            TerminalHostView host1 = tab.GetHost(pane1);
            var session1 = new FakePtySession();
            await host1.SessionController.AttachAndStartAsync(session1);

            string pane2 = window.Workspace.SplitActivePane(SplitOrientation.Vertical, 0.6);
            TerminalHostView host2 = tab.GetHost(pane2);
            FlushUi();

            Assert.Equal(3, tab.PaneCount);
            Assert.Same(host0, tab.GetHost(pane0));
            Assert.Same(host1, tab.GetHost(pane1));
            Assert.Same(host2, tab.GetHost(pane2));
            Assert.False(session0.IsDisposed);
            Assert.False(session1.IsDisposed);

            Assert.NotNull(window.Workspace.SplitContainer.TryGetPaneBorder(pane0));
            Assert.NotNull(window.Workspace.SplitContainer.TryGetPaneBorder(pane1));
            Assert.NotNull(window.Workspace.SplitContainer.TryGetPaneBorder(pane2));

            var outerBranch = Assert.IsType<SplitBranchNode>(tab.RootNode);
            var innerBranch = Assert.IsType<SplitBranchNode>(outerBranch.Second);
            Assert.NotNull(window.Workspace.SplitContainer.TryGetBranchSplitter(outerBranch.NodeId));
            Assert.NotNull(window.Workspace.SplitContainer.TryGetBranchSplitter(innerBranch.NodeId));
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task Grid_Presets_1_2_4_6_9_Create_Exact_Panes_And_Dispose_Removed_Panes_Cleanly()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var window = CreateTestWindow(coordinator);
        window.Show();
        FlushUi();

        try
        {
            WorkspaceTab tab = Assert.Single(window.Workspace.Tabs);
            string originalPaneId = tab.FocusedPaneId;
            TerminalHostView originalHost = tab.GetHost(originalPaneId);
            var originalSession = new FakePtySession();
            await originalHost.SessionController.AttachAndStartAsync(originalSession);

            await window.Workspace.ApplyGridPresetAsync(GridLayoutPreset.TwoHorizontal);
            Assert.Equal(2, tab.PaneCount);
            Assert.Same(originalHost, tab.GetHost(originalPaneId));

            await window.Workspace.ApplyGridPresetAsync(GridLayoutPreset.Grid2x2);
            Assert.Equal(4, tab.PaneCount);
            Assert.Same(originalHost, tab.GetHost(originalPaneId));

            await window.Workspace.ApplyGridPresetAsync(GridLayoutPreset.Grid3x2);
            Assert.Equal(6, tab.PaneCount);

            await window.Workspace.ApplyGridPresetAsync(GridLayoutPreset.Grid3x3);
            Assert.Equal(9, tab.PaneCount);

            // Attach a live session to the last pane so contraction verifies disposal
            SplitLeafNode lastLeaf = tab.GetLeaves()[^1];
            var extraSession = new FakePtySession();
            await tab.GetHost(lastLeaf.PaneId).SessionController.AttachAndStartAsync(extraSession);

            await window.Workspace.ApplyGridPresetAsync(GridLayoutPreset.Single);
            FlushUi();

            Assert.Equal(1, tab.PaneCount);
            Assert.Same(originalHost, tab.GetHost(originalPaneId));
            Assert.False(originalSession.IsDisposed);
            Assert.True(extraSession.IsDisposed);
            Assert.Equal(1, extraSession.DisposeCallCount);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task Focus_Switching_Via_AltArrow_And_Pane_Click_Updates_Active_Border_And_Target()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var window = CreateTestWindow(coordinator);
        window.Show();
        FlushUi();

        try
        {
            await window.Workspace.ApplyGridPresetAsync(GridLayoutPreset.Grid2x2);
            FlushUi();

            WorkspaceTab tab = Assert.Single(window.Workspace.Tabs);
            IReadOnlyList<SplitLeafNode> leaves = tab.GetLeaves();
            string p0 = leaves[0].PaneId;
            string p1 = leaves[1].PaneId;
            string p2 = leaves[2].PaneId;
            string p3 = leaves[3].PaneId;

            Assert.True(tab.FocusPane(p0));
            FlushUi();
            AssertActiveBorderColor(window.Workspace.SplitContainer, p0, expectedActive: true);
            AssertActiveBorderColor(window.Workspace.SplitContainer, p1, expectedActive: false);

            window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.Alt);
            FlushUi();
            Assert.Equal(p1, tab.FocusedPaneId);
            AssertActiveBorderColor(window.Workspace.SplitContainer, p1, expectedActive: true);

            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Alt);
            FlushUi();
            Assert.Equal(p3, tab.FocusedPaneId);

            window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
            FlushUi();
            Assert.Equal(p2, tab.FocusedPaneId);

            window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.Alt);
            FlushUi();
            Assert.Equal(p0, tab.FocusedPaneId);

            ClickPaneBorder(window.Workspace.SplitContainer, p3);
            Assert.Equal(p3, tab.FocusedPaneId);
            AssertActiveBorderColor(window.Workspace.SplitContainer, p3, expectedActive: true);
            AssertActiveBorderColor(window.Workspace.SplitContainer, p0, expectedActive: false);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task Closing_Pane_Disposes_Only_Closed_Pane_And_Keeps_Siblings_Live()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var window = CreateTestWindow(coordinator);
        window.Show();
        FlushUi();

        try
        {
            WorkspaceTab tab = Assert.Single(window.Workspace.Tabs);
            string pane0 = tab.FocusedPaneId;
            string pane1 = window.Workspace.SplitActivePane(SplitOrientation.Horizontal);
            string pane2 = window.Workspace.SplitActivePane(SplitOrientation.Vertical);

            var s0 = new FakePtySession();
            var s1 = new FakePtySession();
            var s2 = new FakePtySession();
            await tab.GetHost(pane0).SessionController.AttachAndStartAsync(s0);
            await tab.GetHost(pane1).SessionController.AttachAndStartAsync(s1);
            await tab.GetHost(pane2).SessionController.AttachAndStartAsync(s2);

            TerminalHostView host0 = tab.GetHost(pane0);
            TerminalHostView host2 = tab.GetHost(pane2);

            Assert.True(await tab.ClosePaneAsync(pane1));
            FlushUi();

            Assert.Equal(2, tab.PaneCount);
            Assert.True(s1.IsDisposed);
            Assert.False(s0.IsDisposed);
            Assert.False(s2.IsDisposed);
            Assert.Same(host0, tab.GetHost(pane0));
            Assert.Same(host2, tab.GetHost(pane2));

            Assert.True(await tab.ClosePaneAsync(pane2));
            Assert.Equal(1, tab.PaneCount);
            Assert.True(s2.IsDisposed);
            Assert.False(s0.IsDisposed);
            Assert.Equal(pane0, tab.FocusedPaneId);

            // Last pane cannot be closed via ClosePaneAsync
            Assert.False(await tab.ClosePaneAsync(pane0));
            Assert.False(s0.IsDisposed);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task Resizing_Via_Splitter_And_Branch_Handles_NaN_Extremes_And_Tiny_Containers_Without_Recreating_Hosts()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var window = CreateTestWindow(coordinator);
        window.Show();
        FlushUi();

        try
        {
            WorkspaceTab tab = Assert.Single(window.Workspace.Tabs);
            string pane0 = tab.FocusedPaneId;
            string pane1 = window.Workspace.SplitActivePane(SplitOrientation.Horizontal, 0.5);
            FlushUi();

            TerminalHostView host0 = tab.GetHost(pane0);
            TerminalHostView host1 = tab.GetHost(pane1);

            var branch = Assert.IsType<SplitBranchNode>(tab.RootNode);
            Grid grid = Assert.IsType<Grid>(window.Workspace.SplitContainer.TryGetBranchGrid(branch.NodeId));

            // Resize via splitter helper (simulates GridSplitter completion)
            window.Workspace.SplitContainer.ApplySplitterResize(branch.NodeId, 300, 700);
            Assert.Equal(0.3, Assert.IsType<SplitBranchNode>(tab.RootNode).SplitRatio, precision: 4);
            Assert.Equal(0.3, grid.ColumnDefinitions[0].Width.Value, precision: 4);

            // Extreme & NaN guards
            tab.ResizeBranch(branch.NodeId, double.NaN);
            Assert.Equal(0.5, Assert.IsType<SplitBranchNode>(tab.RootNode).SplitRatio, precision: 4);

            tab.ResizeBranch(branch.NodeId, 0.01);
            Assert.Equal(0.1, Assert.IsType<SplitBranchNode>(tab.RootNode).SplitRatio, precision: 4);

            tab.ResizeBranch(branch.NodeId, 0.99);
            Assert.Equal(0.9, Assert.IsType<SplitBranchNode>(tab.RootNode).SplitRatio, precision: 4);

            // Zero / tiny container sizes must be ignored safely
            window.Workspace.SplitContainer.ApplySplitterResize(branch.NodeId, 0, 0);
            Assert.Equal(0.9, Assert.IsType<SplitBranchNode>(tab.RootNode).SplitRatio, precision: 4);

            window.Workspace.SplitContainer.Measure(new Size(0, 0));
            window.Workspace.SplitContainer.Arrange(new Rect(0, 0, 0, 0));
            FlushUi();

            // Hosts were NEVER recreated
            Assert.Same(host0, tab.GetHost(pane0));
            Assert.Same(host1, tab.GetHost(pane1));
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
        }
    }
}
