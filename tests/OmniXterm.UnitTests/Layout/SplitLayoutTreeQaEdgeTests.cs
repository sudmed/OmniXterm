using OmniXterm.Contracts.Layout;
using OmniXterm.Core.Layout;
using Xunit;

namespace OmniXterm.UnitTests.Layout;

public sealed class SplitLayoutTreeQaEdgeTests
{
    private readonly ISplitLayoutTreeService _service = new SplitLayoutTreeService();

    [Fact]
    public void Deep_SixLevel_Alternating_HV_Splits_Promote_Sibling_When_Closing_Interior_Leaves()
    {
        ISplitLayoutNode root = _service.CreatePreset(GridLayoutPreset.Single, _ => "p0");
        SplitOrientation[] orientations =
        [
            SplitOrientation.Horizontal,
            SplitOrientation.Vertical,
            SplitOrientation.Horizontal,
            SplitOrientation.Vertical,
            SplitOrientation.Horizontal,
            SplitOrientation.Vertical,
        ];

        for (int i = 0; i < orientations.Length; i++)
        {
            root = _service.SplitPane(root, $"p{i}", orientations[i], $"p{i + 1}", 0.4 + (i * 0.05));
        }

        Assert.Equal(6, MeasureBranchDepth(root));
        Assert.Equal(["p0", "p1", "p2", "p3", "p4", "p5", "p6"], _service.GetLeaves(root).Select(l => l.PaneId).ToArray());

        // Closing interior leaf p3 promotes its sibling subtree (p4..p6) cleanly
        ISplitLayoutNode? afterCloseP3 = _service.ClosePane(root, "p3");
        Assert.NotNull(afterCloseP3);
        Assert.Equal(5, MeasureBranchDepth(afterCloseP3!));
        Assert.Equal(["p0", "p1", "p2", "p4", "p5", "p6"], _service.GetLeaves(afterCloseP3!).Select(l => l.PaneId).ToArray());

        // Original immutable tree snapshot remains unchanged
        Assert.Equal(7, _service.GetLeaves(root).Count);

        // Close remaining leaves in interior-first order down to single leaf and null
        ISplitLayoutNode? current = afterCloseP3;
        foreach (string paneId in new[] { "p1", "p5", "p2", "p4", "p0" })
        {
            current = _service.ClosePane(current!, paneId);
            Assert.NotNull(current);
        }

        var lastLeaf = Assert.IsType<SplitLeafNode>(current);
        Assert.Equal("p6", lastLeaf.PaneId);
        Assert.Null(_service.ClosePane(current!, "p6"));
    }

    [Fact]
    public void TwoHorizontal_And_TwoVertical_Presets_Use_Expected_Orientations_And_Adjacency()
    {
        ISplitLayoutNode twoH = _service.CreatePreset(GridLayoutPreset.TwoHorizontal, i => $"h{i}");
        var branchH = Assert.IsType<SplitBranchNode>(twoH);
        Assert.Equal(SplitOrientation.Horizontal, branchH.Orientation);
        Assert.Equal("h1", _service.GetAdjacentPaneId(twoH, "h0", FocusDirection.Right));
        Assert.Equal("h0", _service.GetAdjacentPaneId(twoH, "h1", FocusDirection.Left));
        Assert.Null(_service.GetAdjacentPaneId(twoH, "h0", FocusDirection.Down));
        Assert.Null(_service.GetAdjacentPaneId(twoH, "h0", FocusDirection.Up));

        ISplitLayoutNode twoV = _service.CreatePreset(GridLayoutPreset.TwoVertical, i => $"v{i}");
        var branchV = Assert.IsType<SplitBranchNode>(twoV);
        Assert.Equal(SplitOrientation.Vertical, branchV.Orientation);
        Assert.Equal("v1", _service.GetAdjacentPaneId(twoV, "v0", FocusDirection.Down));
        Assert.Equal("v0", _service.GetAdjacentPaneId(twoV, "v1", FocusDirection.Up));
        Assert.Null(_service.GetAdjacentPaneId(twoV, "v0", FocusDirection.Right));
        Assert.Null(_service.GetAdjacentPaneId(twoV, "v0", FocusDirection.Left));
    }

    [Fact]
    public void Grid2x2_Directional_Focus_Clamps_At_Outer_Boundaries_And_Moves_Accurately()
    {
        ISplitLayoutNode grid = _service.CreatePreset(GridLayoutPreset.Grid2x2, i => $"p{i}");

        Assert.Null(_service.GetAdjacentPaneId(grid, "p0", FocusDirection.Left));
        Assert.Null(_service.GetAdjacentPaneId(grid, "p0", FocusDirection.Up));
        Assert.Equal("p1", _service.GetAdjacentPaneId(grid, "p0", FocusDirection.Right));
        Assert.Equal("p2", _service.GetAdjacentPaneId(grid, "p0", FocusDirection.Down));

        Assert.Equal("p0", _service.GetAdjacentPaneId(grid, "p1", FocusDirection.Left));
        Assert.Null(_service.GetAdjacentPaneId(grid, "p1", FocusDirection.Right));
        Assert.Equal("p3", _service.GetAdjacentPaneId(grid, "p1", FocusDirection.Down));

        Assert.Equal("p0", _service.GetAdjacentPaneId(grid, "p2", FocusDirection.Up));
        Assert.Equal("p3", _service.GetAdjacentPaneId(grid, "p2", FocusDirection.Right));
        Assert.Null(_service.GetAdjacentPaneId(grid, "p2", FocusDirection.Down));

        Assert.Equal("p2", _service.GetAdjacentPaneId(grid, "p3", FocusDirection.Left));
        Assert.Equal("p1", _service.GetAdjacentPaneId(grid, "p3", FocusDirection.Up));
        Assert.Null(_service.GetAdjacentPaneId(grid, "p3", FocusDirection.Right));
        Assert.Null(_service.GetAdjacentPaneId(grid, "p3", FocusDirection.Down));
    }

    [Theory]
    [InlineData(-5.0, 0.1)]
    [InlineData(0.0, 0.1)]
    [InlineData(0.1, 0.1)]
    [InlineData(0.5, 0.5)]
    [InlineData(0.9, 0.9)]
    [InlineData(1.0, 0.9)]
    [InlineData(5.0, 0.9)]
    public void SplitBranchNode_ClampRatio_Enforces_Valid_Range(double input, double expected)
    {
        Assert.Equal(expected, SplitBranchNode.ClampRatio(input), precision: 6);
    }

    [Theory]
    [InlineData(0.0, 0.1)]
    [InlineData(1.0, 0.9)]
    [InlineData(-5.0, 0.1)]
    [InlineData(double.NaN, 0.5)]
    [InlineData(double.PositiveInfinity, 0.5)]
    [InlineData(double.NegativeInfinity, 0.5)]
    public void ResizeBranch_DeeplyNested_Handles_Extreme_Ratios_Without_Mutating_Ancestors(double input, double expected)
    {
        ISplitLayoutNode root = _service.CreatePreset(GridLayoutPreset.Single, _ => "p0");
        root = _service.SplitPane(root, "p0", SplitOrientation.Horizontal, "p1", 0.35);
        root = _service.SplitPane(root, "p1", SplitOrientation.Vertical, "p2", 0.65);

        var outer = Assert.IsType<SplitBranchNode>(root);
        var inner = Assert.IsType<SplitBranchNode>(outer.Second);

        var updatedOuter = Assert.IsType<SplitBranchNode>(_service.ResizeBranch(root, inner.NodeId, input));
        var updatedInner = Assert.IsType<SplitBranchNode>(updatedOuter.Second);

        Assert.Equal(0.35, updatedOuter.SplitRatio, precision: 6);
        Assert.Equal(expected, updatedInner.SplitRatio, precision: 6);
        Assert.Equal(0.65, inner.SplitRatio, precision: 6);
    }

    [Fact]
    public void Single_Preset_And_Unknown_PaneId_Return_Null_For_All_Focus_Directions()
    {
        ISplitLayoutNode single = _service.CreatePreset(GridLayoutPreset.Single, _ => "only");
        foreach (FocusDirection direction in Enum.GetValues<FocusDirection>())
        {
            Assert.Null(_service.GetAdjacentPaneId(single, "only", direction));
            Assert.Null(_service.GetAdjacentPaneId(single, "unknown", direction));
        }

        ISplitLayoutNode? unchanged = _service.ClosePane(single, "missing");
        Assert.Same(single, unchanged);
    }

    private static int MeasureBranchDepth(ISplitLayoutNode node) =>
        node switch
        {
            SplitLeafNode => 0,
            SplitBranchNode b => 1 + Math.Max(MeasureBranchDepth(b.First), MeasureBranchDepth(b.Second)),
            _ => throw new InvalidOperationException($"Unexpected node type: {node.GetType().Name}"),
        };
}
