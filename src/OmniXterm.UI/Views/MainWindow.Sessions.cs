using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.ViewModels.Security;
using OmniXterm.UI.ViewModels.Sessions;
using OmniXterm.UI.Views.Dialogs;

namespace OmniXterm.UI.Views;

public sealed partial class MainWindow
{
    public void SetSidebarCollapsed(bool collapsed)
    {
        _isSidebarCollapsed = collapsed;
        if (DataContext is MainWindowViewModel vm)
        {
            vm.IsSidebarCollapsed = collapsed;
        }

        UpdateSidebarLayout();
    }

    public void ToggleSidebarCollapsed() => SetSidebarCollapsed(!_isSidebarCollapsed);

    public void SetHomeViewVisible(bool visible)
    {
        bool effective = visible || WorkspaceHost.Tabs.Count == 0;
        WorkspaceHomeContainer.IsVisible = effective;
        if (DataContext is MainWindowViewModel vm)
        {
            vm.IsHomeViewVisible = effective;
        }
    }

    public async Task OpenNewSessionDialogAsync(string? defaultFolderId = null)
    {
        if (DataContext is not MainWindowViewModel { SessionTree: { } tree } || _compositionRoot is null)
        {
            return;
        }

        IReadOnlyList<SecretMetadata>? vaultSecrets = await TryListVaultSecretsAsync().ConfigureAwait(true);
        var editorVm = new SessionEditorViewModel(
            tree.PersistedSnapshot,
            _compositionRoot.InheritanceResolver,
            existing: null,
            defaultFolderId: defaultFolderId ?? ResolveSelectedFolderId(tree),
            vaultSecrets: vaultSecrets);

        var dialog = new SessionEditorWindow(editorVm);
        SessionDefinition? created = await dialog.ShowDialog<SessionDefinition?>(this).ConfigureAwait(true);
        if (created is not null)
        {
            await tree.SaveSessionAsync(created, isNew: true).ConfigureAwait(true);
        }
    }

    public async Task OpenNewFolderDialogAsync(string? defaultParentId = null)
    {
        if (DataContext is not MainWindowViewModel { SessionTree: { } tree })
        {
            return;
        }

        var editorVm = new FolderEditorViewModel(
            tree.PersistedSnapshot.Folders,
            existing: null,
            defaultParentId: defaultParentId ?? ResolveSelectedFolderId(tree));

        var dialog = new FolderEditorWindow(editorVm);
        SessionFolder? created = await dialog.ShowDialog<SessionFolder?>(this).ConfigureAwait(true);
        if (created is not null)
        {
            await tree.CreateFolderAsync(
                created.Name,
                created.ParentId,
                created.ColorHex,
                created.Overrides).ConfigureAwait(true);
        }
    }

    public async Task OpenEditNodeDialogAsync(SessionTreeNodeViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.IsReadOnly || DataContext is not MainWindowViewModel { SessionTree: { } tree } || _compositionRoot is null)
        {
            return;
        }

        if (node.IsFolder && node.Folder is not null)
        {
            var folderVm = new FolderEditorViewModel(tree.PersistedSnapshot.Folders, node.Folder);
            var folderDialog = new FolderEditorWindow(folderVm);
            SessionFolder? updated = await folderDialog.ShowDialog<SessionFolder?>(this).ConfigureAwait(true);
            if (updated is not null)
            {
                await tree.UpdateFolderAsync(updated).ConfigureAwait(true);
            }

            return;
        }

        if (node.Session is not null)
        {
            IReadOnlyList<SecretMetadata>? vaultSecrets = await TryListVaultSecretsAsync().ConfigureAwait(true);
            var sessionVm = new SessionEditorViewModel(
                tree.PersistedSnapshot,
                _compositionRoot.InheritanceResolver,
                existing: node.Session,
                vaultSecrets: vaultSecrets);
            var sessionDialog = new SessionEditorWindow(sessionVm);
            SessionDefinition? updated = await sessionDialog.ShowDialog<SessionDefinition?>(this).ConfigureAwait(true);
            if (updated is not null)
            {
                await tree.SaveSessionAsync(updated, isNew: false).ConfigureAwait(true);
            }
        }
    }

    public async Task OpenRenameNodeDialogAsync(SessionTreeNodeViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!node.IsEditable || DataContext is not MainWindowViewModel { SessionTree: { } tree })
        {
            return;
        }

        string kind = node.IsFolder ? "Folder" : "Session";
        var renameVm = new RenameNodeViewModel(kind, node.DisplayName);
        var dialog = new RenameNodeDialog(renameVm);
        string? newName = await dialog.ShowDialog<string?>(this).ConfigureAwait(true);
        if (!string.IsNullOrWhiteSpace(newName))
        {
            await tree.RenameNodeAsync(node, newName).ConfigureAwait(true);
        }
    }

    public async Task OpenImportSessionsDialogAsync()
    {
        if (DataContext is not MainWindowViewModel { SessionTree: { } tree } || _compositionRoot is null)
        {
            return;
        }

        ImportSessionsViewModel importVm = _compositionRoot.CreateImportSessionsViewModel();
        var dialog = new ImportSessionsDialog(importVm);
        ImportResult? imported = await dialog.ShowDialog<ImportResult?>(this).ConfigureAwait(true);
        if (imported is not null)
        {
            await tree.MergeImportedResultAsync(imported).ConfigureAwait(true);
        }
    }

    public async Task OpenVaultDialogAsync()
    {
        if (_compositionRoot is null)
        {
            return;
        }

        VaultModalViewModel vaultVm = _compositionRoot.CreateVaultModalViewModel();
        var dialog = new VaultDialog(vaultVm);
        await dialog.ShowDialog(this).ConfigureAwait(true);
        if (DataContext is MainWindowViewModel { SessionTree: { } tree })
        {
            tree.RefreshVaultStatus();
        }
    }

    private void OnWindowKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.B && e.KeyModifiers == KeyModifiers.Control)
        {
            ToggleSidebarCollapsed();
            e.Handled = true;
        }
    }

    private void WireSessionTreeEvents()
    {
        AddHandler(KeyDownEvent, OnWindowKeyDownTunnel, RoutingStrategies.Tunnel);
        SessionTreeControl.NewSessionRequested += OnSessionTreeNewSessionRequested;
        SessionTreeControl.NewFolderRequested += OnSessionTreeNewFolderRequested;
        SessionTreeControl.EditNodeRequested += OnSessionTreeEditNodeRequested;
        SessionTreeControl.RenameNodeRequested += OnSessionTreeRenameNodeRequested;
        SessionTreeControl.ImportRequested += OnSessionTreeImportRequested;
        WorkspaceHomeControl.StartLocalTerminalRequested += OnHomeStartLocalTerminalRequested;

        if (DataContext is MainWindowViewModel { SessionTree: { } tree })
        {
            tree.SessionLaunchRequested += OnSessionLaunchRequested;
            tree.LocalShellLaunchRequested += OnLocalShellLaunchRequested;
            tree.LocalShellSplitRequested += OnLocalShellSplitRequested;
            tree.LocalShellSetDefaultRequested += OnLocalShellSetDefaultRequested;
        }
    }

    private void UnwireSessionTreeEvents()
    {
        RemoveHandler(KeyDownEvent, OnWindowKeyDownTunnel);
        SessionTreeControl.NewSessionRequested -= OnSessionTreeNewSessionRequested;
        SessionTreeControl.NewFolderRequested -= OnSessionTreeNewFolderRequested;
        SessionTreeControl.EditNodeRequested -= OnSessionTreeEditNodeRequested;
        SessionTreeControl.RenameNodeRequested -= OnSessionTreeRenameNodeRequested;
        SessionTreeControl.ImportRequested -= OnSessionTreeImportRequested;
        WorkspaceHomeControl.StartLocalTerminalRequested -= OnHomeStartLocalTerminalRequested;

        if (DataContext is MainWindowViewModel { SessionTree: { } tree })
        {
            tree.SessionLaunchRequested -= OnSessionLaunchRequested;
            tree.LocalShellLaunchRequested -= OnLocalShellLaunchRequested;
            tree.LocalShellSplitRequested -= OnLocalShellSplitRequested;
            tree.LocalShellSetDefaultRequested -= OnLocalShellSetDefaultRequested;
        }
    }

    private async Task InitializeSessionTreeAsync()
    {
        if (DataContext is not MainWindowViewModel { SessionTree: { } tree })
        {
            return;
        }

        try
        {
            await tree.LoadAsync(_lifetimeCts.Token).ConfigureAwait(true);
            SyncLocalShellsToTree(WorkspaceHost.DetectedShells);
            if (_compositionRoot is not null)
            {
                _ = _compositionRoot.StartBackgroundServicesAsync();
            }
        }
        catch (OperationCanceledException)
        {
            Debug.WriteLine("Session tree initialization cancelled during window shutdown.");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to load sessions: {ex.Message}");
            if (DataContext is MainWindowViewModel vm)
            {
                vm.StatusText = $"Failed to load sessions: {ex.Message}";
            }
        }
    }

    private void OnSessionLaunchRequested(SessionDefinition session, EffectiveSession effective)
    {
        if (session.Protocol == ProtocolType.LocalShell)
        {
            SetHomeViewVisible(false);
            LocalShellInfo? matched = FindMatchingLocalShell(session);
            WorkspaceHost.CreateNewTab(session.Name, select: true, shell: matched);
            SetStatus($"Opened local shell session '{session.Name}'.");
            return;
        }

        string envBadge = SessionTreeProjectionBuilder.ResolveEnvironmentBadge(effective.Tags);
        string guardPrefix = string.IsNullOrEmpty(envBadge) ? string.Empty : $"[{envBadge} GUARD] ";
        string userPrefix = string.IsNullOrWhiteSpace(effective.Username) ? string.Empty : $"{effective.Username}@";
        string endpoint = effective.Port > 0 ? $"{userPrefix}{effective.Host}:{effective.Port}" : $"{userPrefix}{effective.Host}";

        SetStatus(
            $"{guardPrefix}Session '{effective.Name}' ({effective.Protocol} -> {endpoint}) loaded; remote transport activates in Milestone 3.");
    }

    private LocalShellInfo? FindMatchingLocalShell(SessionDefinition session)
    {
        if (WorkspaceHost.DetectedShells.Count == 0)
        {
            return WorkspaceHost.SelectedDefaultShell;
        }

        string hint = !string.IsNullOrWhiteSpace(session.Host) ? session.Host : session.Name;
        foreach (LocalShellInfo shell in WorkspaceHost.DetectedShells)
        {
            if (shell.Id.Equals(hint, StringComparison.OrdinalIgnoreCase) ||
                shell.DisplayName.Contains(hint, StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileNameWithoutExtension(shell.ExecutablePath).Equals(hint, StringComparison.OrdinalIgnoreCase))
            {
                return shell;
            }
        }

        return WorkspaceHost.SelectedDefaultShell;
    }

    private void UpdateSidebarLayout()
    {
        bool showSidebar = !WorkspaceHost.IsFocusMode && !_isSidebarCollapsed;
        SidebarChrome.IsVisible = showSidebar;
        RootLayoutGrid.ColumnDefinitions[0].Width = showSidebar
            ? new GridLength(DefaultSidebarWidth, GridUnitType.Pixel)
            : new GridLength(0, GridUnitType.Pixel);
    }

    private async Task<IReadOnlyList<SecretMetadata>?> TryListVaultSecretsAsync()
    {
        if (_compositionRoot?.VaultService is not { IsUnlocked: true } vault)
        {
            return null;
        }

        try
        {
            return await vault.ListSecretsAsync(_lifetimeCts.Token).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to list vault secrets for picker: {ex.Message}");
            return null;
        }
    }

    private static string? ResolveSelectedFolderId(SessionTreeViewModel tree)
    {
        if (tree.SelectedNode is null || tree.SelectedNode.IsReadOnly || tree.SelectedNode.IsVirtualRoot)
        {
            return null;
        }

        return tree.SelectedNode.IsFolder ? tree.SelectedNode.Id : tree.SelectedNode.ParentFolderId;
    }

    private void SetStatus(string message)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            vm.StatusText = message;
        }
    }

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

    private void OnActivityHomeClick(object? sender, RoutedEventArgs e)
    {
        SetHomeViewVisible(!IsHomeViewVisible);
    }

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
