using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using OmniXterm.UI.ViewModels.Sessions;

namespace OmniXterm.UI.Views.SessionTree;

public sealed partial class SessionTreeView : UserControl
{
    public SessionTreeView()
    {
        InitializeComponent();
    }

    public SessionTreeViewModel? ViewModel => DataContext as SessionTreeViewModel;

    public ListBox TreeListBox => SessionTreeListBox;

    public event Action? NewSessionRequested;

    public event Action? NewFolderRequested;

    public event Action<SessionTreeNodeViewModel>? EditNodeRequested;

    public event Action? ImportRequested;

    public event Action? VaultRequested;

    public event Action? CollapseSidebarRequested;

    private void OnVaultButtonClick(object? sender, RoutedEventArgs e) => VaultRequested?.Invoke();

    private void OnCollapseSidebarClick(object? sender, RoutedEventArgs e) => CollapseSidebarRequested?.Invoke();

    private void OnQuickConnectClick(object? sender, RoutedEventArgs e) => ViewModel?.TryLaunchQuickConnect();

    private void OnQuickConnectKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ViewModel?.TryLaunchQuickConnect();
            e.Handled = true;
        }
    }

    private void OnClearSearchClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.SearchQuery = string.Empty;
        }
    }

    private void OnFilterAllClick(object? sender, RoutedEventArgs e) =>
        ViewModel?.SetFilterMode(SessionTreeFilterMode.All);

    private void OnFilterFavoritesClick(object? sender, RoutedEventArgs e) =>
        ViewModel?.SetFilterMode(SessionTreeFilterMode.Favorites);

    private void OnFilterRecentClick(object? sender, RoutedEventArgs e) =>
        ViewModel?.SetFilterMode(SessionTreeFilterMode.Recent);

    private void OnNewSessionClick(object? sender, RoutedEventArgs e) => NewSessionRequested?.Invoke();

    private void OnNewFolderClick(object? sender, RoutedEventArgs e) => NewFolderRequested?.Invoke();

    private void OnEditSelectedClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.SelectedNode is { IsEditable: true } node)
        {
            EditNodeRequested?.Invoke(node);
        }
    }

    private void OnDuplicateSelectedClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.SelectedNode is { IsSession: true } node)
        {
            _ = RunSafeAsync(() => ViewModel.DuplicateSessionAsync(node.Id));
        }
    }

    private void OnDeleteSelectedClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.SelectedNode is not { IsEditable: true } node)
        {
            return;
        }

        _ = RunSafeAsync(() => node.IsFolder
            ? ViewModel.DeleteFolderAsync(node.Id, recursive: true)
            : ViewModel.DeleteSessionAsync(node.Id));
    }

    private void OnImportClick(object? sender, RoutedEventArgs e) => ImportRequested?.Invoke();

    private void OnFolderExpanderClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SessionTreeNodeViewModel node } && node.IsFolder)
        {
            ViewModel?.ToggleFolderExpanded(node.Id);
            e.Handled = true;
        }
    }

    private void OnToggleFavoriteClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SessionTreeNodeViewModel node } && node.IsSession && ViewModel is not null)
        {
            _ = RunSafeAsync(() => ViewModel.ToggleFavoriteAsync(node.Id));
            e.Handled = true;
        }
    }

    private void OnTreeDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ViewModel?.SelectedNode is { } node)
        {
            _ = RunSafeAsync(() => ViewModel.ActivateNodeAsync(node));
        }
    }

    private void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel?.SelectedNode is { } node)
        {
            _ = RunSafeAsync(() => ViewModel.ActivateNodeAsync(node));
            e.Handled = true;
        }
    }

    private async Task RunSafeAsync(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"SessionTreeView action failed: {ex.Message}");
            ViewModel?.ReportStatus($"Action failed: {ex.Message}");
        }
    }
}
