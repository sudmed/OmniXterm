using Avalonia.Controls;
using Avalonia.Interactivity;

namespace OmniXterm.UI.Views.Health;

public sealed partial class HostOverviewFlyoutView : UserControl
{
    public HostOverviewFlyoutView()
    {
        InitializeComponent();
    }

    public event Action? RefreshRequested;

    public event Action? FleetSummaryRequested;

    public event Action? DisableRequested;

    private void OnRefreshClick(object? sender, RoutedEventArgs e) => RefreshRequested?.Invoke();

    private void OnFleetClick(object? sender, RoutedEventArgs e) => FleetSummaryRequested?.Invoke();

    private void OnDisableClick(object? sender, RoutedEventArgs e) => DisableRequested?.Invoke();
}
