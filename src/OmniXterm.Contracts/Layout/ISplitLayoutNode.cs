namespace OmniXterm.Contracts.Layout;

public enum SplitOrientation
{
    Horizontal = 0,
    Vertical = 1,
}

public enum GridLayoutPreset
{
    Single = 1,
    TwoHorizontal = 2,
    TwoVertical = 3,
    Grid2x2 = 4,
    Grid3x2 = 6,
    Grid3x3 = 9,
}

public enum FocusDirection
{
    Left = 0,
    Right = 1,
    Up = 2,
    Down = 3,
    Next = 4,
    Previous = 5,
}

public interface ISplitLayoutNode
{
    string NodeId { get; }
}

public sealed record SplitLeafNode(
    string NodeId,
    string PaneId,
    string? SessionTabId = null) : ISplitLayoutNode;

public sealed record SplitBranchNode(
    string NodeId,
    SplitOrientation Orientation,
    double SplitRatio,
    ISplitLayoutNode First,
    ISplitLayoutNode Second) : ISplitLayoutNode
{
    public const double MinSplitRatio = 0.1;

    public const double MaxSplitRatio = 0.9;

    public static double ClampRatio(double ratio) =>
        Math.Clamp(ratio, MinSplitRatio, MaxSplitRatio);
}

public sealed record WorkspaceTabDescriptor(
    string TabId,
    string Title,
    string WindowId,
    ISplitLayoutNode RootNode,
    string? FocusedPaneId = null,
    bool IsFocusMode = false,
    Guid? SessionId = null);

public interface ISplitLayoutTreeService
{
    ISplitLayoutNode SplitPane(
        ISplitLayoutNode root,
        string targetPaneId,
        SplitOrientation orientation,
        string newPaneId,
        double ratio = 0.5);

    ISplitLayoutNode? ClosePane(ISplitLayoutNode root, string paneId);

    ISplitLayoutNode ResizeBranch(ISplitLayoutNode root, string branchNodeId, double newRatio);

    ISplitLayoutNode CreatePreset(GridLayoutPreset preset, Func<int, string> paneIdFactory);

    IReadOnlyList<SplitLeafNode> GetLeaves(ISplitLayoutNode root);

    string? GetAdjacentPaneId(ISplitLayoutNode root, string currentPaneId, FocusDirection direction);
}
