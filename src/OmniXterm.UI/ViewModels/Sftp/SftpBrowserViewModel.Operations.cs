using System.Diagnostics;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Sftp;

namespace OmniXterm.UI.ViewModels.Sftp;

public sealed partial class SftpBrowserViewModel
{
    public async Task<bool> CreateFolderAsync(string folderName, CancellationToken ct = default)
    {
        SshSessionBinding? binding = _activeBinding;
        if (binding is null || !IsBoundToSshSession)
        {
            return false;
        }

        string trimmed = folderName.Trim();
        try
        {
            RemotePathHelper.ValidateRemoteEntryName(trimmed);
            ISftpClient client = await binding.GetOrOpenSftpClientAsync(ct).ConfigureAwait(true);
            string targetPath = RemotePathHelper.CombineRemotePath(CurrentPath, trimmed);
            await client.CreateDirectoryAsync(targetPath, recursive: false, ct).ConfigureAwait(true);
            await RefreshAsync(ct).ConfigureAwait(true);
            StatusMessage = $"Created folder '{trimmed}'.";
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Create folder failed: {ex.Message}";
            return false;
        }
    }

    public async Task<bool> CreateFileAsync(string fileName, CancellationToken ct = default)
    {
        SshSessionBinding? binding = _activeBinding;
        if (binding is null || !IsBoundToSshSession)
        {
            return false;
        }

        string trimmed = fileName.Trim();
        try
        {
            RemotePathHelper.ValidateRemoteEntryName(trimmed);
            ISftpClient client = await binding.GetOrOpenSftpClientAsync(ct).ConfigureAwait(true);
            string targetPath = RemotePathHelper.CombineRemotePath(CurrentPath, trimmed);
            await using Stream stream = await client.OpenWriteAsync(targetPath, offset: 0, truncate: true, ct)
                .ConfigureAwait(true);
            await RefreshAsync(ct).ConfigureAwait(true);
            StatusMessage = $"Created file '{trimmed}'.";
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Create file failed: {ex.Message}";
            return false;
        }
    }

    public async Task<bool> RenameEntryAsync(
        SftpFileItemViewModel entry,
        string newName,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        SshSessionBinding? binding = _activeBinding;
        if (binding is null || !IsBoundToSshSession || entry.IsParentLink)
        {
            return false;
        }

        string trimmed = newName.Trim();
        try
        {
            RemotePathHelper.ValidateRemoteEntryName(trimmed);
            ISftpClient client = await binding.GetOrOpenSftpClientAsync(ct).ConfigureAwait(true);
            string parent = RemotePathHelper.GetRemoteParentPath(entry.FullPath);
            string targetPath = RemotePathHelper.CombineRemotePath(parent, trimmed);
            await client.RenameAsync(entry.FullPath, targetPath, ct).ConfigureAwait(true);
            await RefreshAsync(ct).ConfigureAwait(true);
            StatusMessage = $"Renamed '{entry.Name}' to '{trimmed}'.";
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Rename failed: {ex.Message}";
            return false;
        }
    }

    public async Task<bool> DeleteEntryAsync(SftpFileItemViewModel entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        SshSessionBinding? binding = _activeBinding;
        if (binding is null || !IsBoundToSshSession || entry.IsParentLink)
        {
            return false;
        }

        try
        {
            ISftpClient client = await binding.GetOrOpenSftpClientAsync(ct).ConfigureAwait(true);
            await client.DeleteAsync(entry.FullPath, recursive: entry.IsDirectory, ct).ConfigureAwait(true);
            await RefreshAsync(ct).ConfigureAwait(true);
            StatusMessage = $"Deleted '{entry.Name}'.";
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Delete failed: {ex.Message}";
            return false;
        }
    }

    public async Task<bool> ApplyPermissionsAsync(
        SftpFileItemViewModel entry,
        uint octalMode,
        int? userId,
        int? groupId,
        bool recursive,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        SshSessionBinding? binding = _activeBinding;
        if (binding is null || !IsBoundToSshSession || entry.IsParentLink)
        {
            return false;
        }

        try
        {
            ISftpClient client = await binding.GetOrOpenSftpClientAsync(ct).ConfigureAwait(true);
            await client.ChangePermissionsAsync(entry.FullPath, octalMode, recursive, ct).ConfigureAwait(true);

            if (userId.HasValue || groupId.HasValue)
            {
                await client.ChangeOwnerAsync(entry.FullPath, userId, groupId, recursive, ct).ConfigureAwait(true);
            }

            await RefreshAsync(ct).ConfigureAwait(true);
            StatusMessage = $"Updated permissions on '{entry.Name}'.";
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Permissions update failed: {ex.Message}";
            return false;
        }
    }

    public async Task SearchRemoteRecursiveAsync(string pattern, CancellationToken ct = default)
    {
        SshSessionBinding? binding = _activeBinding;
        if (binding is null || !IsBoundToSshSession || string.IsNullOrWhiteSpace(pattern))
        {
            return;
        }

        IsBusy = true;
        try
        {
            ISftpClient client = await binding.GetOrOpenSftpClientAsync(ct).ConfigureAwait(true);
            var options = new RemoteFileSearchOptions(Pattern: pattern.Trim(), UseGlob: pattern.Contains('*') || pattern.Contains('?'));
            IReadOnlyList<RemoteFileEntry> hits = await client.SearchAsync(CurrentPath, options, ct).ConfigureAwait(true);

            var items = hits.Select(SftpFileItemViewModel.FromRemote).ToList();
            VisibleEntries.ReplaceAll(items);
            StatusMessage = $"Search found {items.Count} match(es) under {CurrentPath}.";
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Remote search failed: {ex.Message}");
            StatusMessage = $"Search failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public IReadOnlyList<string> EnqueueUploadLocalPaths(
        IEnumerable<string> localPaths,
        TransferConflictPolicy conflictPolicy = TransferConflictPolicy.Overwrite)
    {
        ArgumentNullException.ThrowIfNull(localPaths);
        SshSessionBinding? binding = _activeBinding;
        if (binding is null || !IsBoundToSshSession)
        {
            return [];
        }

        var transferIds = new List<string>();
        foreach (string rawPath in localPaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            string fullLocal = Path.GetFullPath(rawPath);
            bool isDir = Directory.Exists(fullLocal);
            bool isFile = !isDir && File.Exists(fullLocal);
            if (!isDir && !isFile)
            {
                continue;
            }

            string name = Path.GetFileName(fullLocal.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            string remoteTarget = RemotePathHelper.CombineRemotePath(CurrentPath, name);
            string id = _transferQueue.Enqueue(new TransferRequest(
                SourceSessionId: binding.SessionId,
                Direction: TransferDirection.Upload,
                SourcePath: fullLocal,
                DestinationPath: remoteTarget,
                ConflictPolicy: conflictPolicy,
                IsDirectory: isDir));
            transferIds.Add(id);
        }

        if (transferIds.Count > 0)
        {
            StatusMessage = $"Queued {transferIds.Count} upload(s) to {CurrentPath}.";
        }

        return transferIds;
    }

    public string? EnqueueDownloadEntry(
        SftpFileItemViewModel entry,
        string localTargetDirectory,
        TransferConflictPolicy conflictPolicy = TransferConflictPolicy.Overwrite)
    {
        ArgumentNullException.ThrowIfNull(entry);
        SshSessionBinding? binding = _activeBinding;
        if (binding is null || !IsBoundToSshSession || entry.IsParentLink || string.IsNullOrWhiteSpace(localTargetDirectory))
        {
            return null;
        }

        string safeDest = RemotePathHelper.ResolveSafeLocalPath(localTargetDirectory, entry.Name);
        string id = _transferQueue.Enqueue(new TransferRequest(
            SourceSessionId: binding.SessionId,
            Direction: TransferDirection.Download,
            SourcePath: entry.FullPath,
            DestinationPath: safeDest,
            ConflictPolicy: conflictPolicy,
            IsDirectory: entry.IsDirectory));

        StatusMessage = $"Queued download of '{entry.Name}'.";
        return id;
    }
}
