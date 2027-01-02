using System.Diagnostics;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Pool;
using OmniXterm.Protocols.Ssh.Transport;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;
using ContractISftpClient = OmniXterm.Contracts.Protocols.ISftpClient;

namespace OmniXterm.Protocols.Ssh.Sftp;

internal sealed partial class MultiplexedSftpClient : ContractISftpClient
{
    private const int TransferBufferBytes = 65_536;

    private readonly IMultiplexedSftpBackend _sftpClient;
    private readonly IAsyncDisposable _lease;
    private readonly Func<bool> _isLeaseConnected;
    private int _disposed;

    public MultiplexedSftpClient(SftpClient sftpClient, SshSessionLease lease)
        : this(new SshNetSftpBackend(sftpClient), lease, () => lease.IsConnected)
    {
    }

    internal MultiplexedSftpClient(
        IMultiplexedSftpBackend sftpClient,
        IAsyncDisposable lease,
        Func<bool> isLeaseConnected)
    {
        ArgumentNullException.ThrowIfNull(sftpClient);
        ArgumentNullException.ThrowIfNull(lease);
        ArgumentNullException.ThrowIfNull(isLeaseConnected);
        _sftpClient = sftpClient;
        _sftpClient.BufferSize = TransferBufferBytes;
        _lease = lease;
        _isLeaseConnected = isLeaseConnected;
    }

    public bool IsConnected => Volatile.Read(ref _disposed) == 0 && _sftpClient.IsConnected && _isLeaseConnected();

    public Task<string> GetWorkingDirectoryAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_sftpClient.WorkingDirectory);
    }

    public async Task<IReadOnlyList<RemoteFileEntry>> ListDirectoryAsync(
        string remotePath,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        string normalized = RemotePathHelper.NormalizeRemotePath(remotePath);

        var entries = new List<RemoteFileEntry>();
        await foreach (ISftpFile file in _sftpClient.ListDirectoryAsync(normalized, ct).ConfigureAwait(false))
        {
            if (file.Name is "." or "..")
            {
                continue;
            }

            string? symlinkTarget = file.IsSymbolicLink
                ? await TryResolveSymlinkTargetAsync(file.FullName, ct).ConfigureAwait(false)
                : null;

            entries.Add(MapEntry(file, symlinkTarget));
        }

        return entries;
    }

    public Task CreateDirectoryAsync(string remotePath, CancellationToken ct = default) =>
        CreateDirectoryAsync(remotePath, recursive: false, ct);

    public async Task CreateDirectoryAsync(string remotePath, bool recursive, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        string normalized = RemotePathHelper.NormalizeRemotePath(remotePath);

        if (!recursive)
        {
            await _sftpClient.CreateDirectoryAsync(normalized, ct).ConfigureAwait(false);
            return;
        }

        if (normalized is "/" or ".")
        {
            return;
        }

        bool isAbsolute = normalized.StartsWith('/');
        string[] segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string current = string.Empty;

        foreach (string segment in segments)
        {
            ct.ThrowIfCancellationRequested();
            current = string.IsNullOrEmpty(current)
                ? (isAbsolute ? "/" + segment : segment)
                : current + "/" + segment;

            if (!await _sftpClient.ExistsAsync(current, ct).ConfigureAwait(false))
            {
                await _sftpClient.CreateDirectoryAsync(current, ct).ConfigureAwait(false);
            }
        }
    }

    public Task RenameAsync(string oldPath, string newPath, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        string normalizedOld = RemotePathHelper.NormalizeRemotePath(oldPath);
        string normalizedNew = RemotePathHelper.NormalizeRemotePath(newPath);
        return _sftpClient.RenameFileAsync(normalizedOld, normalizedNew, ct);
    }

    public Task DeleteAsync(string remotePath, bool recursive, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        return SftpRecursiveOperations.DeleteAsync(
            ResolveAbsolutePath(remotePath),
            recursive,
            LStatNodeAsync,
            ListChildNodesAsync,
            (path, token) => _sftpClient.RemoveFileAsync(path, token),
            (path, token) => _sftpClient.RemoveDirectoryAsync(path, token),
            ct);
    }

    public Task ChangePermissionsAsync(
        string remotePath,
        uint octalMode,
        bool recursive,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        short decimalOctalMode = ConvertUnixMaskToDecimalOctal(octalMode);
        return SftpRecursiveOperations.ChangePermissionsAsync(
            ResolveAbsolutePath(remotePath),
            recursive,
            LStatNodeAsync,
            ListChildNodesAsync,
            (path, token) => Task.Run(() => _sftpClient.ChangePermissions(path, decimalOctalMode), token),
            ct);
    }

    public Task ChangeOwnerAsync(
        string remotePath,
        int? userId,
        int? groupId,
        bool recursive = false,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        if (userId is null && groupId is null)
        {
            throw new ArgumentException("At least one of userId or groupId must be provided.");
        }

        return SftpRecursiveOperations.ChangeOwnerAsync(
            ResolveAbsolutePath(remotePath),
            recursive,
            LStatNodeAsync,
            ListChildNodesAsync,
            (path, token) => ApplyOwnerAttributesAsync(path, userId, groupId, token),
            ct);
    }

    public async Task<RemoteFileEntry?> TryStatAsync(
        string remotePath,
        bool followSymlinks = true,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        string normalized = ResolveAbsolutePath(remotePath);

        try
        {
            SftpFileAttributes attrs = followSymlinks
                ? await _sftpClient.StatAsync(normalized, ct).ConfigureAwait(false)
                : await _sftpClient.LStatAsync(normalized, ct).ConfigureAwait(false);

            string? target = attrs.IsSymbolicLink
                ? await TryResolveSymlinkTargetAsync(normalized, ct).ConfigureAwait(false)
                : null;

            return MapAttributesEntry(normalized, attrs, target);
        }
        catch (SftpPathNotFoundException)
        {
            return null;
        }
    }

    public Task<bool> ExistsAsync(string remotePath, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        string normalized = RemotePathHelper.NormalizeRemotePath(remotePath);
        return _sftpClient.ExistsAsync(normalized, ct);
    }

    public Task<string?> ReadLinkAsync(string remotePath, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        string normalized = RemotePathHelper.NormalizeRemotePath(remotePath);
        return TryResolveSymlinkTargetAsync(normalized, ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _sftpClient.Dispose();
        }
        finally
        {
            await _lease.DisposeAsync().ConfigureAwait(false);
        }
    }

    internal static short ConvertUnixMaskToDecimalOctal(uint unixMode)
    {
        uint masked = unixMode & 0x0FFF;
        int special = (int)((masked >> 9) & 0x7);
        int owner = (int)((masked >> 6) & 0x7);
        int group = (int)((masked >> 3) & 0x7);
        int others = (int)(masked & 0x7);
        return (short)((special * 1000) + (owner * 100) + (group * 10) + others);
    }

    private async Task<SftpNodeInfo> LStatNodeAsync(string path, CancellationToken ct)
    {
        SftpFileAttributes attrs = await _sftpClient.LStatAsync(path, ct).ConfigureAwait(false);
        return new SftpNodeInfo(attrs.IsDirectory, attrs.IsSymbolicLink);
    }

    private async Task<IReadOnlyList<SftpChildEntry>> ListChildNodesAsync(string directoryPath, CancellationToken ct)
    {
        var children = new List<SftpChildEntry>();
        await foreach (ISftpFile child in _sftpClient.ListDirectoryAsync(directoryPath, ct).ConfigureAwait(false))
        {
            if (child.Name is "." or "..")
            {
                continue;
            }

            children.Add(new SftpChildEntry(child.Name, child.IsDirectory, child.IsSymbolicLink));
        }

        return children;
    }

    private async Task ApplyOwnerAttributesAsync(string path, int? userId, int? groupId, CancellationToken ct)
    {
        SftpFileAttributes attrs = await _sftpClient.LStatAsync(path, ct).ConfigureAwait(false);
        if (attrs.IsSymbolicLink)
        {
            return;
        }

        if (userId.HasValue)
        {
            attrs.UserId = userId.Value;
        }

        if (groupId.HasValue)
        {
            attrs.GroupId = groupId.Value;
        }

        await _sftpClient.SetAttributesAsync(path, attrs, ct).ConfigureAwait(false);
    }

    private async Task<string?> TryResolveSymlinkTargetAsync(string fullPath, CancellationToken ct)
    {
        try
        {
            return await _sftpClient.GetCanonicalPathAsync(fullPath, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SshException or IOException)
        {
            Debug.WriteLine($"Symlink target resolution failed for '{fullPath}': {ex.Message}");
            return null;
        }
    }

    private string ResolveAbsolutePath(string remotePath)
    {
        string normalized = RemotePathHelper.NormalizeRemotePath(remotePath);
        if (normalized.StartsWith('/'))
        {
            return normalized;
        }

        string cwd = _sftpClient.WorkingDirectory;
        return string.IsNullOrWhiteSpace(cwd)
            ? normalized
            : RemotePathHelper.CombineRemotePath(cwd, normalized);
    }

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
}
