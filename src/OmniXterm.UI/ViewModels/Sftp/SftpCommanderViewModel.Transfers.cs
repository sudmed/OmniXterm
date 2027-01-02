using System.Diagnostics;
using Avalonia.Threading;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Sftp;
using OmniXterm.Protocols.Ssh.Transfers;

namespace OmniXterm.UI.ViewModels.Sftp;

public sealed partial class SftpCommanderViewModel
{
    public async Task<string?> TransferEntryAsync(
        SftpCommanderPaneViewModel sourcePane,
        SftpCommanderPaneViewModel targetPane,
        SftpFileItemViewModel entry,
        bool isMove,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sourcePane);
        ArgumentNullException.ThrowIfNull(targetPane);
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.IsParentLink)
        {
            return null;
        }

        if (sourcePane.IsLocal && targetPane.IsLocal)
        {
            return await TransferLocalToLocalAsync(targetPane, entry, isMove, ct).ConfigureAwait(true);
        }

        if (sourcePane.IsLocal && !targetPane.IsLocal)
        {
            return EnqueueLocalToRemote(sourcePane, targetPane, entry, isMove);
        }

        if (!sourcePane.IsLocal && targetPane.IsLocal)
        {
            return EnqueueRemoteToLocal(sourcePane, targetPane, entry, isMove);
        }

        return await EnqueueRemoteToRemoteAsync(sourcePane, targetPane, entry, isMove, ct).ConfigureAwait(true);
    }

    private string? EnqueueLocalToRemote(
        SftpCommanderPaneViewModel sourcePane,
        SftpCommanderPaneViewModel targetPane,
        SftpFileItemViewModel entry,
        bool isMove)
    {
        if (targetPane.RemoteBinding is not { } targetRemote)
        {
            return null;
        }

        string dest = RemotePathHelper.CombineRemotePath(targetPane.CurrentPath, entry.Name);
        string id = _transferQueue.Enqueue(new TransferRequest(
            SourceSessionId: targetRemote.SessionId,
            Direction: TransferDirection.Upload,
            SourcePath: entry.FullPath,
            DestinationPath: dest,
            ConflictPolicy: TransferConflictPolicy.Overwrite,
            IsDirectory: entry.IsDirectory));

        TrackPendingMove(id, isMove, sourcePane, entry);
        StatusMessage = $"{(isMove ? "Move" : "Copy")} queued: {entry.Name} -> {dest}";
        return id;
    }

    private string? EnqueueRemoteToLocal(
        SftpCommanderPaneViewModel sourcePane,
        SftpCommanderPaneViewModel targetPane,
        SftpFileItemViewModel entry,
        bool isMove)
    {
        if (sourcePane.RemoteBinding is not { } sourceRemote)
        {
            return null;
        }

        string dest = RemotePathHelper.ResolveSafeLocalPath(targetPane.CurrentPath, entry.Name);
        string id = _transferQueue.Enqueue(new TransferRequest(
            SourceSessionId: sourceRemote.SessionId,
            Direction: TransferDirection.Download,
            SourcePath: entry.FullPath,
            DestinationPath: dest,
            ConflictPolicy: TransferConflictPolicy.Overwrite,
            IsDirectory: entry.IsDirectory));

        TrackPendingMove(id, isMove, sourcePane, entry);
        StatusMessage = $"{(isMove ? "Move" : "Copy")} queued: {entry.Name} -> {dest}";
        return id;
    }

    private async Task<string?> EnqueueRemoteToRemoteAsync(
        SftpCommanderPaneViewModel sourcePane,
        SftpCommanderPaneViewModel targetPane,
        SftpFileItemViewModel entry,
        bool isMove,
        CancellationToken ct)
    {
        if (sourcePane.RemoteBinding is not { } sourceRemote || targetPane.RemoteBinding is not { } targetRemote)
        {
            return null;
        }

        string normSource = RemotePathHelper.NormalizeRemotePath(entry.FullPath);
        string dest = RemotePathHelper.CombineRemotePath(targetPane.CurrentPath, entry.Name);
        if (string.Equals(sourceRemote.SessionId, targetRemote.SessionId, StringComparison.Ordinal)
            && IsRemoteSelfOrDescendant(normSource, dest, entry.IsDirectory))
        {
            StatusMessage = "Cannot copy or move a remote item onto itself or into a descendant.";
            return null;
        }

        _ = await sourceRemote.GetOrOpenSftpClientAsync(ct).ConfigureAwait(true);
        _ = await targetRemote.GetOrOpenSftpClientAsync(ct).ConfigureAwait(true);

        RemoteTransferMode mode = SelectedRemoteMode;
        (bool approved, Func<DirectTransferSecurityWarning, Task<bool>>? preApprovedConfirmer) =
            await TryApproveDirectTransferAsync(sourceRemote, targetRemote, normSource, dest, mode).ConfigureAwait(true);
        if (!approved)
        {
            StatusMessage = "Direct host-to-host transfer canceled by user.";
            return null;
        }

        var request = new TransferRequest(
            SourceSessionId: sourceRemote.SessionId,
            Direction: TransferDirection.RemoteToRemote,
            SourcePath: normSource,
            DestinationPath: dest,
            ConflictPolicy: TransferConflictPolicy.Overwrite,
            DestinationSessionId: targetRemote.SessionId,
            RemoteMode: mode,
            IsDirectory: entry.IsDirectory);

        string id = preApprovedConfirmer is not null && _transferQueue is TransferQueue concreteQueue
            ? concreteQueue.Enqueue(request, preApprovedConfirmer)
            : _transferQueue.Enqueue(request);

        TrackPendingMove(id, isMove, sourcePane, entry);
        StatusMessage = $"Remote {(mode == RemoteTransferMode.DirectHostToHost ? "Direct" : "Client-Relay")} queued: {entry.Name}";
        return id;
    }

    private async Task<(bool Approved, Func<DirectTransferSecurityWarning, Task<bool>>? PreApproval)>
        TryApproveDirectTransferAsync(
            SshSessionBinding sourceRemote,
            SshSessionBinding targetRemote,
            string normSource,
            string dest,
            RemoteTransferMode mode)
    {
        if (mode != RemoteTransferMode.DirectHostToHost || _directTransferConfirmer is null)
        {
            return (true, null);
        }

        var warning = new DirectTransferSecurityWarning(
            SourceHost: sourceRemote.Endpoint.Host,
            DestinationHost: targetRemote.Endpoint.Host,
            SourcePath: normSource,
            DestinationPath: dest,
            WarningMessage:
                $"Direct host-to-host transfer runs SCP on '{sourceRemote.Endpoint.Host}' toward " +
                $"'{targetRemote.Endpoint.Host}', requiring direct network reachability and exposing " +
                "host credentials or SSH agent between remote hosts.");

        bool approved = await _directTransferConfirmer(warning).ConfigureAwait(true);
        return approved ? (true, CreateSingleUseDirectApproval(warning)) : (false, null);
    }

    private static Func<DirectTransferSecurityWarning, Task<bool>> CreateSingleUseDirectApproval(
        DirectTransferSecurityWarning approvedWarning)
    {
        int consumed = 0;
        return candidate =>
        {
            bool matches = Interlocked.Exchange(ref consumed, 1) == 0
                && string.Equals(candidate.SourceHost, approvedWarning.SourceHost, StringComparison.Ordinal)
                && string.Equals(candidate.DestinationHost, approvedWarning.DestinationHost, StringComparison.Ordinal)
                && string.Equals(candidate.SourcePath, approvedWarning.SourcePath, StringComparison.Ordinal)
                && string.Equals(candidate.DestinationPath, approvedWarning.DestinationPath, StringComparison.Ordinal);
            return Task.FromResult(matches);
        };
    }

    private static bool IsRemoteSelfOrDescendant(string normSource, string normDest, bool isDirectory)
    {
        if (string.Equals(normSource, normDest, StringComparison.Ordinal))
        {
            return true;
        }

        if (!isDirectory)
        {
            return false;
        }

        string prefix = normSource == "/" ? "/" : normSource + "/";
        return normDest.StartsWith(prefix, StringComparison.Ordinal);
    }

    private void TrackPendingMove(
        string transferId,
        bool isMove,
        SftpCommanderPaneViewModel sourcePane,
        SftpFileItemViewModel entry)
    {
        if (isMove)
        {
            _pendingMoves[transferId] = new PendingMoveCleanup(sourcePane, entry);
        }
    }

    private void OnTransferProgressChanged(TransferProgress progress)
    {
        if (_disposed || progress.State is not (TransferState.Completed or TransferState.Failed or TransferState.Canceled))
        {
            return;
        }

        if (_pendingMoves.TryRemove(progress.TransferId, out PendingMoveCleanup? move)
            && progress.State == TransferState.Completed)
        {
            Dispatcher.UIThread.Post(() => _ = CompleteMoveCleanupAsync(move));
            return;
        }

        if (progress.State == TransferState.Completed)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed)
                {
                    _ = LeftPane.RefreshAsync();
                    _ = RightPane.RefreshAsync();
                }
            });
        }
    }

    private async Task CompleteMoveCleanupAsync(PendingMoveCleanup move)
    {
        try
        {
            if (move.SourcePane.IsLocal)
            {
                if (move.Entry.IsDirectory) { Directory.Delete(move.Entry.FullPath, recursive: true); }
                else if (File.Exists(move.Entry.FullPath)) { File.Delete(move.Entry.FullPath); }
            }
            else if (move.SourcePane.RemoteBinding is { } binding)
            {
                ISftpClient client = await binding.GetOrOpenSftpClientAsync().ConfigureAwait(true);
                await client.DeleteAsync(move.Entry.FullPath, recursive: move.Entry.IsDirectory).ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Move source cleanup failed for '{move.Entry.FullPath}': {ex.Message}");
        }

        if (!_disposed)
        {
            await LeftPane.RefreshAsync().ConfigureAwait(true);
            await RightPane.RefreshAsync().ConfigureAwait(true);
        }
    }
}
