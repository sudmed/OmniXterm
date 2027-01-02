using System.Diagnostics;
using Avalonia.Interactivity;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.ViewModels.Protocols;
using OmniXterm.UI.ViewModels.Sessions;
using OmniXterm.UI.Views.Dialogs;

namespace OmniXterm.UI.Views;

public sealed partial class MainWindow
{
    private void OnToggleSidebarClick(object? sender, RoutedEventArgs e) => ToggleSidebarCollapsed();

    private void OnActivitySessionsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel { SessionTree: { } tree } vm)
        {
            tree.SetFilterMode(SessionTreeFilterMode.All);
            vm.RefreshActivityRailState();
        }
    }

    private void OnActivityFavoritesClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel { SessionTree: { } tree } vm)
        {
            tree.SetFilterMode(SessionTreeFilterMode.Favorites);
            vm.RefreshActivityRailState();
        }
    }

    private void OnActivityHomeClick(object? sender, RoutedEventArgs e) =>
        SetHomeViewVisible(!IsHomeViewVisible);

    private void OnHomeStartLocalTerminalRequested()
    {
        SetHomeViewVisible(false);
        if (WorkspaceHost.SelectedDefaultShell is { } shell)
        {
            WorkspaceHost.OpenShellTab(shell);
        }
        else
        {
            WorkspaceHost.CreateNewTab();
        }
    }

    private void OnStatusImportClick(object? sender, RoutedEventArgs e) => OnSessionTreeImportRequested();

    private void OnStatusVaultClick(object? sender, RoutedEventArgs e) =>
        _ = RunDialogSafeAsync(OpenVaultDialogAsync);

    private void OnStatusKeysClick(object? sender, RoutedEventArgs e) =>
        _ = RunDialogSafeAsync(OpenSshKeyManagerDialogAsync);

    public async Task OpenSshKeyManagerDialogAsync()
    {
        if (_compositionRoot is null)
        {
            return;
        }

        SshKeyManagerViewModel vm = _compositionRoot.CreateSshKeyManagerViewModel();
        var dialog = new SshKeyManagerDialog(vm);
        await dialog.ShowDialog(this).ConfigureAwait(true);
    }

    private void OnSessionTreeNewSessionRequested(string? folderId) =>
        _ = RunDialogSafeAsync(() => OpenNewSessionDialogAsync(folderId));

    private void OnSessionTreeNewFolderRequested(string? parentId) =>
        _ = RunDialogSafeAsync(() => OpenNewFolderDialogAsync(parentId));

    private void OnSessionTreeEditNodeRequested(SessionTreeNodeViewModel node) =>
        _ = RunDialogSafeAsync(() => OpenEditNodeDialogAsync(node));

    private void OnSessionTreeRenameNodeRequested(SessionTreeNodeViewModel node) =>
        _ = RunDialogSafeAsync(() => OpenRenameNodeDialogAsync(node));

    private void OnSessionTreeImportRequested() => _ = RunDialogSafeAsync(OpenImportSessionsDialogAsync);

    private async Task RunDialogSafeAsync(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Dialog operation failed: {ex.Message}");
            SetStatus($"Operation failed: {ex.Message}");
        }
    }
}
