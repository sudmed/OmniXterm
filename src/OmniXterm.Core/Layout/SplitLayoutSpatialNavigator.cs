using OmniXterm.Contracts.Layout;

namespace OmniXterm.Core.Layout;

internal static class SplitLayoutSpatialNavigator
{
    private const double Epsilon = 1e-6;

    internal readonly record struct PaneBounds(
        string PaneId,
        double Left,
        double Top,
        double Width,
        double Height)
    {
        public double Right => Left + Width;

        public double Bottom => Top + Height;

        public double CenterX => Left + (Width * 0.5);

        public double CenterY => Top + (Height * 0.5);
    }

    public static string? FindAdjacentPane(
        ISplitLayoutNode root,
        string currentPaneId,
        FocusDirection direction,
        IReadOnlyList<SplitLeafNode> leaves)
    {
        if (leaves.Count <= 1)
        {
            return null;
        }

        if (direction is FocusDirection.Next or FocusDirection.Previous)
        {
            return FindSequentialPane(leaves, currentPaneId, direction);
        }

        var bounds = new List<PaneBounds>(leaves.Count);
        ProjectBounds(root, 0.0, 0.0, 1.0, 1.0, bounds);

        int currentIndex = bounds.FindIndex(
            b => string.Equals(b.PaneId, currentPaneId, StringComparison.Ordinal));
        if (currentIndex < 0)
        {
            return null;
        }

        PaneBounds current = bounds[currentIndex];
        return SelectBestSpatialCandidate(bounds, current, direction);
    }

    private static string? FindSequentialPane(
        IReadOnlyList<SplitLeafNode> leaves,
        string currentPaneId,
        FocusDirection direction)
    {
        int index = -1;
        for (int i = 0; i < leaves.Count; i++)
        {
            if (string.Equals(leaves[i].PaneId, currentPaneId, StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }

        if (index < 0)
        {
            return null;
        }

        int offset = direction == FocusDirection.Next ? 1 : -1;
        int nextIndex = (index + offset + leaves.Count) % leaves.Count;
        return leaves[nextIndex].PaneId;
    }

    private static void ProjectBounds(
        ISplitLayoutNode node,
        double left,
        double top,
        double width,
        double height,
        List<PaneBounds> results)
    {
        switch (node)
        {
            case SplitLeafNode leaf:
                results.Add(new PaneBounds(leaf.PaneId, left, top, width, height));
                break;

            case SplitBranchNode branch:
                double ratio = SplitLayoutTreeService.SanitizeRatio(branch.SplitRatio);
                if (branch.Orientation == SplitOrientation.Horizontal)
                {
                    double firstWidth = width * ratio;
                    ProjectBounds(branch.First, left, top, firstWidth, height, results);
                    ProjectBounds(branch.Second, left + firstWidth, top, width - firstWidth, height, results);
                }
                else
                {
                    double firstHeight = height * ratio;
                    ProjectBounds(branch.First, left, top, width, firstHeight, results);
                    ProjectBounds(branch.Second, left, top + firstHeight, width, height - firstHeight, results);
                }

                break;

            default:
                throw new InvalidOperationException($"Unsupported layout node type '{node.GetType().Name}'.");
        }
    }

    private static string? SelectBestSpatialCandidate(
        IReadOnlyList<PaneBounds> allBounds,
        PaneBounds current,
        FocusDirection direction)
    {
        CandidateScore? best = null;

        foreach (PaneBounds candidate in allBounds)
        {
            if (string.Equals(candidate.PaneId, current.PaneId, StringComparison.Ordinal))
            {
                continue;
            }

            if (!TryScoreCandidate(current, candidate, direction, out CandidateScore score))
            {
                continue;
            }

            if (best is null || IsBetter(score, best.Value))
            {
                best = score;
            }
        }

        return best?.Pane.PaneId;
    }

    private static bool TryScoreCandidate(
        PaneBounds current,
        PaneBounds candidate,
        FocusDirection direction,
        out CandidateScore score)
    {
        double primaryGap;
        double crossOverlap;
        double centerDelta;

        switch (direction)
        {
            case FocusDirection.Left:
                primaryGap = current.Left - candidate.Right;
                crossOverlap = Math.Min(current.Bottom, candidate.Bottom) - Math.Max(current.Top, candidate.Top);
                centerDelta = Math.Abs(current.CenterY - candidate.CenterY);
                break;

            case FocusDirection.Right:
                primaryGap = candidate.Left - current.Right;
                crossOverlap = Math.Min(current.Bottom, candidate.Bottom) - Math.Max(current.Top, candidate.Top);
                centerDelta = Math.Abs(current.CenterY - candidate.CenterY);
                break;

            case FocusDirection.Up:
                primaryGap = current.Top - candidate.Bottom;
                crossOverlap = Math.Min(current.Right, candidate.Right) - Math.Max(current.Left, candidate.Left);
                centerDelta = Math.Abs(current.CenterX - candidate.CenterX);
                break;

            case FocusDirection.Down:
                primaryGap = candidate.Top - current.Bottom;
                crossOverlap = Math.Min(current.Right, candidate.Right) - Math.Max(current.Left, candidate.Left);
                centerDelta = Math.Abs(current.CenterX - candidate.CenterX);
                break;

            default:
                score = default;
                return false;
        }

        if (primaryGap < -Epsilon || crossOverlap <= Epsilon)
        {
            score = default;
            return false;
        }

        score = new CandidateScore(candidate, Math.Max(0.0, primaryGap), centerDelta, crossOverlap);
        return true;
    }

    private static bool IsBetter(CandidateScore candidate, CandidateScore currentBest)
    {
        if (Math.Abs(candidate.PrimaryGap - currentBest.PrimaryGap) > Epsilon)
        {
            return candidate.PrimaryGap < currentBest.PrimaryGap;
        }

        if (Math.Abs(candidate.CenterDelta - currentBest.CenterDelta) > Epsilon)
        {
            return candidate.CenterDelta < currentBest.CenterDelta;
        }

        if (Math.Abs(candidate.CrossOverlap - currentBest.CrossOverlap) > Epsilon)
        {
            return candidate.CrossOverlap > currentBest.CrossOverlap;
        }

        if (Math.Abs(candidate.Pane.Top - currentBest.Pane.Top) > Epsilon)
        {
            return candidate.Pane.Top < currentBest.Pane.Top;
        }

        if (Math.Abs(candidate.Pane.Left - currentBest.Pane.Left) > Epsilon)
        {
            return candidate.Pane.Left < currentBest.Pane.Left;
        }

        return string.CompareOrdinal(candidate.Pane.PaneId, currentBest.Pane.PaneId) < 0;
    }

    private readonly record struct CandidateScore(
        PaneBounds Pane,
        double PrimaryGap,
        double CenterDelta,
        double CrossOverlap);
}
