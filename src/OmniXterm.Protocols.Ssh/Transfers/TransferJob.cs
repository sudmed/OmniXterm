using OmniXterm.Contracts.Protocols;

namespace OmniXterm.Protocols.Ssh.Transfers;

internal sealed class TransferJob
{
    public TransferJob(
        string transferId,
        TransferRequest request,
        TimeProvider timeProvider,
        Func<DirectTransferSecurityWarning, Task<bool>>? directTransferConfirmerOverride = null)
    {
        TransferId = transferId;
        Request = request;
        ResolvedDestinationPath = request.DestinationPath;
        DirectTransferConfirmerOverride = directTransferConfirmerOverride;
        SpeedTracker = new TransferSpeedTracker(timeProvider);
        TerminalTcs = CreateTerminalTcs();
    }

    public object Sync { get; } = new();

    public string TransferId { get; }

    public TransferRequest Request { get; }

    public Func<DirectTransferSecurityWarning, Task<bool>>? DirectTransferConfirmerOverride { get; }

    public string ResolvedDestinationPath { get; set; }

    public bool ConflictResolved { get; set; }

    public TransferState State { get; set; } = TransferState.Queued;

    public long BytesTransferred { get; set; }

    public long TotalBytes { get; set; }

    public double BytesPerSecond { get; set; }

    public TimeSpan? EstimatedRemaining { get; set; }

    public string? ErrorMessage { get; set; }

    public bool PauseRequested { get; set; }

    public bool ResumeAfterPause { get; set; }

    public bool CancelRequested { get; set; }

    public CancellationTokenSource? AttemptCts { get; set; }

    public TaskCompletionSource<TransferProgress> TerminalTcs { get; private set; }

    public TransferSpeedTracker SpeedTracker { get; }

    public long LastProgressEmitTimestamp { get; set; }

    public TransferProgress ToSnapshotUnlocked() =>
        new(
            TransferId: TransferId,
            SourcePath: Request.SourcePath,
            DestinationPath: ResolvedDestinationPath,
            Direction: Request.Direction,
            State: State,
            BytesTransferred: BytesTransferred,
            TotalBytes: TotalBytes,
            BytesPerSecond: BytesPerSecond,
            ErrorMessage: ErrorMessage,
            EstimatedRemaining: EstimatedRemaining);

    public TransferProgress GetSnapshot()
    {
        lock (Sync)
        {
            return ToSnapshotUnlocked();
        }
    }

    public bool IsTerminalUnlocked() =>
        State is TransferState.Completed or TransferState.Failed or TransferState.Canceled;

    public void ResetTerminalTcsUnlocked() =>
        TerminalTcs = CreateTerminalTcs();

    private static TaskCompletionSource<TransferProgress> CreateTerminalTcs() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}
