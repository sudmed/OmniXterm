using OmniXterm.Contracts.Layout;
using OmniXterm.Core.Layout;
using Xunit;

namespace OmniXterm.UnitTests.Layout;

public sealed class SplitLayoutTreeServiceTests
{
    private readonly SplitLayoutTreeService _service = new();

    [Fact]
    public void CreateSingle_Creates_Leaf_With_Expected_Identifiers()
    {
        SplitLeafNode leaf = _service.CreateSingle("pane-1", "tab-1");

        Assert.False(string.IsNullOrWhiteSpace(leaf.NodeId));
        Assert.Equal("pane-1", leaf.PaneId);
        Assert.Equal("tab-1", leaf.SessionTabId);
    }

    [Fact]
    public void SplitPane_Supports_Arbitrary_Recursive_Horizontal_And_Vertical_Splits()
    {
        ISplitLayoutNode root = _service.CreateSingle("p0");
        root = _service.SplitPane(root, "p0", SplitOrientation.Horizontal, "p1", 0.4);
        root = _service.SplitPane(root, "p1", SplitOrientation.Vertical, "p2", 0.6);
        root = _service.SplitPane(root, "p2", SplitOrientation.Horizontal, "p3", 0.5);
        root = _service.SplitPane(root, "p0", SplitOrientation.Vertical, "p4", 0.3);

        IReadOnlyList<SplitLeafNode> leaves = _service.EnumerateLeaves(root);
        Assert.Equal(["p0", "p4", "p1", "p2", "p3"], leaves.Select(l => l.PaneId).ToArray());

        var topBranch = Assert.IsType<SplitBranchNode>(root);
        Assert.Equal(SplitOrientation.Horizontal, topBranch.Orientation);
        Assert.Equal(0.4, topBranch.SplitRatio, precision: 6);
    }

    [Fact]
    public void SplitPane_Rejects_Duplicate_NewPaneId_And_Missing_TargetPaneId()
    {
        ISplitLayoutNode root = _service.CreateSingle("p0");

        Assert.Throws<InvalidOperationException>(() =>
            _service.SplitPane(root, "p0", SplitOrientation.Horizontal, "p0"));

        Assert.Throws<KeyNotFoundException>(() =>
            _service.SplitPane(root, "missing", SplitOrientation.Vertical, "p1"));
    }

    [Theory]
    [InlineData(double.NaN, 0.5)]
    [InlineData(double.PositiveInfinity, 0.5)]
    [InlineData(double.NegativeInfinity, 0.5)]
    [InlineData(-10.0, 0.1)]
    [InlineData(0.0, 0.1)]
    [InlineData(0.099, 0.1)]
    [InlineData(0.1, 0.1)]
    [InlineData(0.35, 0.35)]
    [InlineData(0.9, 0.9)]
    [InlineData(0.901, 0.9)]
    [InlineData(99.0, 0.9)]
    public void ResizeBranch_Sanitizes_NonFinite_And_Clamps_Extreme_Ratios(double inputRatio, double expectedRatio)
    {
        ISplitLayoutNode root = _service.CreateSingle("p0");
        var branch = Assert.IsType<SplitBranchNode>(
            _service.SplitPane(root, "p0", SplitOrientation.Horizontal, "p1", 0.5));

        ISplitLayoutNode resized = _service.ResizeBranch(branch, branch.NodeId, inputRatio);
        var updatedBranch = Assert.IsType<SplitBranchNode>(resized);

        Assert.Equal(expectedRatio, updatedBranch.SplitRatio, precision: 6);
    }

    [Theory]
    [InlineData(double.NaN, 0.5)]
    [InlineData(double.PositiveInfinity, 0.5)]
    [InlineData(-1.0, 0.1)]
    [InlineData(5.0, 0.9)]
    public void SplitPane_Sanitizes_NonFinite_And_Extreme_Ratios(double inputRatio, double expectedRatio)
    {
        ISplitLayoutNode root = _service.CreateSingle("p0");
        var branch = Assert.IsType<SplitBranchNode>(
            _service.SplitPane(root, "p0", SplitOrientation.Vertical, "p1", inputRatio));

        Assert.Equal(expectedRatio, branch.SplitRatio, precision: 6);
    }

    [Fact]
    public void ResizeBranch_Updates_Only_Targeted_Nested_Branch()
    {
        ISplitLayoutNode root = _service.CreateSingle("p0");
        root = _service.SplitPane(root, "p0", SplitOrientation.Horizontal, "p1", 0.5);
        root = _service.SplitPane(root, "p1", SplitOrientation.Vertical, "p2", 0.5);

        var outer = Assert.IsType<SplitBranchNode>(root);
        var inner = Assert.IsType<SplitBranchNode>(outer.Second);

        var updated = Assert.IsType<SplitBranchNode>(_service.ResizeBranch(root, inner.NodeId, 0.72));
        Assert.Equal(0.5, updated.SplitRatio, precision: 6);
        Assert.Equal(0.72, Assert.IsType<SplitBranchNode>(updated.Second).SplitRatio, precision: 6);

        ISplitLayoutNode unchanged = _service.ResizeBranch(updated, "unknown-branch", 0.25);
        Assert.Same(updated, unchanged);
    }

    [Fact]
    public void ClosePane_Collapses_Parent_Branch_And_Returns_Null_When_Last_Leaf_Closed()
    {
        SplitLeafNode single = _service.CreateSingle("p0");
        Assert.Null(_service.ClosePane(single, "p0"));
        Assert.Same(single, _service.ClosePane(single, "other"));

        ISplitLayoutNode root = _service.SplitPane(single, "p0", SplitOrientation.Horizontal, "p1");
        root = _service.SplitPane(root, "p1", SplitOrientation.Vertical, "p2");

        ISplitLayoutNode? afterCloseP1 = _service.ClosePane(root, "p1");
        Assert.NotNull(afterCloseP1);
        Assert.Equal(["p0", "p2"], _service.GetLeaves(afterCloseP1!).Select(l => l.PaneId).ToArray());

        ISplitLayoutNode? afterCloseP0 = _service.ClosePane(afterCloseP1!, "p0");
        var remainingLeaf = Assert.IsType<SplitLeafNode>(afterCloseP0);
        Assert.Equal("p2", remainingLeaf.PaneId);
    }

    [Theory]
    [InlineData(GridLayoutPreset.Single, 1)]
    [InlineData(GridLayoutPreset.TwoHorizontal, 2)]
    [InlineData(GridLayoutPreset.TwoVertical, 2)]
    [InlineData(GridLayoutPreset.Grid2x2, 4)]
    [InlineData(GridLayoutPreset.Grid3x2, 6)]
    [InlineData(GridLayoutPreset.Grid3x3, 9)]
    public void CreateGridPreset_Generates_Expected_Leaf_Count_And_Order(GridLayoutPreset preset, int expectedCount)
    {
        ISplitLayoutNode root = _service.CreateGridPreset(preset, index => $"pane-{index}");
        IReadOnlyList<SplitLeafNode> leaves = _service.GetLeaves(root);

        Assert.Equal(expectedCount, leaves.Count);
        Assert.Equal(
            Enumerable.Range(0, expectedCount).Select(i => $"pane-{i}").ToArray(),
            leaves.Select(l => l.PaneId).ToArray());
    }

    [Fact]
    public void CreatePreset_Rejects_Duplicate_Factory_Ids_And_Invalid_Preset()
    {
        Assert.Throws<InvalidOperationException>(() =>
            _service.CreatePreset(GridLayoutPreset.Grid2x2, _ => "dup"));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            _service.CreatePreset((GridLayoutPreset)999, i => $"p-{i}"));
    }

    [Fact]
    public void FindAdjacentPane_Navigates_3x3_Grid_Accurately_In_All_Directions()
    {
        // Grid3x3 reading order:
        // p0 p1 p2
        // p3 p4 p5
        // p6 p7 p8
        ISplitLayoutNode root = _service.CreatePreset(GridLayoutPreset.Grid3x3, i => $"p{i}");

        Assert.Equal("p3", _service.FindAdjacentPane(root, "p4", FocusDirection.Left));
        Assert.Equal("p5", _service.FindAdjacentPane(root, "p4", FocusDirection.Right));
        Assert.Equal("p1", _service.FindAdjacentPane(root, "p4", FocusDirection.Up));
        Assert.Equal("p7", _service.FindAdjacentPane(root, "p4", FocusDirection.Down));

        Assert.Null(_service.FindAdjacentPane(root, "p0", FocusDirection.Left));
        Assert.Null(_service.FindAdjacentPane(root, "p0", FocusDirection.Up));
        Assert.Equal("p1", _service.FindAdjacentPane(root, "p0", FocusDirection.Right));
        Assert.Equal("p3", _service.FindAdjacentPane(root, "p0", FocusDirection.Down));

        Assert.Null(_service.FindAdjacentPane(root, "p8", FocusDirection.Right));
        Assert.Null(_service.FindAdjacentPane(root, "p8", FocusDirection.Down));
        Assert.Equal("p7", _service.FindAdjacentPane(root, "p8", FocusDirection.Left));
        Assert.Equal("p5", _service.FindAdjacentPane(root, "p8", FocusDirection.Up));
    }

    [Fact]
    public void FindAdjacentPane_Navigates_3x2_Grid_And_Asymmetric_Recursive_Splits()
    {
        // Grid3x2:
        // p0 p1 p2
        // p3 p4 p5
        ISplitLayoutNode grid6 = _service.CreatePreset(GridLayoutPreset.Grid3x2, i => $"p{i}");
        Assert.Equal("p2", _service.FindAdjacentPane(grid6, "p1", FocusDirection.Right));
        Assert.Equal("p4", _service.FindAdjacentPane(grid6, "p1", FocusDirection.Down));
        Assert.Equal("p5", _service.FindAdjacentPane(grid6, "p2", FocusDirection.Down));
        Assert.Null(_service.FindAdjacentPane(grid6, "p5", FocusDirection.Down));

        // Asymmetric: A on left, B top-right, C bottom-right
        ISplitLayoutNode asym = _service.CreateSingle("A");
        asym = _service.SplitPane(asym, "A", SplitOrientation.Horizontal, "B", 0.5);
        asym = _service.SplitPane(asym, "B", SplitOrientation.Vertical, "C", 0.5);

        Assert.Equal("A", _service.FindAdjacentPane(asym, "B", FocusDirection.Left));
        Assert.Equal("A", _service.FindAdjacentPane(asym, "C", FocusDirection.Left));
        Assert.Equal("C", _service.FindAdjacentPane(asym, "B", FocusDirection.Down));
        Assert.Equal("B", _service.FindAdjacentPane(asym, "C", FocusDirection.Up));
        Assert.Equal("B", _service.FindAdjacentPane(asym, "A", FocusDirection.Right));
    }

    [Fact]
    public void FindAdjacentPane_Supports_Next_And_Previous_WrapAround()
    {
        ISplitLayoutNode single = _service.CreateSingle("p0");
        Assert.Null(_service.FindAdjacentPane(single, "p0", FocusDirection.Next));
        Assert.Null(_service.FindAdjacentPane(single, "p0", FocusDirection.Previous));

        ISplitLayoutNode grid = _service.CreatePreset(GridLayoutPreset.Grid2x2, i => $"p{i}");
        Assert.Equal("p1", _service.FindAdjacentPane(grid, "p0", FocusDirection.Next));
        Assert.Equal("p0", _service.FindAdjacentPane(grid, "p3", FocusDirection.Next));
        Assert.Equal("p3", _service.FindAdjacentPane(grid, "p0", FocusDirection.Previous));
        Assert.Equal("p2", _service.FindAdjacentPane(grid, "p3", FocusDirection.Previous));
        Assert.Null(_service.FindAdjacentPane(grid, "missing", FocusDirection.Next));
    }
}
