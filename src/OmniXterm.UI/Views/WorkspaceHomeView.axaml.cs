using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using OmniXterm.UI.ViewModels.Sessions;

namespace OmniXterm.UI.Views;

public sealed partial class WorkspaceHomeView : UserControl
{
    public WorkspaceHomeView()
    {
        InitializeComponent();
    }

    public SessionTreeViewModel? ViewModel => DataContext as SessionTreeViewModel;

    public event Action? StartLocalTerminalRequested;

    private void OnStartLocalTerminalClick(object? sender, RoutedEventArgs e) =>
        StartLocalTerminalRequested?.Invoke();

    private void OnSessionCardClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SessionTreeNodeViewModel node } && ViewModel is not null)
        {
            _ = ActivateSafelyAsync(ViewModel, node);
        }
    }

    private static async Task ActivateSafelyAsync(SessionTreeViewModel vm, SessionTreeNodeViewModel node)
    {
        try
        {
            await vm.ActivateNodeAsync(node).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"WorkspaceHomeView session activation failed: {ex.Message}");
            vm.ReportStatus($"Failed to launch session: {ex.Message}");
        }
    }
}
