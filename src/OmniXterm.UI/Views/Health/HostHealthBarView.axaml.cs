using Avalonia.Controls;
using Avalonia.Interactivity;

namespace OmniXterm.UI.Views.Health;

public sealed partial class HostHealthBarView : UserControl
{
    public HostHealthBarView()
    {
        InitializeComponent();
        OverviewFlyoutContent.RefreshRequested += OnOverviewRefreshRequested;
        OverviewFlyoutContent.FleetSummaryRequested += OnOverviewFleetRequested;
        OverviewFlyoutContent.DisableRequested += OnOverviewDisableRequested;
    }

    public HostOverviewFlyoutView OverviewView => OverviewFlyoutContent;

    public bool IsOverviewFlyoutOpen => OverviewFlyoutButton.Flyout is { IsOpen: true };

    public event Action? EnableRequested;

    public event Action? DisableRequested;

    public event Action? RefreshRequested;

    public event Action? FleetSummaryRequested;

    public void OpenOverviewFlyout()
    {
        if (OverviewFlyoutButton.IsVisible && OverviewFlyoutButton.Flyout is { } flyout)
        {
            flyout.ShowAt(OverviewFlyoutButton);
        }
    }

    public void CloseOverviewFlyout()
    {
        if (OverviewFlyoutButton.Flyout is { IsOpen: true } flyout)
        {
            flyout.Hide();
        }
    }

    private void OnEnableClick(object? sender, RoutedEventArgs e) => EnableRequested?.Invoke();

    private void OnDisableClick(object? sender, RoutedEventArgs e)
    {
        CloseOverviewFlyout();
        DisableRequested?.Invoke();
    }

    private void OnRefreshClick(object? sender, RoutedEventArgs e) => RefreshRequested?.Invoke();

    private void OnFleetClick(object? sender, RoutedEventArgs e) => FleetSummaryRequested?.Invoke();

    private void OnOverviewRefreshRequested() => RefreshRequested?.Invoke();

    private void OnOverviewFleetRequested()
    {
        CloseOverviewFlyout();
        FleetSummaryRequested?.Invoke();
    }

    private void OnOverviewDisableRequested()
    {
        CloseOverviewFlyout();
        DisableRequested?.Invoke();
    }
}
