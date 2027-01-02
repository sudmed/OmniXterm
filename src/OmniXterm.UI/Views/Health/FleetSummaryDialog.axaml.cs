using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using OmniXterm.UI.Platform;
using OmniXterm.UI.ViewModels.Health;

namespace OmniXterm.UI.Views.Health;

public sealed partial class FleetSummaryDialog : Window
{
    public FleetSummaryDialog()
    {
        InitializeComponent();
        Win32ModalChrome.ConfigureModal(this, canResize: true);
    }

    public FleetSummaryDialog(FleetSummaryViewModel viewModel)
        : this()
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        DataContext = viewModel;
    }

    public FleetSummaryViewModel? ViewModel => DataContext as FleetSummaryViewModel;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _ = Win32ModalChrome.ApplyDarkTitleBar(this);
        ViewModel?.RebuildRows();
    }

    protected override void OnClosed(EventArgs e)
    {
        ViewModel?.Dispose();
        base.OnClosed(e);
    }

    private void OnToggleSortDirectionClick(object? sender, RoutedEventArgs e) =>
        ViewModel?.ToggleSortDirection();

    private void OnRefreshAllClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
        {
            _ = RunSafeAsync(() => vm.RefreshAllAsync());
        }
    }

    private void OnRowToggleHealthClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FleetHostRowViewModel row } && ViewModel is { } vm)
        {
            _ = RunSafeAsync(() => vm.ToggleSessionHealthAsync(row));
        }
    }

    private void OnRowDoubleTapped(object? sender, TappedEventArgs e) =>
        FocusSelectedAndClose();

    private void OnFocusSelectedClick(object? sender, RoutedEventArgs e) =>
        FocusSelectedAndClose();

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void FocusSelectedAndClose()
    {
        if (ViewModel?.SelectedRow is { } row)
        {
            ViewModel.FocusRow(row);
            Close();
        }
    }

    private static async Task RunSafeAsync(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"FleetSummaryDialog action failed: {ex.Message}");
        }
    }
}
