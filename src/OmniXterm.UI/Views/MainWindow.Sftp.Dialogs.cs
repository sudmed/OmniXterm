using System.Diagnostics;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Sftp;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.ViewModels.Sessions;
using OmniXterm.UI.ViewModels.Sftp;
using OmniXterm.UI.Views.Dialogs;

namespace OmniXterm.UI.Views;

public sealed partial class MainWindow
{
    public async Task OpenSftpCommanderWindowAsync()
    {
        if (_compositionRoot is null)
        {
            return;
        }

        SshSessionBinding? primary = DataContext is MainWindowViewModel { SftpBrowser.ActiveBinding: { } active }
            ? active
            : GetActiveSshBindings().FirstOrDefault();

        var vm = new SftpCommanderViewModel(
            _compositionRoot.TransferQueue,
            GetActiveSshBindings(),
            primary,
            PromptDirectTransferWarningOnUiThreadAsync);
        var window = new SftpCommanderWindow(vm);
        await window.ShowDialog(this).ConfigureAwait(true);
    }

    public async Task OpenRemoteFileBuiltInEditorAsync(SftpFileItemViewModel entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (_compositionRoot is null
            || DataContext is not MainWindowViewModel { SftpBrowser: { ActiveBinding: { } binding } sftpVm })
        {
            return;
        }

        ISftpClient client = await binding.GetOrOpenSftpClientAsync(_lifetimeCts.Token).ConfigureAwait(true);
        BuiltInRemoteFileDocument document = await _compositionRoot.RemoteFileEditSyncService
            .OpenForBuiltInEditAsync(binding.SessionId, client, entry.FullPath, createBackupOnSave: false, _lifetimeCts.Token)
            .ConfigureAwait(true);

        await using var editorVm = new RemoteFileEditorViewModel(_compositionRoot.RemoteFileEditSyncService, document);
        var dialog = new RemoteFileEditorDialog(editorVm);
        await dialog.ShowDialog(this).ConfigureAwait(true);
        await sftpVm.RefreshAsync(_lifetimeCts.Token).ConfigureAwait(true);
    }

    public async Task OpenRemoteFileExternalEditorAsync(SftpFileItemViewModel entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (_compositionRoot is null
            || DataContext is not MainWindowViewModel { SftpBrowser: { ActiveBinding: { } binding } sftpVm })
        {
            return;
        }

        ISftpClient client = await binding.GetOrOpenSftpClientAsync(_lifetimeCts.Token).ConfigureAwait(true);
        RemoteFileEditHandle handle = await _compositionRoot.RemoteFileEditSyncService
            .OpenForExternalEditAsync(binding.SessionId, client, entry.FullPath, createBackupOnSave: false, _lifetimeCts.Token)
            .ConfigureAwait(true);

        try
        {
            _compositionRoot.ExternalEditorLauncher.Launch(handle.LocalPath, _compositionRoot.Options.ExternalEditorPath);
        }
        catch
        {
            await _compositionRoot.RemoteFileEditSyncService.CloseEditSessionAsync(handle.EditId).ConfigureAwait(true);
            throw;
        }

        sftpVm.StatusMessage = $"Watching external edit for '{entry.Name}'...";
        SetStatus($"Opened '{entry.Name}' in external editor (auto-sync active).");
    }

    public async Task OpenSftpPermissionsDialogAsync(SftpFileItemViewModel entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (DataContext is not MainWindowViewModel { SftpBrowser: { } sftpVm })
        {
            return;
        }

        var vm = new SftpPermissionsViewModel(entry);
        var dialog = new SftpPermissionsDialog(vm);
        SftpPermissionsResult? result = await dialog.ShowDialog<SftpPermissionsResult?>(this).ConfigureAwait(true);
        if (result is not null)
        {
            _ = await sftpVm.ApplyPermissionsAsync(
                entry, result.UnixPermissions, result.UserId, result.GroupId, result.Recursive, _lifetimeCts.Token)
                .ConfigureAwait(true);
        }
    }

    private void OnSftpUploadFilesRequested() => _ = RunDialogSafeAsync(PromptUploadFilesAsync);

    private void OnSftpDownloadEntryRequested(SftpFileItemViewModel entry) =>
        _ = RunDialogSafeAsync(() => PromptDownloadEntryAsync(entry));

    private void OnSftpNewFolderRequested() => _ = RunDialogSafeAsync(PromptNewRemoteFolderAsync);

    private void OnSftpNewFileRequested() => _ = RunDialogSafeAsync(PromptNewRemoteFileAsync);

    private void OnSftpRenameEntryRequested(SftpFileItemViewModel entry) =>
        _ = RunDialogSafeAsync(() => PromptRenameRemoteEntryAsync(entry));

    private void OnSftpPermissionsRequested(SftpFileItemViewModel entry) =>
        _ = RunDialogSafeAsync(() => OpenSftpPermissionsDialogAsync(entry));

    private void OnSftpEditBuiltInRequested(SftpFileItemViewModel entry) =>
        _ = RunDialogSafeAsync(() => OpenRemoteFileBuiltInEditorAsync(entry));

    private void OnSftpEditExternalRequested(SftpFileItemViewModel entry) =>
        _ = RunDialogSafeAsync(() => OpenRemoteFileExternalEditorAsync(entry));

    private void OnSftpCommanderRequested() => _ = RunDialogSafeAsync(OpenSftpCommanderWindowAsync);

    private async Task PromptUploadFilesAsync()
    {
        if (DataContext is not MainWindowViewModel { SftpBrowser: { IsBoundToSshSession: true } sftpVm })
        {
            return;
        }

        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Upload Files to Remote Directory",
            AllowMultiple = true,
        }).ConfigureAwait(true);

        List<string> paths = files
            .Select(static f => f.TryGetLocalPath())
            .Where(static p => !string.IsNullOrWhiteSpace(p))
            .Cast<string>()
            .ToList();

        if (paths.Count > 0)
        {
            _ = sftpVm.EnqueueUploadLocalPaths(paths);
        }
    }

    private async Task PromptDownloadEntryAsync(SftpFileItemViewModel entry)
    {
        if (DataContext is not MainWindowViewModel { SftpBrowser: { IsBoundToSshSession: true } sftpVm })
        {
            return;
        }

        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = $"Download '{entry.Name}' to Folder",
            AllowMultiple = false,
        }).ConfigureAwait(true);

        string? localDir = folders.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(localDir))
        {
            _ = sftpVm.EnqueueDownloadEntry(entry, localDir);
        }
    }

    private async Task PromptNewRemoteFolderAsync()
    {
        if (DataContext is not MainWindowViewModel { SftpBrowser: { IsBoundToSshSession: true } sftpVm })
        {
            return;
        }

        var vm = new RenameNodeViewModel("Folder", "new-folder");
        var dialog = new RenameNodeDialog(vm);
        string? name = await dialog.ShowDialog<string?>(this).ConfigureAwait(true);
        if (!string.IsNullOrWhiteSpace(name))
        {
            _ = await sftpVm.CreateFolderAsync(name, _lifetimeCts.Token).ConfigureAwait(true);
        }
    }

    private async Task PromptNewRemoteFileAsync()
    {
        if (DataContext is not MainWindowViewModel { SftpBrowser: { IsBoundToSshSession: true } sftpVm })
        {
            return;
        }

        var vm = new RenameNodeViewModel("File", "new-file.txt");
        var dialog = new RenameNodeDialog(vm);
        string? name = await dialog.ShowDialog<string?>(this).ConfigureAwait(true);
        if (!string.IsNullOrWhiteSpace(name))
        {
            _ = await sftpVm.CreateFileAsync(name, _lifetimeCts.Token).ConfigureAwait(true);
        }
    }

    private async Task PromptRenameRemoteEntryAsync(SftpFileItemViewModel entry)
    {
        if (DataContext is not MainWindowViewModel { SftpBrowser: { IsBoundToSshSession: true } sftpVm })
        {
            return;
        }

        var vm = new RenameNodeViewModel(entry.IsDirectory ? "Folder" : "File", entry.Name);
        var dialog = new RenameNodeDialog(vm);
        string? newName = await dialog.ShowDialog<string?>(this).ConfigureAwait(true);
        if (!string.IsNullOrWhiteSpace(newName) && !string.Equals(newName, entry.Name, StringComparison.Ordinal))
        {
            _ = await sftpVm.RenameEntryAsync(entry, newName, _lifetimeCts.Token).ConfigureAwait(true);
        }
    }

    private async Task<bool> PromptDirectTransferWarningOnUiThreadAsync(DirectTransferSecurityWarning warning)
    {
        if (IsClosingOrClosed)
        {
            return false;
        }

        async Task<bool> ShowAsync()
        {
            var dialog = new DirectTransferWarningDialog(new DirectTransferWarningViewModel(warning));
            bool? approved = await dialog.ShowDialog<bool?>(this).ConfigureAwait(true);
            return approved == true;
        }

        try
        {
            return Dispatcher.UIThread.CheckAccess()
                ? await ShowAsync().ConfigureAwait(true)
                : await Dispatcher.UIThread.InvokeAsync(ShowAsync).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Direct transfer warning dialog failed: {ex.Message}");
            return false;
        }
    }
}
