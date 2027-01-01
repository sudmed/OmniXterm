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

public sealed record RemoteFileEntry(
    string Name,
    string FullPath,
    bool IsDirectory,
    bool IsSymlink,
    string? SymlinkTarget,
    long SizeBytes,
    DateTimeOffset LastModifiedUtc,
    uint UnixPermissions,
    string Owner,
    string Group);

public sealed record TransferProgress(
    string TransferId,
    string SourcePath,
    string DestinationPath,
    TransferDirection Direction,
    TransferState State,
    long BytesTransferred,
    long TotalBytes,
    double BytesPerSecond,
    string? ErrorMessage);

public interface ISftpClient : IAsyncDisposable
{
    bool IsConnected { get; }

    Task<string> GetWorkingDirectoryAsync(CancellationToken ct = default);

    Task<IReadOnlyList<RemoteFileEntry>> ListDirectoryAsync(string remotePath, CancellationToken ct = default);

    Task CreateDirectoryAsync(string remotePath, CancellationToken ct = default);

    Task RenameAsync(string oldPath, string newPath, CancellationToken ct = default);

    Task DeleteAsync(string remotePath, bool recursive, CancellationToken ct = default);

    Task ChangePermissionsAsync(string remotePath, uint octalMode, bool recursive, CancellationToken ct = default);

    Task UploadFileAsync(
        string localPath,
        string remotePath,
        long resumeOffset,
        IProgress<long>? progress,
        CancellationToken ct = default);

    Task DownloadFileAsync(
        string remotePath,
        string localPath,
        long resumeOffset,
        IProgress<long>? progress,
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

    void Pause(string transferId);

    void Resume(string transferId);

    void Cancel(string transferId);

    IReadOnlyList<TransferProgress> GetSnapshot();

    event Action<TransferProgress>? ProgressChanged;
}
