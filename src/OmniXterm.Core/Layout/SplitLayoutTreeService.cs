using OmniXterm.Contracts.Layout;

namespace OmniXterm.Core.Layout;

public sealed class SplitLayoutTreeService : ISplitLayoutTreeService
{
    public const double DefaultSplitRatio = 0.5;

    private long _nextNodeSequence;

    public static double SanitizeRatio(double ratio)
    {
        if (!double.IsFinite(ratio))
        {
            return DefaultSplitRatio;
        }

        return SplitBranchNode.ClampRatio(ratio);
    }

    public SplitLeafNode CreateSingle(string paneId, string? sessionTabId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(paneId);
        return new SplitLeafNode(NextNodeId("leaf"), paneId, sessionTabId);
    }

    public ISplitLayoutNode SplitPane(
        ISplitLayoutNode root,
        string targetPaneId,
        SplitOrientation orientation,
        string newPaneId,
        double ratio = DefaultSplitRatio)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPaneId);
        ArgumentException.ThrowIfNullOrWhiteSpace(newPaneId);

        if (ContainsPane(root, newPaneId))
        {
            throw new InvalidOperationException($"Pane '{newPaneId}' already exists in the layout tree.");
        }

        double sanitizedRatio = SanitizeRatio(ratio);
        ISplitLayoutNode updated = SplitPaneCore(root, targetPaneId, orientation, newPaneId, sanitizedRatio, out bool replaced);
        if (!replaced)
        {
            throw new KeyNotFoundException($"Target pane '{targetPaneId}' was not found in the layout tree.");
        }

        return updated;
    }

    public ISplitLayoutNode? ClosePane(ISplitLayoutNode root, string paneId)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(paneId);

        return ClosePaneCore(root, paneId);
    }

    public ISplitLayoutNode ResizeBranch(ISplitLayoutNode root, string branchNodeId, double newRatio)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(branchNodeId);

        double sanitizedRatio = SanitizeRatio(newRatio);
        return ResizeBranchCore(root, branchNodeId, sanitizedRatio);
    }

    public ISplitLayoutNode CreatePreset(GridLayoutPreset preset, Func<int, string> paneIdFactory)
    {
        ArgumentNullException.ThrowIfNull(paneIdFactory);

        return preset switch
        {
            GridLayoutPreset.Single => CreateSingle(CreateUniquePaneId(paneIdFactory, 0, [])),
            GridLayoutPreset.TwoHorizontal => BuildGrid(1, 2, paneIdFactory),
            GridLayoutPreset.TwoVertical => BuildGrid(2, 1, paneIdFactory),
            GridLayoutPreset.Grid2x2 => BuildGrid(2, 2, paneIdFactory),
            GridLayoutPreset.Grid3x2 => BuildGrid(2, 3, paneIdFactory),
            GridLayoutPreset.Grid3x3 => BuildGrid(3, 3, paneIdFactory),
            _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, "Unsupported grid layout preset."),
        };
    }

    public ISplitLayoutNode CreateGridPreset(GridLayoutPreset preset, Func<int, string> paneIdFactory) =>
        CreatePreset(preset, paneIdFactory);

    public IReadOnlyList<SplitLeafNode> GetLeaves(ISplitLayoutNode root)
    {
        ArgumentNullException.ThrowIfNull(root);

        var leaves = new List<SplitLeafNode>();
        CollectLeaves(root, leaves);
        return leaves;
    }

    public IReadOnlyList<SplitLeafNode> EnumerateLeaves(ISplitLayoutNode root) =>
        GetLeaves(root);

    public string? GetAdjacentPaneId(ISplitLayoutNode root, string currentPaneId, FocusDirection direction)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(currentPaneId);

        IReadOnlyList<SplitLeafNode> leaves = GetLeaves(root);
        return SplitLayoutSpatialNavigator.FindAdjacentPane(root, currentPaneId, direction, leaves);
    }

    public string? FindAdjacentPane(ISplitLayoutNode root, string currentPaneId, FocusDirection direction) =>
        GetAdjacentPaneId(root, currentPaneId, direction);

    private ISplitLayoutNode SplitPaneCore(
        ISplitLayoutNode node,
        string targetPaneId,
        SplitOrientation orientation,
        string newPaneId,
        double ratio,
        out bool replaced)
    {
        if (node is SplitLeafNode leaf)
        {
            if (!string.Equals(leaf.PaneId, targetPaneId, StringComparison.Ordinal))
            {
                replaced = false;
                return leaf;
            }

            replaced = true;
            SplitLeafNode addedLeaf = CreateSingle(newPaneId, leaf.SessionTabId);
            return new SplitBranchNode(NextNodeId("branch"), orientation, ratio, leaf, addedLeaf);
        }

        if (node is SplitBranchNode branch)
        {
            ISplitLayoutNode newFirst = SplitPaneCore(branch.First, targetPaneId, orientation, newPaneId, ratio, out replaced);
            if (replaced)
            {
                return branch with { First = newFirst };
            }

            ISplitLayoutNode newSecond = SplitPaneCore(branch.Second, targetPaneId, orientation, newPaneId, ratio, out replaced);
            if (replaced)
            {
                return branch with { Second = newSecond };
            }

            return branch;
        }

        throw new InvalidOperationException($"Unsupported layout node type '{node.GetType().Name}'.");
    }

    private static ISplitLayoutNode? ClosePaneCore(ISplitLayoutNode node, string paneId)
    {
        if (node is SplitLeafNode leaf)
        {
            return string.Equals(leaf.PaneId, paneId, StringComparison.Ordinal) ? null : leaf;
        }

        if (node is SplitBranchNode branch)
        {
            if (ContainsPane(branch.First, paneId))
            {
                ISplitLayoutNode? remainingFirst = ClosePaneCore(branch.First, paneId);
                return remainingFirst is null ? branch.Second : branch with { First = remainingFirst };
            }

            if (ContainsPane(branch.Second, paneId))
            {
                ISplitLayoutNode? remainingSecond = ClosePaneCore(branch.Second, paneId);
                return remainingSecond is null ? branch.First : branch with { Second = remainingSecond };
            }

            return branch;
        }

        throw new InvalidOperationException($"Unsupported layout node type '{node.GetType().Name}'.");
    }

    private static ISplitLayoutNode ResizeBranchCore(ISplitLayoutNode node, string branchNodeId, double ratio)
    {
        if (node is SplitLeafNode)
        {
            return node;
        }

        if (node is SplitBranchNode branch)
        {
            if (string.Equals(branch.NodeId, branchNodeId, StringComparison.Ordinal))
            {
                return branch with { SplitRatio = ratio };
            }

            ISplitLayoutNode updatedFirst = ResizeBranchCore(branch.First, branchNodeId, ratio);
            if (!ReferenceEquals(updatedFirst, branch.First))
            {
                return branch with { First = updatedFirst };
            }

            ISplitLayoutNode updatedSecond = ResizeBranchCore(branch.Second, branchNodeId, ratio);
            if (!ReferenceEquals(updatedSecond, branch.Second))
            {
                return branch with { Second = updatedSecond };
            }

            return branch;
        }

        throw new InvalidOperationException($"Unsupported layout node type '{node.GetType().Name}'.");
    }

    private ISplitLayoutNode BuildGrid(int rows, int columns, Func<int, string> paneIdFactory)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int index = 0;
        var rowNodes = new List<ISplitLayoutNode>(rows);

        for (int row = 0; row < rows; row++)
        {
            var colNodes = new List<ISplitLayoutNode>(columns);
            for (int col = 0; col < columns; col++)
            {
                string paneId = CreateUniquePaneId(paneIdFactory, index++, seen);
                colNodes.Add(CreateSingle(paneId));
            }

            rowNodes.Add(BuildBalancedChain(colNodes, SplitOrientation.Horizontal));
        }

        return BuildBalancedChain(rowNodes, SplitOrientation.Vertical);
    }

    private ISplitLayoutNode BuildBalancedChain(IReadOnlyList<ISplitLayoutNode> nodes, SplitOrientation orientation)
    {
        if (nodes.Count == 1)
        {
            return nodes[0];
        }

        ISplitLayoutNode tail = nodes[^1];
        for (int i = nodes.Count - 2; i >= 0; i--)
        {
            int remainingCount = nodes.Count - i;
            double ratio = SanitizeRatio(1.0 / remainingCount);
            tail = new SplitBranchNode(NextNodeId("branch"), orientation, ratio, nodes[i], tail);
        }

        return tail;
    }

    private static string CreateUniquePaneId(Func<int, string> paneIdFactory, int index, HashSet<string> seen)
    {
        string paneId = paneIdFactory(index);
        ArgumentException.ThrowIfNullOrWhiteSpace(paneId);

        if (!seen.Add(paneId))
        {
            throw new InvalidOperationException($"Duplicate pane ID '{paneId}' produced by paneIdFactory.");
        }

        return paneId;
    }

    private static bool ContainsPane(ISplitLayoutNode node, string paneId)
    {
        return node switch
        {
            SplitLeafNode leaf => string.Equals(leaf.PaneId, paneId, StringComparison.Ordinal),
            SplitBranchNode branch => ContainsPane(branch.First, paneId) || ContainsPane(branch.Second, paneId),
            _ => false,
        };
    }

    private static void CollectLeaves(ISplitLayoutNode node, List<SplitLeafNode> leaves)
    {
        switch (node)
        {
            case SplitLeafNode leaf:
                leaves.Add(leaf);
                break;
            case SplitBranchNode branch:
                CollectLeaves(branch.First, leaves);
                CollectLeaves(branch.Second, leaves);
                break;
            default:
                throw new InvalidOperationException($"Unsupported layout node type '{node.GetType().Name}'.");
        }
    }

    private string NextNodeId(string prefix)
    {
        long sequence = Interlocked.Increment(ref _nextNodeSequence);
        return $"{prefix}-{sequence}";
    }
}
