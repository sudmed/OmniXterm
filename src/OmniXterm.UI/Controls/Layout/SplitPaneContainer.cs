using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OmniXterm.Contracts.Layout;
using OmniXterm.UI.Controls.Terminal;

namespace OmniXterm.UI.Controls.Layout;

public sealed partial class SplitPaneContainer : UserControl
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
        FocusCurrentPaneTerminal();
    }

    private void FocusCurrentPaneTerminal()
    {
        WorkspaceTab? tab = _currentTab;
        if (tab?.ActiveTerminalHost is not { } host)
        {
            return;
        }

        string expectedPaneId = tab.FocusedPaneId;
        TerminalControl terminal = host.TerminalControl;
        if (terminal.Focus())
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_currentTab, tab) &&
                string.Equals(tab.FocusedPaneId, expectedPaneId, StringComparison.Ordinal) &&
                !terminal.IsFocused)
            {
                terminal.Focus();
            }
        }, DispatcherPriority.Loaded);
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
