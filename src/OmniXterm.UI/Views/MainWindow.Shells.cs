using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OmniXterm.Contracts.Layout;
using OmniXterm.Contracts.Protocols;

namespace OmniXterm.UI.Views;

public sealed partial class MainWindow
{
    private static readonly IBrush SidebarItemBackground = new SolidColorBrush(Color.Parse("#2D2D30"));
    private static readonly IBrush SidebarDefaultBorderBrush = new SolidColorBrush(Color.Parse("#007ACC"));
    private static readonly IBrush SidebarNormalBorderBrush = new SolidColorBrush(Color.Parse("#3F3F46"));
    private static readonly IBrush SidebarActionBackground = new SolidColorBrush(Color.Parse("#38383C"));
    private static readonly IBrush SidebarTextBrush = new SolidColorBrush(Color.Parse("#E6E6E6"));
    private static readonly IBrush SidebarSubTextBrush = new SolidColorBrush(Color.Parse("#9CDCFE"));

    private void InitializeSidebarShells()
    {
        AutomationProperties.SetAutomationId(LocalShellsListPanel, "LocalShellsListPanel");
        RebuildSidebarShellsList(WorkspaceHost.DetectedShells);
    }

    private void OnWorkspaceDetectedShellsChanged(IReadOnlyList<LocalShellInfo> shells)
    {
        RebuildSidebarShellsList(shells);
    }

    private void OnWorkspaceSelectedDefaultShellChanged(LocalShellInfo? _)
    {
        RebuildSidebarShellsList(WorkspaceHost.DetectedShells);
    }

    private void RebuildSidebarShellsList(IReadOnlyList<LocalShellInfo> shells)
    {
        LocalShellsListPanel.Children.Clear();
        SidebarShellsEmptyHint.IsVisible = shells.Count == 0;

        LocalShellInfo? selectedDefault = WorkspaceHost.SelectedDefaultShell;
        foreach (LocalShellInfo shell in shells)
        {
            bool isDefault = selectedDefault is not null &&
                string.Equals(selectedDefault.Id, shell.Id, StringComparison.Ordinal);
            LocalShellsListPanel.Children.Add(CreateSidebarShellRow(shell, isDefault));
        }
    }

    private Border CreateSidebarShellRow(LocalShellInfo shell, bool isDefault)
    {
        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
        };

        Button launchButton = CreateShellLaunchButton(shell, isDefault);
        Button splitHButton = CreateShellSplitButton(shell, SplitOrientation.Horizontal, "H", "SidebarShellSplitH_");
        Button splitVButton = CreateShellSplitButton(shell, SplitOrientation.Vertical, "V", "SidebarShellSplitV_");

        Grid.SetColumn(launchButton, 0);
        Grid.SetColumn(splitHButton, 1);
        Grid.SetColumn(splitVButton, 2);

        rowGrid.Children.Add(launchButton);
        rowGrid.Children.Add(splitHButton);
        rowGrid.Children.Add(splitVButton);

        var border = new Border
        {
            Child = rowGrid,
            Background = SidebarItemBackground,
            BorderBrush = isDefault ? SidebarDefaultBorderBrush : SidebarNormalBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(4, 3),
            Tag = shell,
            ContextMenu = CreateSidebarShellContextMenu(shell),
        };
        AutomationProperties.SetAutomationId(border, $"SidebarShellRow_{shell.Id}");
        return border;
    }

    private Button CreateShellLaunchButton(LocalShellInfo shell, bool isDefault)
    {
        var textPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };

        textPanel.Children.Add(new TextBlock
        {
            Text = shell.DisplayName,
            Foreground = SidebarTextBrush,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });

        if (isDefault)
        {
            textPanel.Children.Add(new TextBlock
            {
                Text = "Default",
                Foreground = SidebarSubTextBrush,
                FontSize = 10,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        var button = new Button
        {
            Content = textPanel,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(4, 2),
            Tag = shell,
        };
        ToolTip.SetTip(button, $"Open {shell.DisplayName} in new tab");
        AutomationProperties.SetAutomationId(button, $"SidebarShellButton_{shell.Id}");
        button.Click += (_, _) => WorkspaceHost.OpenShellTab(shell);
        return button;
    }

    private Button CreateShellSplitButton(
        LocalShellInfo shell,
        SplitOrientation orientation,
        string label,
        string automationPrefix)
    {
        var button = new Button
        {
            Content = label,
            Background = SidebarActionBackground,
            Foreground = SidebarTextBrush,
            BorderThickness = new Thickness(0),
            FontSize = 10,
            Padding = new Thickness(5, 2),
            Margin = new Thickness(2, 0, 0, 0),
            MinWidth = 22,
            MinHeight = 22,
            VerticalAlignment = VerticalAlignment.Center,
            Tag = shell,
        };

        string actionName = orientation == SplitOrientation.Horizontal ? "horizontally" : "vertically";
        ToolTip.SetTip(button, $"Split active pane {actionName} with {shell.DisplayName}");
        AutomationProperties.SetAutomationId(button, $"{automationPrefix}{shell.Id}");
        button.Click += (_, _) => OpenShellSplitOrTab(orientation, shell);
        return button;
    }

    private ContextMenu CreateSidebarShellContextMenu(LocalShellInfo shell)
    {
        var openTab = new MenuItem { Header = "Open in New Tab" };
        openTab.Click += (_, _) => WorkspaceHost.OpenShellTab(shell);

        var splitH = new MenuItem { Header = "Split Horizontally" };
        splitH.Click += (_, _) => OpenShellSplitOrTab(SplitOrientation.Horizontal, shell);

        var splitV = new MenuItem { Header = "Split Vertically" };
        splitV.Click += (_, _) => OpenShellSplitOrTab(SplitOrientation.Vertical, shell);

        var setDefault = new MenuItem { Header = "Set as Default Shell" };
        setDefault.Click += (_, _) => WorkspaceHost.SelectedDefaultShell = shell;

        var menu = new ContextMenu();
        menu.Items.Add(openTab);
        menu.Items.Add(splitH);
        menu.Items.Add(splitV);
        menu.Items.Add(new Separator());
        menu.Items.Add(setDefault);
        return menu;
    }

    private void OpenShellSplitOrTab(SplitOrientation orientation, LocalShellInfo shell)
    {
        if (WorkspaceHost.ActiveTab is not null)
        {
            WorkspaceHost.SplitActivePaneWithShell(orientation, shell);
        }
        else
        {
            WorkspaceHost.OpenShellTab(shell);
        }
    }
}
