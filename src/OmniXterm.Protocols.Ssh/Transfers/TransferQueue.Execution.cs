using System.Diagnostics;
using OmniXterm.Contracts.Protocols;

namespace OmniXterm.Protocols.Ssh.Transfers;

public sealed partial class TransferQueue
{
    private async Task WorkerLoopAsync(CancellationToken shutdownCt)
    {
        try
        {
            await foreach (string transferId in _dispatchChannel.Reader.ReadAllAsync(shutdownCt).ConfigureAwait(false))
            {
                if (_jobs.TryGetValue(transferId, out TransferJob? job))
                {
                    await ExecuteJobAttemptAsync(job, shutdownCt).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            Debug.WriteLine("TransferQueue worker exiting due to shutdown.");
        }
    }

    private async Task ExecuteJobAttemptAsync(TransferJob job, CancellationToken shutdownCt)
    {
        CancellationTokenSource? attemptCts = TryEnterRunningState(job, shutdownCt);
        if (attemptCts is null)
        {
            return;
        }

        try
        {
            await RunJobByDirectionAsync(job, attemptCts.Token).ConfigureAwait(false);
            CompleteJobSuccess(job);
        }
        catch (OperationCanceledException)
        {
            HandleJobCanceledOrPaused(job);
        }
        catch (Exception ex)
        {
            CompleteJobFailure(job, ex.Message);
        }
        finally
        {
            lock (job.Sync)
            {
                if (ReferenceEquals(job.AttemptCts, attemptCts))
                {
                    job.AttemptCts = null;
                }
            }

            attemptCts.Dispose();
        }
    }

    private Task RunJobByDirectionAsync(TransferJob job, CancellationToken ct) =>
        job.Request.Direction switch
        {
            TransferDirection.Upload => ExecuteUploadAsync(job, ct),
            TransferDirection.Download => ExecuteDownloadAsync(job, ct),
            TransferDirection.RemoteToRemote => ExecuteRemoteToRemoteAsync(job, ct),
            _ => throw new NotSupportedException($"Unsupported transfer direction '{job.Request.Direction}'."),
        };

    private async Task ExecuteUploadAsync(TransferJob job, CancellationToken ct)
    {
        RegisteredTransferSession session = _sessionRegistry.GetRequired(job.Request.SourceSessionId);
        if (job.Request.IsDirectory)
        {
            await session.SftpClient
                .UploadDirectoryAsync(job.Request.SourcePath, job.ResolvedDestinationPath, CreateJobProgressReporter(job), ct)
                .ConfigureAwait(false);
            return;
        }

        var localInfo = new FileInfo(job.Request.SourcePath);
        if (!localInfo.Exists)
        {
            throw new FileNotFoundException("Local source file not found.", job.Request.SourcePath);
        }

        SetJobTotalBytes(job, localInfo.Length);
        (bool shouldProceed, string destPath, long resumeOffset) = await PrepareDestinationAsync(
            job,
            isRemoteDestination: true,
            sourceSize: localInfo.Length,
            sourceModifiedUtc: new DateTimeOffset(localInfo.LastWriteTimeUtc, TimeSpan.Zero),
            allowResume: true,
            statDestinationAsync: (path, token) => session.SftpClient.TryStatAsync(path, followSymlinks: true, token),
            existsAsync: session.SftpClient.ExistsAsync,
            ct).ConfigureAwait(false);

        if (!shouldProceed)
        {
            return;
        }

        await session.SftpClient
            .UploadFileAsync(job.Request.SourcePath, destPath, resumeOffset, CreateJobProgressReporter(job), ct)
            .ConfigureAwait(false);
        SetJobCompletedBytes(job, localInfo.Length);
    }

    private async Task ExecuteDownloadAsync(TransferJob job, CancellationToken ct)
    {
        RegisteredTransferSession session = _sessionRegistry.GetRequired(job.Request.SourceSessionId);
        if (job.Request.IsDirectory)
        {
            await session.SftpClient
                .DownloadDirectoryAsync(job.Request.SourcePath, job.ResolvedDestinationPath, CreateJobProgressReporter(job), ct)
                .ConfigureAwait(false);
            return;
        }

        RemoteFileEntry sourceEntry = await session.SftpClient
            .TryStatAsync(job.Request.SourcePath, followSymlinks: true, ct)
            .ConfigureAwait(false)
            ?? throw new FileNotFoundException("Remote source file not found.", job.Request.SourcePath);

        SetJobTotalBytes(job, sourceEntry.SizeBytes);
        (bool shouldProceed, string destPath, long resumeOffset) = await PrepareDestinationAsync(
            job,
            isRemoteDestination: false,
            sourceSize: sourceEntry.SizeBytes,
            sourceModifiedUtc: sourceEntry.LastModifiedUtc,
            allowResume: true,
            statDestinationAsync: static (path, _) => Task.FromResult(TryStatLocalFile(path)),
            existsAsync: static (path, _) => Task.FromResult(File.Exists(path)),
            ct).ConfigureAwait(false);

        if (!shouldProceed)
        {
            return;
        }

        await session.SftpClient
            .DownloadFileAsync(job.Request.SourcePath, destPath, resumeOffset, CreateJobProgressReporter(job), ct)
            .ConfigureAwait(false);
        SetJobCompletedBytes(job, sourceEntry.SizeBytes);
    }

    private async Task ExecuteRemoteToRemoteAsync(TransferJob job, CancellationToken ct)
    {
        RegisteredTransferSession sourceSession = _sessionRegistry.GetRequired(job.Request.SourceSessionId);
        string destSessionId = string.IsNullOrWhiteSpace(job.Request.DestinationSessionId)
            ? job.Request.SourceSessionId
            : job.Request.DestinationSessionId;
        RegisteredTransferSession destSession = _sessionRegistry.GetRequired(destSessionId);

        RemoteFileEntry sourceEntry = await sourceSession.SftpClient
            .TryStatAsync(job.Request.SourcePath, followSymlinks: true, ct)
            .ConfigureAwait(false)
            ?? throw new FileNotFoundException("Remote source file not found.", job.Request.SourcePath);

        SetJobTotalBytes(job, sourceEntry.SizeBytes);
        bool allowResume = job.Request.RemoteMode == RemoteTransferMode.ClientRelay;
        (bool shouldProceed, string destPath, long resumeOffset) = await PrepareDestinationAsync(
            job,
            isRemoteDestination: true,
            sourceSize: sourceEntry.SizeBytes,
            sourceModifiedUtc: sourceEntry.LastModifiedUtc,
            allowResume: allowResume,
            statDestinationAsync: (path, token) => destSession.SftpClient.TryStatAsync(path, followSymlinks: true, token),
            existsAsync: destSession.SftpClient.ExistsAsync,
            ct).ConfigureAwait(false);

        if (!shouldProceed)
        {
            return;
        }

        await ExecuteRemoteTransferModeAsync(job, sourceSession, destSession, destPath, resumeOffset, ct)
            .ConfigureAwait(false);
        SetJobCompletedBytes(job, sourceEntry.SizeBytes);
    }

    private Task ExecuteRemoteTransferModeAsync(
        TransferJob job,
        RegisteredTransferSession sourceSession,
        RegisteredTransferSession destSession,
        string destPath,
        long resumeOffset,
        CancellationToken ct)
    {
        if (job.Request.RemoteMode == RemoteTransferMode.DirectHostToHost)
        {
            return RunDirectHostToHostAsync(
                sourceSession,
                destSession,
                job.Request.SourcePath,
                destPath,
                job.DirectTransferConfirmerOverride ?? _directTransferConfirmer,
                ct);
        }

        return _remoteTransferService.RelayFileAsync(
            sourceSession.SftpClient,
            job.Request.SourcePath,
            destSession.SftpClient,
            destPath,
            resumeOffset,
            CreateJobProgressReporter(job),
            ct);
    }

    private async Task RunDirectHostToHostAsync(
        RegisteredTransferSession sourceSession,
        RegisteredTransferSession destSession,
        string sourcePath,
        string destPath,
        Func<DirectTransferSecurityWarning, Task<bool>>? directTransferConfirmer,
        CancellationToken ct)
    {
        if (sourceSession.SshTransport is null || destSession.Endpoint is null)
        {
            throw new InvalidOperationException(
                "Direct host-to-host transfer requires registered source SSH transport and destination host endpoint.");
        }

        string sourceHost = sourceSession.Endpoint?.Host ?? sourceSession.SessionId;
        await _remoteTransferService.DirectTransferAsync(
            sourceSession.SshTransport,
            sourceHost,
            sourcePath,
            destSession.Endpoint,
            destPath,
            directTransferConfirmer,
            timeout: null,
            ct).ConfigureAwait(false);
    }

    private async Task<(bool ShouldProceed, string ResolvedPath, long ResumeOffset)> PrepareDestinationAsync(
        TransferJob job,
        bool isRemoteDestination,
        long sourceSize,
        DateTimeOffset sourceModifiedUtc,
        bool allowResume,
        Func<string, CancellationToken, Task<RemoteFileEntry?>> statDestinationAsync,
        Func<string, CancellationToken, Task<bool>> existsAsync,
        CancellationToken ct)
    {
        string destPath = job.ResolvedDestinationPath;
        if (!job.ConflictResolved)
        {
            RemoteFileEntry? existing = await statDestinationAsync(destPath, ct).ConfigureAwait(false);
            (bool shouldProceed, string resolvedPath) = await ResolveConflictAsync(
                job, destPath, isRemoteDestination, sourceSize, sourceModifiedUtc, existing, existsAsync, ct)
                .ConfigureAwait(false);

            if (!shouldProceed)
            {
                return (false, destPath, 0);
            }

            SetResolvedDestination(job, resolvedPath);
            ResetJobProgressForAttempt(job, 0);
            return (true, resolvedPath, 0);
        }

        if (!allowResume)
        {
            ResetJobProgressForAttempt(job, 0);
            return (true, destPath, 0);
        }

        RemoteFileEntry? partial = await statDestinationAsync(destPath, ct).ConfigureAwait(false);
        long resumeOffset = partial is { IsDirectory: false } && partial.SizeBytes > 0 && partial.SizeBytes <= sourceSize
            ? partial.SizeBytes
            : 0;
        ResetJobProgressForAttempt(job, resumeOffset);
        return (true, destPath, resumeOffset);
    }
}
