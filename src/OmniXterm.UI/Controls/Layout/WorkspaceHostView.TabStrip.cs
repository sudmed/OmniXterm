using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace OmniXterm.UI.Controls.Layout;

public sealed partial class WorkspaceHostView
{
    private static readonly IBrush ActiveTabBrush = new SolidColorBrush(Color.Parse("#1E1E1E"));
    private static readonly IBrush InactiveTabBrush = new SolidColorBrush(Color.Parse("#2D2D30"));
    private static readonly IBrush ActiveTabBorderBrush = new SolidColorBrush(Color.Parse("#007ACC"));
    private static readonly IBrush InactiveTabBorderBrush = new SolidColorBrush(Color.Parse("#3F3F46"));
    private static readonly IBrush TabTextBrush = new SolidColorBrush(Color.Parse("#E6E6E6"));
    private static readonly IBrush CloseButtonBrush = new SolidColorBrush(Color.Parse("#CCCCCC"));

    private string? _dragTabId;
    private Point _dragStartPoint;
    private bool _dragTearOffTriggered;
    private IPointer? _dragPointer;

    private void AssignAutomationIds()
    {
        AutomationProperties.SetAutomationId(this, "WorkspaceHostView");
        AutomationProperties.SetAutomationId(TabStripChrome, "WorkspaceTabStripChrome");
        AutomationProperties.SetAutomationId(NewTabButton, "NewTabButton");
        AutomationProperties.SetAutomationId(ShellPickerButton, "ShellPickerButton");
        AutomationProperties.SetAutomationId(SplitHButton, "SplitHButton");
        AutomationProperties.SetAutomationId(SplitVButton, "SplitVButton");
        AutomationProperties.SetAutomationId(ClosePaneButton, "ClosePaneButton");
        AutomationProperties.SetAutomationId(Preset1Button, "Preset1Button");
        AutomationProperties.SetAutomationId(Preset2Button, "Preset2Button");
        AutomationProperties.SetAutomationId(Preset4Button, "Preset4Button");
        AutomationProperties.SetAutomationId(Preset6Button, "Preset6Button");
        AutomationProperties.SetAutomationId(Preset9Button, "Preset9Button");
        AutomationProperties.SetAutomationId(TearOffTabButton, "TearOffTabButton");
        AutomationProperties.SetAutomationId(LogToggleButton, "ToggleSessionLoggingButton");
        AutomationProperties.SetAutomationId(CopyOutputButton, "CopyLastCommandOutputButton");
        AutomationProperties.SetAutomationId(FocusModeButton, "FocusModeButton");
    }

    private void RebuildTabStrip()
    {
        _tabItemBorders.Clear();
        TabItemsPanel.Children.Clear();

        foreach (WorkspaceTab tab in _tabs)
        {
            Border tabItem = CreateTabItemVisual(tab);
            _tabItemBorders[tab.TabId] = tabItem;
            TabItemsPanel.Children.Add(tabItem);
        }
    }

    private Border CreateTabItemVisual(WorkspaceTab tab)
    {
        bool isActive = ReferenceEquals(tab, _activeTab);
        Button closeButton = CreateTabCloseButton(tab);
        StackPanel contentPanel = CreateTabHeaderContent(tab, closeButton);

        var border = new Border
        {
            Child = contentPanel,
            Background = isActive ? ActiveTabBrush : InactiveTabBrush,
            BorderBrush = isActive ? ActiveTabBorderBrush : InactiveTabBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3, 3, 0, 0),
            Padding = new Thickness(8, 3),
            Tag = tab.TabId,
        };
        AutomationProperties.SetAutomationId(border, $"WorkspaceTabItem_{tab.TabId}");
        border.PointerPressed += (_, e) => OnTabItemPointerPressed(tab, closeButton, e);
        return border;
    }

    private Button CreateTabCloseButton(WorkspaceTab tab)
    {
        var closeButton = new Button
        {
            Content = "x",
            Background = Brushes.Transparent,
            Foreground = CloseButtonBrush,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4, 0),
            FontSize = 11,
            MinWidth = 18,
            MinHeight = 18,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAutomationId(closeButton, $"CloseTabButton_{tab.TabId}");
        closeButton.Click += (_, _) => RunUiAsync(() => CloseTabAsync(tab.TabId), "CloseTab");
        return closeButton;
    }

    private static StackPanel CreateTabHeaderContent(WorkspaceTab tab, Button closeButton)
    {
        var titleBlock = new TextBlock
        {
            Text = tab.Title,
            Foreground = TabTextBrush,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };

        var contentPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
        };
        contentPanel.Children.Add(titleBlock);
        contentPanel.Children.Add(closeButton);
        return contentPanel;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        HandleTabPointerMoved(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        ResetTabDragState(e.Pointer);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        ResetTabDragState(e.Pointer, releaseCapture: false);
    }

    private void OnTabItemPointerPressed(WorkspaceTab tab, Button closeButton, PointerPressedEventArgs e)
    {
        if (IsWithinCloseButton(e.Source, closeButton))
        {
            return;
        }

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        SelectTab(tab.TabId);
        _dragTabId = tab.TabId;
        _dragStartPoint = e.GetPosition(this);
        _dragTearOffTriggered = false;
        _dragPointer = e.Pointer;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    private void HandleTabPointerMoved(PointerEventArgs e)
    {
        if (_dragTearOffTriggered || _dragTabId is null || IsDisposed)
        {
            return;
        }

        int index = FindTabIndex(_dragTabId);
        if (index < 0 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            ResetTabDragState(e.Pointer);
            return;
        }

        Point current = e.GetPosition(this);
        double dx = current.X - _dragStartPoint.X;
        double dy = current.Y - _dragStartPoint.Y;
        double distance = Math.Sqrt((dx * dx) + (dy * dy));

        if (distance < TearOffDragThreshold && Math.Abs(dy) < TearOffDragThreshold)
        {
            return;
        }

        WorkspaceTab tab = _tabs[index];
        PixelPoint? screenPoint = TryGetScreenPoint(current);
        _dragTearOffTriggered = true;
        ResetTabDragState(e.Pointer);
        TabTearOffRequested?.Invoke(tab, screenPoint);
    }

    private void ResetTabDragState(IPointer? pointer = null, bool releaseCapture = true)
    {
        IPointer? activePointer = pointer ?? _dragPointer;
        _dragTabId = null;
        _dragTearOffTriggered = false;
        _dragPointer = null;

        if (releaseCapture && activePointer is not null && ReferenceEquals(activePointer.Captured, this))
        {
            activePointer.Capture(null);
        }
    }

    private static bool IsWithinCloseButton(object? source, Button closeButton) =>
        ReferenceEquals(source, closeButton) ||
        (source is Visual visual && closeButton.IsVisualAncestorOf(visual));

    private PixelPoint? TryGetScreenPoint(Point localPoint)
    {
        if (TopLevel.GetTopLevel(this) is not Window window || window.PlatformImpl is null)
        {
            return null;
        }

        return this.PointToScreen(localPoint);
    }
}
