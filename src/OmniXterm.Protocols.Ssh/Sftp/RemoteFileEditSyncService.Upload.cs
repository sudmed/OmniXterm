using System.Diagnostics;
using System.Security.Cryptography;
using OmniXterm.Contracts.Protocols;

namespace OmniXterm.Protocols.Ssh.Sftp;

public sealed partial class RemoteFileEditSyncService
{
    private void AttachFileWatcher(ActiveEditEntry entry)
    {
        var watcher = new FileSystemWatcher(entry.LocalDirectory)
        {
            IncludeSubdirectories = false,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
            EnableRaisingEvents = true,
        };

        watcher.Changed += (_, e) => OnTempFileTouched(entry, e.Name);
        watcher.Created += (_, e) => OnTempFileTouched(entry, e.Name);
        watcher.Renamed += (_, e) => OnTempFileTouched(entry, e.Name);
        entry.Watcher = watcher;
    }

    private void OnTempFileTouched(ActiveEditEntry entry, string? changedName)
    {
        if (entry.IsClosed || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (!string.IsNullOrEmpty(changedName)
            && !string.Equals(changedName, entry.SafeFileName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        ScheduleDebouncedUpload(entry);
    }

    private void ScheduleDebouncedUpload(ActiveEditEntry entry)
    {
        lock (entry.DebounceGate)
        {
            if (entry.IsClosed)
            {
                return;
            }

            entry.PendingDebounceCts?.Cancel();
            entry.PendingDebounceCts?.Dispose();
            var nextCts = new CancellationTokenSource();
            entry.PendingDebounceCts = nextCts;
            CancellationToken token = nextCts.Token;
            entry.ActiveDebounceTask = RunDebouncedUploadAsync(entry, token);
        }
    }

    private async Task RunDebouncedUploadAsync(ActiveEditEntry entry, CancellationToken debounceCt)
    {
        try
        {
            await Task.Delay(_debounceInterval, debounceCt).ConfigureAwait(false);
            if (entry.IsClosed || Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            await entry.SyncGate.WaitAsync(debounceCt).ConfigureAwait(false);
            try
            {
                if (entry.IsClosed || !File.Exists(entry.LocalPath))
                {
                    return;
                }

                byte[] hash = await ComputeFileSha256WithRetryAsync(entry.LocalPath, debounceCt).ConfigureAwait(false);
                if (entry.LastSyncedHash is not null && hash.AsSpan().SequenceEqual(entry.LastSyncedHash))
                {
                    return;
                }

                await UploadAtomicLockedAsync(entry, debounceCt).ConfigureAwait(false);
            }
            finally
            {
                entry.SyncGate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            Debug.WriteLine($"Debounced remote edit upload superseded for '{entry.RemotePath}'.");
        }
        catch (ObjectDisposedException) when (entry.IsClosed || Volatile.Read(ref _disposed) != 0)
        {
            Debug.WriteLine($"Debounced remote edit upload stopped after session close for '{entry.RemotePath}'.");
        }
        catch (Exception ex)
        {
            if (!entry.IsClosed && Volatile.Read(ref _disposed) == 0)
            {
                EmitEvent(entry, RemoteEditSyncState.Error, $"Auto-upload failed: {ex.Message}");
            }
        }
    }

    private async Task UploadAtomicLockedAsync(ActiveEditEntry entry, CancellationToken ct)
    {
        EmitEvent(entry, RemoteEditSyncState.Uploading, $"Uploading {entry.SafeFileName}...");
        string parentDir = RemotePathHelper.GetRemoteParentPath(entry.RemotePath);
        string fileName = RemotePathHelper.GetRemoteFileName(entry.RemotePath);
        string safePrefix = fileName.Length > 90 ? fileName[..90] : fileName;
        string randomSuffix = Guid.NewGuid().ToString("N")[..8];
        string tempName = $".{safePrefix}.oxtmp.{randomSuffix}";
        string tempRemotePath = RemotePathHelper.CombineRemotePath(parentDir, tempName);

        bool tempUploaded = false;
        try
        {
            await UploadLocalWithRetryAsync(entry.SftpClient, entry.LocalPath, tempRemotePath, ct).ConfigureAwait(false);
            tempUploaded = true;

            if (entry.CreateBackupOnSave && await entry.SftpClient.ExistsAsync(entry.RemotePath, ct).ConfigureAwait(false))
            {
                await CreateRemoteBackupAsync(entry.SftpClient, entry.RemotePath, ct).ConfigureAwait(false);
            }

            await ReplaceRemoteTargetAsync(entry.SftpClient, tempRemotePath, entry.RemotePath, ct).ConfigureAwait(false);
            tempUploaded = false;

            entry.LastSyncedHash = await ComputeFileSha256WithRetryAsync(entry.LocalPath, ct).ConfigureAwait(false);
            EmitEvent(entry, RemoteEditSyncState.Synced, $"Synced {entry.SafeFileName}");
        }
        finally
        {
            if (tempUploaded)
            {
                await TryDeleteRemoteSafelyAsync(entry.SftpClient, tempRemotePath).ConfigureAwait(false);
            }
        }
    }

    private async Task UploadLocalWithRetryAsync(
        ISftpClient sftpClient,
        string localPath,
        string remotePath,
        CancellationToken ct)
    {
        for (int attempt = 0; attempt < MaxSharingRetries; attempt++)
        {
            try
            {
                await sftpClient.UploadFileAsync(localPath, remotePath, resumeOffset: 0, progress: null, ct)
                    .ConfigureAwait(false);
                return;
            }
            catch (IOException) when (attempt + 1 < MaxSharingRetries)
            {
                await Task.Delay(_sharingRetryInterval, ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task CreateRemoteBackupAsync(ISftpClient sftpClient, string remotePath, CancellationToken ct)
    {
        string backupPath = remotePath + ".bak";
        await TryDeleteRemoteSafelyAsync(sftpClient, backupPath).ConfigureAwait(false);

        await using Stream source = await sftpClient.OpenReadAsync(remotePath, offset: 0, ct).ConfigureAwait(false);
        await using Stream dest = await sftpClient.OpenWriteAsync(backupPath, offset: 0, truncate: true, ct)
            .ConfigureAwait(false);
        await source.CopyToAsync(dest, ct).ConfigureAwait(false);
    }

    private static async Task ReplaceRemoteTargetAsync(
        ISftpClient sftpClient,
        string tempRemotePath,
        string targetRemotePath,
        CancellationToken ct)
    {
        try
        {
            await sftpClient.RenameAsync(tempRemotePath, targetRemotePath, ct).ConfigureAwait(false);
            return;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Debug.WriteLine($"Direct SFTP rename failed ({ex.Message}); attempting remove-and-rename fallback.");
        }

        if (await sftpClient.ExistsAsync(targetRemotePath, ct).ConfigureAwait(false))
        {
            await sftpClient.DeleteAsync(targetRemotePath, recursive: false, ct).ConfigureAwait(false);
        }

        await sftpClient.RenameAsync(tempRemotePath, targetRemotePath, ct).ConfigureAwait(false);
    }

    private static async Task TryDeleteRemoteSafelyAsync(ISftpClient sftpClient, string remotePath)
    {
        try
        {
            if (await sftpClient.ExistsAsync(remotePath).ConfigureAwait(false))
            {
                await sftpClient.DeleteAsync(remotePath, recursive: false).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Best-effort remote temp cleanup failed for '{remotePath}': {ex.Message}");
        }
    }

    private async Task<byte[]> ComputeFileSha256WithRetryAsync(string localPath, CancellationToken ct)
    {
        for (int attempt = 0; attempt < MaxSharingRetries; attempt++)
        {
            try
            {
                return await ComputeFileSha256Async(localPath, ct).ConfigureAwait(false);
            }
            catch (IOException) when (attempt + 1 < MaxSharingRetries)
            {
                await Task.Delay(_sharingRetryInterval, ct).ConfigureAwait(false);
            }
        }

        return await ComputeFileSha256Async(localPath, ct).ConfigureAwait(false);
    }

    private static async Task<byte[]> ComputeFileSha256Async(string localPath, CancellationToken ct)
    {
        await using var stream = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
    }
}
