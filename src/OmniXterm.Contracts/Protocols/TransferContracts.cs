namespace OmniXterm.Contracts.Protocols;

public enum TransferConflictPolicy
{
    Ask = 0,
    Overwrite = 1,
    Skip = 2,
    Rename = 3,
    OverwriteIfNewer = 4,
}

public enum TransferDirection
{
    Upload = 0,
    Download = 1,
    RemoteToRemote = 2,
}

public enum TransferState
{
    Queued = 0,
    Running = 1,
    Paused = 2,
    Completed = 3,
    Failed = 4,
    Canceled = 5,
}

public enum RemoteTransferMode
{
    ClientRelay = 0,
    DirectHostToHost = 1,
}

public sealed record TransferProgress(
    string TransferId,
    string SourcePath,
    string DestinationPath,
    TransferDirection Direction,
    TransferState State,
    long BytesTransferred,
    long TotalBytes,
    double BytesPerSecond,
    string? ErrorMessage,
    TimeSpan? EstimatedRemaining = null);

public sealed record TransferRequest(
    string SourceSessionId,
    TransferDirection Direction,
    string SourcePath,
    string DestinationPath,
    TransferConflictPolicy ConflictPolicy = TransferConflictPolicy.Ask,
    string? DestinationSessionId = null,
    RemoteTransferMode RemoteMode = RemoteTransferMode.ClientRelay,
    bool IsDirectory = false);

public sealed record TransferConflictContext(
    string TransferId,
    TransferDirection Direction,
    string SourcePath,
    string DestinationPath,
    long SourceSizeBytes,
    DateTimeOffset SourceLastModifiedUtc,
    long DestinationSizeBytes,
    DateTimeOffset DestinationLastModifiedUtc);

public sealed record RemoteHostEndpoint(
    string Host,
    int Port,
    string Username);

public sealed record DirectTransferSecurityWarning(
    string SourceHost,
    string DestinationHost,
    string SourcePath,
    string DestinationPath,
    string WarningMessage);

public interface IRemoteToRemoteTransferService
{
    Task RelayFileAsync(
        ISftpClient sourceClient,
        string sourcePath,
        ISftpClient destinationClient,
        string destinationPath,
        long resumeOffset = 0,
        IProgress<long>? progress = null,
        CancellationToken ct = default);

    Task DirectTransferAsync(
        ISshTransport sourceTransport,
        string sourceHost,
        string sourcePath,
        RemoteHostEndpoint destinationEndpoint,
        string destinationPath,
        Func<DirectTransferSecurityWarning, Task<bool>>? confirmDirectTransferAsync,
        TimeSpan? timeout = null,
        CancellationToken ct = default);
}

public interface ITransferQueue
{
    string Enqueue(
        string sessionId,
        TransferDirection direction,
        string sourcePath,
        string destinationPath,
        TransferConflictPolicy policy);

    string Enqueue(TransferRequest request);

    void Pause(string transferId);

    void Resume(string transferId);

    void Cancel(string transferId);

    bool Retry(string transferId);

    int ClearCompleted();

    IReadOnlyList<TransferProgress> GetSnapshot();

    TransferProgress? GetTransfer(string transferId);

    event Action<TransferProgress>? ProgressChanged;
}
