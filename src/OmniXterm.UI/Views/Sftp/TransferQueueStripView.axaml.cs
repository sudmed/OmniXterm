using Avalonia.Controls;
using Avalonia.Interactivity;
using OmniXterm.UI.ViewModels.Sftp;

namespace OmniXterm.UI.Views.Sftp;

public sealed partial class TransferQueueStripView : UserControl
{
    public TransferQueueStripView()
    {
        InitializeComponent();
    }

    private TransferQueueStripViewModel? ViewModel => DataContext as TransferQueueStripViewModel;

    private void OnPrimaryPauseClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.PrimaryTransfer is { } item)
        {
            ViewModel.Pause(item.TransferId);
        }
    }

    private void OnPrimaryResumeClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.PrimaryTransfer is { } item)
        {
            ViewModel.Resume(item.TransferId);
        }
    }

    private void OnPrimaryCancelClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.PrimaryTransfer is { } item)
        {
            ViewModel.Cancel(item.TransferId);
        }
    }

    private void OnClearCompletedClick(object? sender, RoutedEventArgs e) => ViewModel?.ClearCompleted();

    private void OnToggleExpandClick(object? sender, RoutedEventArgs e) => ViewModel?.ToggleExpanded();

    private void OnRowPauseClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: string id })
        {
            ViewModel?.Pause(id);
        }
    }

    private void OnRowResumeClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: string id })
        {
            ViewModel?.Resume(id);
        }
    }

    private void OnRowCancelClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: string id })
        {
            ViewModel?.Cancel(id);
        }
    }
}
