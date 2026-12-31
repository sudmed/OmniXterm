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

public sealed class WorkspaceLayoutQaEdgeTests
{
    [AvaloniaFact]
    public async Task Deep_SixLevel_Recursive_Split_Closing_Interior_Leaf_Promotes_Sibling_And_Preserves_Sessions()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var window = CreateTestWindow(coordinator);
        window.Show();
        FlushUi();

        try
        {
            WorkspaceTab tab = Assert.Single(window.Workspace.Tabs);
            var paneIds = new List<string> { tab.FocusedPaneId };
            SplitOrientation[] orientations =
            [
                SplitOrientation.Horizontal,
                SplitOrientation.Vertical,
                SplitOrientation.Horizontal,
                SplitOrientation.Vertical,
                SplitOrientation.Horizontal,
                SplitOrientation.Vertical,
            ];

            foreach (SplitOrientation orientation in orientations)
            {
                paneIds.Add(window.Workspace.SplitActivePane(orientation, 0.5));
            }

            FlushUi();
            Assert.Equal(7, tab.PaneCount);

            var hosts = new Dictionary<string, TerminalHostView>();
            var sessions = new Dictionary<string, FakePtySession>();
            foreach (string paneId in paneIds)
            {
                TerminalHostView host = tab.GetHost(paneId);
                var session = new FakePtySession();
                await host.SessionController.AttachAndStartAsync(session);
                hosts[paneId] = host;
                sessions[paneId] = session;
            }

            // Close interior leaf at depth 4 (index 3) and depth 2 (index 1)
            string interiorA = paneIds[3];
            string interiorB = paneIds[1];
            Assert.True(await tab.ClosePaneAsync(interiorA));
            Assert.True(await tab.ClosePaneAsync(interiorB));
            FlushUi();

            Assert.Equal(5, tab.PaneCount);
            Assert.True(sessions[interiorA].IsDisposed);
            Assert.Equal(1, sessions[interiorA].DisposeCallCount);
            Assert.True(sessions[interiorB].IsDisposed);
            Assert.Equal(1, sessions[interiorB].DisposeCallCount);

            foreach (string survivor in paneIds.Where(id => id != interiorA && id != interiorB))
            {
                Assert.Same(hosts[survivor], tab.GetHost(survivor));
                Assert.False(sessions[survivor].IsDisposed);
                Assert.Equal(0, sessions[survivor].DisposeCallCount);
            }

            // Verify promoted sibling still renders live output (may wrap across narrow pane columns)
            sessions[paneIds[4]].EmitOutput("PROMOTED_SIBLING_ALIVE");
            FlushUi();
            Assert.Contains("PROMOTED_SIBLING_ALIVE", ReadJoinedRows(hosts[paneIds[4]], 4));
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task All_Grid_Presets_Including_TwoVertical_And_9To1_Dispose_All_Eight_Removed_Sessions()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var window = CreateTestWindow(coordinator);
        window.Show();
        FlushUi();

        try
        {
            WorkspaceTab tab = Assert.Single(window.Workspace.Tabs);
            string survivingPaneId = tab.FocusedPaneId;
            TerminalHostView survivingHost = tab.GetHost(survivingPaneId);
            var survivingSession = new FakePtySession();
            await survivingHost.SessionController.AttachAndStartAsync(survivingSession);

            await window.Workspace.ApplyGridPresetAsync(GridLayoutPreset.TwoHorizontal);
            Assert.Equal(2, tab.PaneCount);
            Assert.Equal(SplitOrientation.Horizontal, Assert.IsType<SplitBranchNode>(tab.RootNode).Orientation);

            await window.Workspace.ApplyGridPresetAsync(GridLayoutPreset.TwoVertical);
            Assert.Equal(2, tab.PaneCount);
            Assert.Equal(SplitOrientation.Vertical, Assert.IsType<SplitBranchNode>(tab.RootNode).Orientation);
            Assert.Same(survivingHost, tab.GetHost(survivingPaneId));

            await window.Workspace.ApplyGridPresetAsync(GridLayoutPreset.Grid2x2);
            Assert.Equal(4, tab.PaneCount);

            await window.Workspace.ApplyGridPresetAsync(GridLayoutPreset.Grid3x2);
            Assert.Equal(6, tab.PaneCount);

            await window.Workspace.ApplyGridPresetAsync(GridLayoutPreset.Grid3x3);
            FlushUi();
            Assert.Equal(9, tab.PaneCount);

            // Attach live FakePtySessions to ALL 8 newly created panes
            var removedSessions = new List<FakePtySession>();
            foreach (SplitLeafNode leaf in tab.GetLeaves())
            {
                if (leaf.PaneId == survivingPaneId)
                {
                    continue;
                }

                var session = new FakePtySession();
                await tab.GetHost(leaf.PaneId).SessionController.AttachAndStartAsync(session);
                removedSessions.Add(session);
            }

            Assert.Equal(8, removedSessions.Count);

            await window.Workspace.ApplyGridPresetAsync(GridLayoutPreset.Single);
            FlushUi();

            Assert.Equal(1, tab.PaneCount);
            Assert.Same(survivingHost, tab.GetHost(survivingPaneId));
            Assert.False(survivingSession.IsDisposed);
            Assert.Equal(0, survivingSession.DisposeCallCount);
            Assert.All(removedSessions, s =>
            {
                Assert.True(s.IsDisposed);
                Assert.Equal(1, s.DisposeCallCount);
            });

            survivingSession.EmitOutput("SURVIVOR_OK");
            FlushUi();
            Assert.Contains("SURVIVOR_OK", ReadRowText(survivingHost, 0));
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task Directional_Focus_Switching_Across_3x3_Grid_Boundary_Clamping_And_Click_Focus()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var window = CreateTestWindow(coordinator);
        window.Show();
        FlushUi();

        try
        {
            await window.Workspace.ApplyGridPresetAsync(GridLayoutPreset.Grid3x3);
            FlushUi();

            WorkspaceTab tab = Assert.Single(window.Workspace.Tabs);
            string[] p = tab.GetLeaves().Select(l => l.PaneId).ToArray();
            Assert.Equal(9, p.Length);

            // Center pane p[4] navigates Left, Right, Up, Down across 3x3
            Assert.True(tab.FocusPane(p[4]));
            FlushUi();
            AssertActiveBorderColor(window.Workspace.SplitContainer, p[4], expectedActive: true);

            window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
            FlushUi();
            Assert.Equal(p[3], tab.FocusedPaneId);

            window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.Alt);
            FlushUi();
            Assert.Equal(p[0], tab.FocusedPaneId);

            // Outer boundary clamping: Left/Up from top-left stays at p[0]
            window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
            window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.Alt);
            FlushUi();
            Assert.Equal(p[0], tab.FocusedPaneId);

            window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.Alt);
            window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.Alt);
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Alt);
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Alt);
            FlushUi();
            Assert.Equal(p[8], tab.FocusedPaneId);

            // Click-to-focus on bottom-left pane p[6]
            ClickPaneBorder(window.Workspace.SplitContainer, p[6]);
            Assert.Equal(p[6], tab.FocusedPaneId);
            AssertActiveBorderColor(window.Workspace.SplitContainer, p[6], expectedActive: true);
            AssertActiveBorderColor(window.Workspace.SplitContainer, p[8], expectedActive: false);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task ResizeBranch_And_Splitter_Extreme_Ratios_Vertical_And_Tiny_Bounds_Do_Not_Crash()
    {
        var coordinator = new WorkspaceWindowCoordinator();
        var window = CreateTestWindow(coordinator);
        window.Show();
        FlushUi();

        try
        {
            WorkspaceTab tab = Assert.Single(window.Workspace.Tabs);
            string p0 = tab.FocusedPaneId;
            string p1 = window.Workspace.SplitActivePane(SplitOrientation.Horizontal, 0.5);
            string p2 = window.Workspace.SplitActivePane(SplitOrientation.Vertical, 0.5);
            FlushUi();

            TerminalHostView h0 = tab.GetHost(p0);
            TerminalHostView h1 = tab.GetHost(p1);
            TerminalHostView h2 = tab.GetHost(p2);

            var outer = Assert.IsType<SplitBranchNode>(tab.RootNode);
            var inner = Assert.IsType<SplitBranchNode>(outer.Second);
            Grid verticalGrid = Assert.IsType<Grid>(window.Workspace.SplitContainer.TryGetBranchGrid(inner.NodeId));

            // Extreme ratios on outer (Horizontal) and inner (Vertical) branches
            (double input, double expected)[] cases =
            [
                (0.0, 0.1),
                (1.0, 0.9),
                (-5.0, 0.1),
                (double.NaN, 0.5),
                (double.PositiveInfinity, 0.5),
                (double.NegativeInfinity, 0.5),
            ];

            foreach ((double input, double expected) in cases)
            {
                tab.ResizeBranch(outer.NodeId, input);
                Assert.Equal(expected, Assert.IsType<SplitBranchNode>(tab.RootNode).SplitRatio, precision: 4);

                tab.ResizeBranch(inner.NodeId, input);
                var currentOuter = Assert.IsType<SplitBranchNode>(tab.RootNode);
                Assert.Equal(expected, Assert.IsType<SplitBranchNode>(currentOuter.Second).SplitRatio, precision: 4);
            }

            // Vertical GridSplitter resize updates RowDefinitions cleanly
            window.Workspace.SplitContainer.ApplySplitterResize(inner.NodeId, 250, 750);
            var updatedInner = Assert.IsType<SplitBranchNode>(Assert.IsType<SplitBranchNode>(tab.RootNode).Second);
            Assert.Equal(0.25, updatedInner.SplitRatio, precision: 4);
            Assert.Equal(0.25, verticalGrid.RowDefinitions[0].Height.Value, precision: 4);

            // Invalid/non-finite/zero splitter lengths are ignored safely without corrupting ratio
            window.Workspace.SplitContainer.ApplySplitterResize(inner.NodeId, double.NaN, 100);
            window.Workspace.SplitContainer.ApplySplitterResize(inner.NodeId, double.PositiveInfinity, 100);
            window.Workspace.SplitContainer.ApplySplitterResize(inner.NodeId, 0, 0);
            Assert.Equal(0.25, Assert.IsType<SplitBranchNode>(Assert.IsType<SplitBranchNode>(tab.RootNode).Second).SplitRatio, precision: 4);

            // Negative splitter length never crashes and keeps ratio strictly within [0.1, 0.9]
            window.Workspace.SplitContainer.ApplySplitterResize(inner.NodeId, -5, 100);
            double afterNegative = Assert.IsType<SplitBranchNode>(Assert.IsType<SplitBranchNode>(tab.RootNode).Second).SplitRatio;
            Assert.InRange(afterNegative, SplitBranchNode.MinSplitRatio, SplitBranchNode.MaxSplitRatio);

            // Zero and tiny 10x10 container bounds must measure & arrange without crash
            foreach (Size size in new[] { new Size(0, 0), new Size(10, 10), new Size(800, 600) })
            {
                window.Workspace.SplitContainer.Measure(size);
                window.Workspace.SplitContainer.Arrange(new Rect(size));
                FlushUi();
            }

            Assert.Same(h0, tab.GetHost(p0));
            Assert.Same(h1, tab.GetHost(p1));
            Assert.Same(h2, tab.GetHost(p2));
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
        }
    }
}
