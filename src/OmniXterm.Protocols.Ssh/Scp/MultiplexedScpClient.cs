using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Pool;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace OmniXterm.Protocols.Ssh.Scp;

internal sealed class MultiplexedScpClient : IScpClient
{
    private readonly IMultiplexedScpBackend _scpClient;
    private readonly IAsyncDisposable _lease;
    private readonly Func<bool> _isLeaseConnected;
    private int _disposed;

    public MultiplexedScpClient(ScpClient scpClient, SshSessionLease lease)
        : this(new SshNetScpBackend(scpClient), lease, () => lease.IsConnected)
    {
    }

    internal MultiplexedScpClient(
        IMultiplexedScpBackend scpClient,
        IAsyncDisposable lease,
        Func<bool> isLeaseConnected)
    {
        ArgumentNullException.ThrowIfNull(scpClient);
        ArgumentNullException.ThrowIfNull(lease);
        ArgumentNullException.ThrowIfNull(isLeaseConnected);

        scpClient.RemotePathTransformation = ScpPathSanitizer.RequiredTransformation;
        _scpClient = scpClient;
        _lease = lease;
        _isLeaseConnected = isLeaseConnected;
    }

    public bool IsConnected =>
        Volatile.Read(ref _disposed) == 0 && _scpClient.IsConnected && _isLeaseConnected();

    internal IRemotePathTransformation ActiveTransformation => _scpClient.RemotePathTransformation;

    public Task UploadFileAsync(
        string localPath,
        string remotePath,
        IProgress<long>? progress = null,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
        string safeRemotePath = ScpPathSanitizer.ValidateRawRemotePath(remotePath);
        EnsureShellQuoteEnforced();

        var fileInfo = new FileInfo(localPath);
        if (!fileInfo.Exists)
        {
            throw new FileNotFoundException("Local file to upload was not found.", localPath);
        }

        return ExecuteUploadWithProgressAsync(
            () => _scpClient.Upload(fileInfo, safeRemotePath),
            progress,
            ct);
    }

    public Task DownloadFileAsync(
        string remotePath,
        string localPath,
        IProgress<long>? progress = null,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        string safeRemotePath = ScpPathSanitizer.ValidateRawRemotePath(remotePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
        EnsureShellQuoteEnforced();

        string fullLocal = Path.GetFullPath(localPath);
        string? directory = Path.GetDirectoryName(fullLocal);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var fileInfo = new FileInfo(fullLocal);
        return ExecuteDownloadWithProgressAsync(
            () => _scpClient.Download(safeRemotePath, fileInfo),
            progress,
            ct);
    }

    public Task UploadStreamAsync(
        Stream source,
        string remotePath,
        IProgress<long>? progress = null,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(source);
        string safeRemotePath = ScpPathSanitizer.ValidateRawRemotePath(remotePath);
        EnsureShellQuoteEnforced();

        return ExecuteUploadWithProgressAsync(
            () => _scpClient.Upload(source, safeRemotePath),
            progress,
            ct);
    }

    public Task DownloadStreamAsync(
        string remotePath,
        Stream destination,
        IProgress<long>? progress = null,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        string safeRemotePath = ScpPathSanitizer.ValidateRawRemotePath(remotePath);
        ArgumentNullException.ThrowIfNull(destination);
        EnsureShellQuoteEnforced();

        return ExecuteDownloadWithProgressAsync(
            () => _scpClient.Download(safeRemotePath, destination),
            progress,
            ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _scpClient.Dispose();
        }
        finally
        {
            await _lease.DisposeAsync().ConfigureAwait(false);
        }
    }

    private Task ExecuteUploadWithProgressAsync(Action action, IProgress<long>? progress, CancellationToken ct)
    {
        return Task.Run(
            () =>
            {
                ct.ThrowIfCancellationRequested();
                EventHandler<ScpUploadEventArgs>? handler = progress is null
                    ? null
                    : (_, args) => progress.Report(args.Uploaded);

                if (handler is not null)
                {
                    _scpClient.Uploading += handler;
                }

                try
                {
                    action();
                }
                finally
                {
                    if (handler is not null)
                    {
                        _scpClient.Uploading -= handler;
                    }
                }
            },
            ct);
    }

    private Task ExecuteDownloadWithProgressAsync(Action action, IProgress<long>? progress, CancellationToken ct)
    {
        return Task.Run(
            () =>
            {
                ct.ThrowIfCancellationRequested();
                EventHandler<ScpDownloadEventArgs>? handler = progress is null
                    ? null
                    : (_, args) => progress.Report(args.Downloaded);

                if (handler is not null)
                {
                    _scpClient.Downloading += handler;
                }

                try
                {
                    action();
                }
                finally
                {
                    if (handler is not null)
                    {
                        _scpClient.Downloading -= handler;
                    }
                }
            },
            ct);
    }

    private void EnsureShellQuoteEnforced()
    {
        if (!ReferenceEquals(_scpClient.RemotePathTransformation, ScpPathSanitizer.RequiredTransformation))
        {
            _scpClient.RemotePathTransformation = ScpPathSanitizer.RequiredTransformation;
        }
    }

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
}
