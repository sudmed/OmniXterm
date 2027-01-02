using System.Diagnostics;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Sftp;

namespace OmniXterm.Protocols.Ssh.Transfers;

public sealed partial class TransferQueue
{
    private CancellationTokenSource? TryEnterRunningState(TransferJob job, CancellationToken shutdownCt)
    {
        TransferProgress runningSnapshot;
        CancellationTokenSource attemptCts;

        lock (job.Sync)
        {
            if (job.State != TransferState.Queued || job.PauseRequested || job.CancelRequested)
            {
                return null;
            }

            attemptCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownCt);
            job.AttemptCts = attemptCts;
            job.State = TransferState.Running;
            job.ErrorMessage = null;
            job.SpeedTracker.Reset(job.BytesTransferred);
            job.LastProgressEmitTimestamp = _timeProvider.GetTimestamp();
            runningSnapshot = job.ToSnapshotUnlocked();
        }

        EmitProgress(runningSnapshot);
        return attemptCts;
    }

    private async Task<(bool ShouldProceed, string ResolvedPath)> ResolveConflictAsync(
        TransferJob job,
        string destinationPath,
        bool isRemoteDestination,
        long sourceSize,
        DateTimeOffset sourceModifiedUtc,
        RemoteFileEntry? existingDestination,
        Func<string, CancellationToken, Task<bool>> existsAsync,
        CancellationToken ct)
    {
        if (existingDestination is null)
        {
            return (true, destinationPath);
        }

        TransferConflictPolicy effectivePolicy = job.Request.ConflictPolicy;
        if (effectivePolicy == TransferConflictPolicy.Ask)
        {
            if (_conflictResolver is null)
            {
                throw new IOException(
                    $"Destination '{destinationPath}' already exists and no conflict resolver is configured.");
            }

            var context = new TransferConflictContext(
                job.TransferId,
                job.Request.Direction,
                job.Request.SourcePath,
                destinationPath,
                sourceSize,
                sourceModifiedUtc,
                existingDestination.SizeBytes,
                existingDestination.LastModifiedUtc);
            effectivePolicy = await _conflictResolver(context, ct).ConfigureAwait(false);
        }

        return effectivePolicy switch
        {
            TransferConflictPolicy.Overwrite => (true, destinationPath),
            TransferConflictPolicy.Skip => (false, destinationPath),
            TransferConflictPolicy.OverwriteIfNewer =>
                (sourceModifiedUtc > existingDestination.LastModifiedUtc, destinationPath),
            TransferConflictPolicy.Rename => (true, await RemotePathHelper
                .GenerateUniquePathAsync(destinationPath, isRemoteDestination, existsAsync, ct)
                .ConfigureAwait(false)),
            _ => throw new IOException($"Destination conflict at '{destinationPath}' was not resolved."),
        };
    }

    private IProgress<long> CreateJobProgressReporter(TransferJob job) =>
        new SynchronousProgress(bytes => RecordProgress(job, bytes));

    private void RecordProgress(TransferJob job, long bytesTransferred)
    {
        TransferProgress? snapshotToEmit = null;

        lock (job.Sync)
        {
            if (job.State != TransferState.Running)
            {
                return;
            }

            job.BytesTransferred = Math.Max(job.BytesTransferred, bytesTransferred);
            (double bps, TimeSpan? eta) = job.SpeedTracker.Update(job.BytesTransferred, job.TotalBytes);
            job.BytesPerSecond = bps;
            job.EstimatedRemaining = eta;

            long now = _timeProvider.GetTimestamp();
            if (_timeProvider.GetElapsedTime(job.LastProgressEmitTimestamp, now) >= _progressNotifyInterval)
            {
                job.LastProgressEmitTimestamp = now;
                snapshotToEmit = job.ToSnapshotUnlocked();
            }
        }

        if (snapshotToEmit is not null)
        {
            EmitProgress(snapshotToEmit);
        }
    }

    private void HandleJobCanceledOrPaused(TransferJob job)
    {
        TransferProgress snapshot;
        TaskCompletionSource<TransferProgress>? terminalTcs = null;
        bool shouldRequeue = false;

        lock (job.Sync)
        {
            job.BytesPerSecond = 0;
            job.EstimatedRemaining = null;

            if (job.CancelRequested || Volatile.Read(ref _disposed) != 0)
            {
                job.State = TransferState.Canceled;
                terminalTcs = job.TerminalTcs;
            }
            else if (job.ResumeAfterPause)
            {
                job.ResumeAfterPause = false;
                job.PauseRequested = false;
                job.State = TransferState.Queued;
                shouldRequeue = true;
            }
            else if (job.PauseRequested)
            {
                job.State = TransferState.Paused;
            }
            else
            {
                job.State = TransferState.Canceled;
                terminalTcs = job.TerminalTcs;
            }

            snapshot = job.ToSnapshotUnlocked();
        }

        terminalTcs?.TrySetResult(snapshot);
        EmitProgress(snapshot);

        if (shouldRequeue)
        {
            _dispatchChannel.Writer.TryWrite(job.TransferId);
        }
    }

    private void CompleteJobSuccess(TransferJob job)
    {
        TransferProgress snapshot;
        TaskCompletionSource<TransferProgress> terminalTcs;
        lock (job.Sync)
        {
            job.State = TransferState.Completed;
            job.EstimatedRemaining = TimeSpan.Zero;
            snapshot = job.ToSnapshotUnlocked();
            terminalTcs = job.TerminalTcs;
        }

        terminalTcs.TrySetResult(snapshot);
        EmitProgress(snapshot);
    }

    private void CompleteJobFailure(TransferJob job, string errorMessage)
    {
        TransferProgress snapshot;
        TaskCompletionSource<TransferProgress> terminalTcs;
        lock (job.Sync)
        {
            job.State = TransferState.Failed;
            job.ErrorMessage = errorMessage;
            job.BytesPerSecond = 0;
            job.EstimatedRemaining = null;
            snapshot = job.ToSnapshotUnlocked();
            terminalTcs = job.TerminalTcs;
        }

        terminalTcs.TrySetResult(snapshot);
        EmitProgress(snapshot);
    }

    private void EmitProgress(TransferProgress progress)
    {
        try
        {
            ProgressChanged?.Invoke(progress);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"TransferQueue ProgressChanged handler threw: {ex.Message}");
        }
    }

    private static void CancelSafely(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            Debug.WriteLine("Transfer attempt CTS already disposed before cancel.");
        }
    }

    private static void SetJobTotalBytes(TransferJob job, long totalBytes)
    {
        lock (job.Sync)
        {
            job.TotalBytes = Math.Max(0, totalBytes);
        }
    }

    private static void SetResolvedDestination(TransferJob job, string destinationPath)
    {
        lock (job.Sync)
        {
            job.ResolvedDestinationPath = destinationPath;
            job.ConflictResolved = true;
        }
    }

    private static void ResetJobProgressForAttempt(TransferJob job, long resumeOffset)
    {
        lock (job.Sync)
        {
            job.BytesTransferred = Math.Max(0, resumeOffset);
            job.BytesPerSecond = 0;
            job.EstimatedRemaining = null;
            job.SpeedTracker.Reset(job.BytesTransferred);
        }
    }

    private static void SetJobCompletedBytes(TransferJob job, long finalBytes)
    {
        lock (job.Sync)
        {
            job.BytesTransferred = Math.Max(job.BytesTransferred, finalBytes);
        }
    }

    private static RemoteFileEntry? TryStatLocalFile(string localPath)
    {
        var fi = new FileInfo(localPath);
        if (!fi.Exists)
        {
            return null;
        }

        return new RemoteFileEntry(
            Name: fi.Name,
            FullPath: fi.FullName,
            IsDirectory: false,
            IsSymlink: fi.LinkTarget is not null,
            SymlinkTarget: fi.LinkTarget,
            SizeBytes: fi.Length,
            LastModifiedUtc: new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero),
            UnixPermissions: 0,
            Owner: string.Empty,
            Group: string.Empty);
    }

    private sealed class SynchronousProgress(Action<long> callback) : IProgress<long>
    {
        public void Report(long value) => callback(value);
    }
}
