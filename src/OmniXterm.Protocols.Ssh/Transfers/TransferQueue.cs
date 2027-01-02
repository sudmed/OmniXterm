using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using OmniXterm.Contracts.Protocols;

namespace OmniXterm.Protocols.Ssh.Transfers;

public sealed partial class TransferQueue : ITransferQueue, IAsyncDisposable
{
    public const int DefaultMaxConcurrentTransfers = 2;

    private readonly TransferSessionRegistry _sessionRegistry;
    private readonly IRemoteToRemoteTransferService _remoteTransferService;
    private readonly Func<TransferConflictContext, CancellationToken, Task<TransferConflictPolicy>>? _conflictResolver;
    private readonly Func<DirectTransferSecurityWarning, Task<bool>>? _directTransferConfirmer;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _progressNotifyInterval;

    private readonly ConcurrentDictionary<string, TransferJob> _jobs = new(StringComparer.Ordinal);
    private readonly Channel<string> _dispatchChannel = Channel.CreateUnbounded<string>(
        new UnboundedChannelOptions { SingleReader = false, SingleWriter = false });
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly Task[] _workers;
    private int _disposed;

    public TransferQueue(
        TransferSessionRegistry sessionRegistry,
        IRemoteToRemoteTransferService? remoteTransferService = null,
        int maxConcurrentTransfers = DefaultMaxConcurrentTransfers,
        Func<TransferConflictContext, CancellationToken, Task<TransferConflictPolicy>>? conflictResolver = null,
        Func<DirectTransferSecurityWarning, Task<bool>>? directTransferConfirmer = null,
        TimeProvider? timeProvider = null,
        TimeSpan? progressNotifyInterval = null)
    {
        ArgumentNullException.ThrowIfNull(sessionRegistry);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxConcurrentTransfers, 1);

        _sessionRegistry = sessionRegistry;
        _remoteTransferService = remoteTransferService ?? new RemoteToRemoteTransferService();
        MaxConcurrentTransfers = maxConcurrentTransfers;
        _conflictResolver = conflictResolver;
        _directTransferConfirmer = directTransferConfirmer;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _progressNotifyInterval = progressNotifyInterval ?? TimeSpan.FromMilliseconds(100);

        _workers = new Task[maxConcurrentTransfers];
        for (int i = 0; i < maxConcurrentTransfers; i++)
        {
            _workers[i] = Task.Run(() => WorkerLoopAsync(_shutdownCts.Token));
        }
    }

    public int MaxConcurrentTransfers { get; }

    public event Action<TransferProgress>? ProgressChanged;

    public string Enqueue(
        string sessionId,
        TransferDirection direction,
        string sourcePath,
        string destinationPath,
        TransferConflictPolicy policy)
    {
        var request = new TransferRequest(
            SourceSessionId: sessionId,
            Direction: direction,
            SourcePath: sourcePath,
            DestinationPath: destinationPath,
            ConflictPolicy: policy);
        return Enqueue(request);
    }

    public string Enqueue(TransferRequest request) => Enqueue(request, directTransferConfirmerOverride: null);

    public string Enqueue(
        TransferRequest request,
        Func<DirectTransferSecurityWarning, Task<bool>>? directTransferConfirmerOverride)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.SourceSessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.SourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.DestinationPath);

        string id = $"xfer-{Guid.NewGuid():N}";
        var job = new TransferJob(id, request, _timeProvider, directTransferConfirmerOverride);
        _jobs[id] = job;

        EmitProgress(job.GetSnapshot());
        _dispatchChannel.Writer.TryWrite(id);
        return id;
    }

    public void Pause(string transferId)
    {
        if (!_jobs.TryGetValue(transferId, out TransferJob? job))
        {
            return;
        }

        CancellationTokenSource? ctsToCancel = null;
        TransferProgress? snapshotToEmit = null;

        lock (job.Sync)
        {
            if (job.IsTerminalUnlocked() || job.State == TransferState.Paused)
            {
                return;
            }

            job.PauseRequested = true;
            job.ResumeAfterPause = false;

            if (job.State == TransferState.Queued)
            {
                job.State = TransferState.Paused;
                job.BytesPerSecond = 0;
                job.EstimatedRemaining = null;
                snapshotToEmit = job.ToSnapshotUnlocked();
            }
            else if (job.State == TransferState.Running)
            {
                ctsToCancel = job.AttemptCts;
            }
        }

        CancelSafely(ctsToCancel);
        if (snapshotToEmit is not null)
        {
            EmitProgress(snapshotToEmit);
        }
    }

    public void Resume(string transferId)
    {
        if (Volatile.Read(ref _disposed) != 0 || !_jobs.TryGetValue(transferId, out TransferJob? job))
        {
            return;
        }

        TransferProgress? snapshotToEmit = null;
        bool shouldEnqueue = false;

        lock (job.Sync)
        {
            if (job.State == TransferState.Paused)
            {
                job.PauseRequested = false;
                job.ResumeAfterPause = false;
                job.ErrorMessage = null;
                job.State = TransferState.Queued;
                snapshotToEmit = job.ToSnapshotUnlocked();
                shouldEnqueue = true;
            }
            else if (job.State == TransferState.Running && job.PauseRequested)
            {
                job.PauseRequested = false;
                job.ResumeAfterPause = true;
            }
        }

        if (snapshotToEmit is not null)
        {
            EmitProgress(snapshotToEmit);
        }

        if (shouldEnqueue)
        {
            _dispatchChannel.Writer.TryWrite(transferId);
        }
    }

    public void Cancel(string transferId)
    {
        if (!_jobs.TryGetValue(transferId, out TransferJob? job))
        {
            return;
        }

        CancellationTokenSource? ctsToCancel = null;
        TransferProgress? snapshotToEmit = null;
        TaskCompletionSource<TransferProgress>? tcsToComplete = null;

        lock (job.Sync)
        {
            if (job.IsTerminalUnlocked())
            {
                return;
            }

            job.CancelRequested = true;
            job.PauseRequested = false;
            job.ResumeAfterPause = false;

            if (job.State is TransferState.Queued or TransferState.Paused)
            {
                job.State = TransferState.Canceled;
                job.BytesPerSecond = 0;
                job.EstimatedRemaining = null;
                snapshotToEmit = job.ToSnapshotUnlocked();
                tcsToComplete = job.TerminalTcs;
            }
            else if (job.State == TransferState.Running)
            {
                ctsToCancel = job.AttemptCts;
            }
        }

        CancelSafely(ctsToCancel);
        if (snapshotToEmit is not null)
        {
            tcsToComplete?.TrySetResult(snapshotToEmit);
            EmitProgress(snapshotToEmit);
        }
    }

    public bool Retry(string transferId)
    {
        if (Volatile.Read(ref _disposed) != 0 || !_jobs.TryGetValue(transferId, out TransferJob? job))
        {
            return false;
        }

        TransferProgress snapshot;
        lock (job.Sync)
        {
            if (job.State is not (TransferState.Failed or TransferState.Canceled))
            {
                return false;
            }

            job.CancelRequested = false;
            job.PauseRequested = false;
            job.ResumeAfterPause = false;
            job.ErrorMessage = null;
            job.BytesTransferred = 0;
            job.BytesPerSecond = 0;
            job.EstimatedRemaining = null;
            job.State = TransferState.Queued;
            job.ResetTerminalTcsUnlocked();
            snapshot = job.ToSnapshotUnlocked();
        }

        EmitProgress(snapshot);
        _dispatchChannel.Writer.TryWrite(transferId);
        return true;
    }

    public int ClearCompleted()
    {
        int removed = 0;
        foreach (KeyValuePair<string, TransferJob> pair in _jobs)
        {
            bool isTerminal;
            lock (pair.Value.Sync)
            {
                isTerminal = pair.Value.IsTerminalUnlocked();
            }

            if (isTerminal && _jobs.TryRemove(pair.Key, out _))
            {
                removed++;
            }
        }

        return removed;
    }

    public IReadOnlyList<TransferProgress> GetSnapshot()
    {
        var list = new List<TransferProgress>(_jobs.Count);
        foreach (TransferJob job in _jobs.Values)
        {
            list.Add(job.GetSnapshot());
        }

        return list;
    }

    public TransferProgress? GetTransfer(string transferId) =>
        _jobs.TryGetValue(transferId, out TransferJob? job) ? job.GetSnapshot() : null;

    public Task<TransferProgress> WaitForCompletionAsync(string transferId, CancellationToken ct = default)
    {
        if (!_jobs.TryGetValue(transferId, out TransferJob? job))
        {
            throw new KeyNotFoundException($"Transfer '{transferId}' was not found.");
        }

        Task<TransferProgress> task;
        lock (job.Sync)
        {
            task = job.TerminalTcs.Task;
        }

        return task.WaitAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _dispatchChannel.Writer.TryComplete();
        await _shutdownCts.CancelAsync().ConfigureAwait(false);

        foreach (TransferJob job in _jobs.Values)
        {
            Cancel(job.TransferId);
        }

        try
        {
            await Task.WhenAll(_workers).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Debug.WriteLine("TransferQueue worker tasks cancelled during disposal.");
        }

        _shutdownCts.Dispose();
    }
}
