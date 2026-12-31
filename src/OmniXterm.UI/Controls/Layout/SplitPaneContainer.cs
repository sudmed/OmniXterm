using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using OmniXterm.Contracts.Layout;
using OmniXterm.Core.Layout;
using OmniXterm.UI.Controls.Terminal;

namespace OmniXterm.UI.Controls.Layout;

public sealed class SplitPaneContainer : UserControl
{
    private const double SplitterThickness = 4.0;
    private const double MinimumMeasurableTrack = 1.0;

    private static readonly IBrush ActivePaneBorderBrush = new SolidColorBrush(Color.Parse("#007ACC"));
    private static readonly IBrush InactivePaneBorderBrush = new SolidColorBrush(Color.Parse("#2D2D30"));
    private static readonly IBrush PaneBackgroundBrush = new SolidColorBrush(Color.Parse("#1E1E1E"));
    private static readonly IBrush SplitterBrush = new SolidColorBrush(Color.Parse("#333333"));

    private readonly Dictionary<string, Border> _leafBorders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BranchBinding> _branchBindings = new(StringComparer.Ordinal);
    private readonly List<Action> _cleanupActions = [];

    private WorkspaceTab? _currentTab;

    public SplitPaneContainer()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        AutomationProperties.SetAutomationId(this, "SplitPaneContainer");
    }

    public WorkspaceTab? CurrentTab => _currentTab;

    public void AttachTab(WorkspaceTab? tab)
    {
        if (ReferenceEquals(_currentTab, tab))
        {
            return;
        }

        DetachCurrentTab();
        _currentTab = tab;

        if (_currentTab is null)
        {
            return;
        }

        _currentTab.LayoutChanged += OnTabLayoutChanged;
        _currentTab.BranchResized += OnTabBranchResized;
        _currentTab.FocusChanged += OnTabFocusChanged;

        RebuildVisualTree();
    }

    public void DetachCurrentTab()
    {
        if (_currentTab is not null)
        {
            _currentTab.LayoutChanged -= OnTabLayoutChanged;
            _currentTab.BranchResized -= OnTabBranchResized;
            _currentTab.FocusChanged -= OnTabFocusChanged;
            _currentTab = null;
        }

        ClearVisualTree();
        Content = null;
    }

    public Border? TryGetPaneBorder(string paneId) =>
        _leafBorders.TryGetValue(paneId, out Border? border) ? border : null;

    public Grid? TryGetBranchGrid(string branchNodeId) =>
        _branchBindings.TryGetValue(branchNodeId, out BranchBinding binding) ? binding.Grid : null;

    public GridSplitter? TryGetBranchSplitter(string branchNodeId) =>
        _branchBindings.TryGetValue(branchNodeId, out BranchBinding binding) ? binding.Splitter : null;

    public void ApplySplitterResize(string branchNodeId, double firstSize, double secondSize)
    {
        if (_currentTab is null || !double.IsFinite(firstSize) || !double.IsFinite(secondSize))
        {
            return;
        }

        double total = firstSize + secondSize;
        if (!double.IsFinite(total) || total <= MinimumMeasurableTrack)
        {
            return;
        }

        double ratio = firstSize / total;
        _currentTab.ResizeBranch(branchNodeId, ratio);
    }

    private void OnTabLayoutChanged()
    {
        RebuildVisualTree();
    }

    private void OnTabBranchResized(string branchNodeId, double sanitizedRatio)
    {
        if (!_branchBindings.TryGetValue(branchNodeId, out BranchBinding binding))
        {
            return;
        }

        ApplyRatioToGrid(binding.Grid, binding.Orientation, sanitizedRatio);
    }

    private void OnTabFocusChanged(string focusedPaneId)
    {
        UpdateFocusBorders(focusedPaneId);
    }

    private void RebuildVisualTree()
    {
        ClearVisualTree();

        if (_currentTab is null)
        {
            Content = null;
            return;
        }

        Control rootVisual = BuildNodeVisual(_currentTab, _currentTab.RootNode);
        Content = rootVisual;
        UpdateFocusBorders(_currentTab.FocusedPaneId);
    }

    private void ClearVisualTree()
    {
        foreach (Action cleanup in _cleanupActions)
        {
            cleanup();
        }

        _cleanupActions.Clear();

        foreach (Border border in _leafBorders.Values)
        {
            border.Child = null;
        }

        _leafBorders.Clear();
        _branchBindings.Clear();
    }

    private Control BuildNodeVisual(WorkspaceTab tab, ISplitLayoutNode node)
    {
        return node switch
        {
            SplitLeafNode leaf => BuildLeafVisual(tab, leaf),
            SplitBranchNode branch => BuildBranchVisual(tab, branch),
            _ => throw new InvalidOperationException($"Unsupported layout node type '{node.GetType().Name}'."),
        };
    }

    private Border BuildLeafVisual(WorkspaceTab tab, SplitLeafNode leaf)
    {
        TerminalHostView host = tab.GetHost(leaf.PaneId);
        if (host.Parent is Decorator existingParent)
        {
            existingParent.Child = null;
        }

        var border = new Border
        {
            Child = host,
            Background = PaneBackgroundBrush,
            BorderBrush = InactivePaneBorderBrush,
            BorderThickness = new Thickness(1.5),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Tag = leaf.PaneId,
        };

        AutomationProperties.SetAutomationId(border, $"SplitPane_{leaf.PaneId}");

        EventHandler<PointerPressedEventArgs> onPressed = (_, _) => tab.FocusPane(leaf.PaneId);
        border.AddHandler(PointerPressedEvent, onPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        _cleanupActions.Add(() => border.RemoveHandler(PointerPressedEvent, onPressed));

        _leafBorders[leaf.PaneId] = border;
        return border;
    }

    private Grid BuildBranchVisual(WorkspaceTab tab, SplitBranchNode branch)
    {
        double ratio = SplitLayoutTreeService.SanitizeRatio(branch.SplitRatio);
        var grid = CreateBranchGrid(branch.Orientation, ratio);
        var splitter = CreateSplitter(branch.NodeId, branch.Orientation);

        Control firstVisual = BuildNodeVisual(tab, branch.First);
        Control secondVisual = BuildNodeVisual(tab, branch.Second);

        PlaceBranchChildren(grid, branch.Orientation, firstVisual, splitter, secondVisual);

        EventHandler<VectorEventArgs> onDragCompleted = (_, _) => SyncBranchFromGrid(branch.NodeId);
        splitter.DragCompleted += onDragCompleted;
        _cleanupActions.Add(() => splitter.DragCompleted -= onDragCompleted);

        _branchBindings[branch.NodeId] = new BranchBinding(grid, splitter, branch.Orientation);
        return grid;
    }

    private static Grid CreateBranchGrid(SplitOrientation orientation, double ratio)
    {
        var grid = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };

        if (orientation == SplitOrientation.Horizontal)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(ratio, GridUnitType.Star)) { MinWidth = 0 });
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(SplitterThickness, GridUnitType.Pixel)));
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1.0 - ratio, GridUnitType.Star)) { MinWidth = 0 });
        }
        else
        {
            grid.RowDefinitions.Add(new RowDefinition(new GridLength(ratio, GridUnitType.Star)) { MinHeight = 0 });
            grid.RowDefinitions.Add(new RowDefinition(new GridLength(SplitterThickness, GridUnitType.Pixel)));
            grid.RowDefinitions.Add(new RowDefinition(new GridLength(1.0 - ratio, GridUnitType.Star)) { MinHeight = 0 });
        }

        return grid;
    }

    private static GridSplitter CreateSplitter(string branchNodeId, SplitOrientation orientation)
    {
        var splitter = new GridSplitter
        {
            Background = SplitterBrush,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            ResizeDirection = orientation == SplitOrientation.Horizontal
                ? GridResizeDirection.Columns
                : GridResizeDirection.Rows,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Tag = branchNodeId,
        };

        if (orientation == SplitOrientation.Horizontal)
        {
            splitter.Width = SplitterThickness;
        }
        else
        {
            splitter.Height = SplitterThickness;
        }

        AutomationProperties.SetAutomationId(splitter, $"SplitBranchSplitter_{branchNodeId}");
        return splitter;
    }

    private static void PlaceBranchChildren(
        Grid grid,
        SplitOrientation orientation,
        Control firstVisual,
        GridSplitter splitter,
        Control secondVisual)
    {
        if (orientation == SplitOrientation.Horizontal)
        {
            Grid.SetColumn(firstVisual, 0);
            Grid.SetColumn(splitter, 1);
            Grid.SetColumn(secondVisual, 2);
        }
        else
        {
            Grid.SetRow(firstVisual, 0);
            Grid.SetRow(splitter, 1);
            Grid.SetRow(secondVisual, 2);
        }

        grid.Children.Add(firstVisual);
        grid.Children.Add(splitter);
        grid.Children.Add(secondVisual);
    }

    private void SyncBranchFromGrid(string branchNodeId)
    {
        if (!_branchBindings.TryGetValue(branchNodeId, out BranchBinding binding))
        {
            return;
        }

        if (binding.Orientation == SplitOrientation.Horizontal)
        {
            ApplySplitterResize(
                branchNodeId,
                binding.Grid.ColumnDefinitions[0].ActualWidth,
                binding.Grid.ColumnDefinitions[2].ActualWidth);
        }
        else
        {
            ApplySplitterResize(
                branchNodeId,
                binding.Grid.RowDefinitions[0].ActualHeight,
                binding.Grid.RowDefinitions[2].ActualHeight);
        }
    }

    private static void ApplyRatioToGrid(Grid grid, SplitOrientation orientation, double ratio)
    {
        double clamped = SplitLayoutTreeService.SanitizeRatio(ratio);
        if (orientation == SplitOrientation.Horizontal)
        {
            grid.ColumnDefinitions[0].Width = new GridLength(clamped, GridUnitType.Star);
            grid.ColumnDefinitions[2].Width = new GridLength(1.0 - clamped, GridUnitType.Star);
        }
        else
        {
            grid.RowDefinitions[0].Height = new GridLength(clamped, GridUnitType.Star);
            grid.RowDefinitions[2].Height = new GridLength(1.0 - clamped, GridUnitType.Star);
        }
    }

    private void UpdateFocusBorders(string focusedPaneId)
    {
        foreach (KeyValuePair<string, Border> pair in _leafBorders)
        {
            bool isFocused = string.Equals(pair.Key, focusedPaneId, StringComparison.Ordinal);
            pair.Value.BorderBrush = isFocused ? ActivePaneBorderBrush : InactivePaneBorderBrush;
        }
    }

    private readonly record struct BranchBinding(Grid Grid, GridSplitter Splitter, SplitOrientation Orientation);
}
