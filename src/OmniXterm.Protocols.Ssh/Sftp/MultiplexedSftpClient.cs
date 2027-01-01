using System.Globalization;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Pool;
using Renci.SshNet;
using Renci.SshNet.Sftp;
using ContractISftpClient = OmniXterm.Contracts.Protocols.ISftpClient;

namespace OmniXterm.Protocols.Ssh.Sftp;

internal sealed class MultiplexedSftpClient : ContractISftpClient
{
    private const int TransferBufferBytes = 65_536;

    private readonly SftpClient _sftpClient;
    private readonly SshSessionLease _lease;
    private int _disposed;

    public MultiplexedSftpClient(SftpClient sftpClient, SshSessionLease lease)
    {
        ArgumentNullException.ThrowIfNull(sftpClient);
        ArgumentNullException.ThrowIfNull(lease);
        _sftpClient = sftpClient;
        _lease = lease;
    }

    public bool IsConnected => Volatile.Read(ref _disposed) == 0 && _sftpClient.IsConnected && _lease.IsConnected;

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
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);

        var entries = new List<RemoteFileEntry>();
        await foreach (ISftpFile file in _sftpClient.ListDirectoryAsync(remotePath, ct).ConfigureAwait(false))
        {
            if (file.Name is "." or "..")
            {
                continue;
            }

            entries.Add(MapEntry(file));
        }

        return entries;
    }

    public Task CreateDirectoryAsync(string remotePath, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);
        return _sftpClient.CreateDirectoryAsync(remotePath, ct);
    }

    public Task RenameAsync(string oldPath, string newPath, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(oldPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(newPath);
        return _sftpClient.RenameFileAsync(oldPath, newPath, ct);
    }

    public async Task DeleteAsync(string remotePath, bool recursive, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);

        SftpFileAttributes attrs = await _sftpClient.GetAttributesAsync(remotePath, ct).ConfigureAwait(false);
        if (!attrs.IsDirectory || attrs.IsSymbolicLink)
        {
            await _sftpClient.DeleteFileAsync(remotePath, ct).ConfigureAwait(false);
            return;
        }

        if (recursive)
        {
            await foreach (ISftpFile child in _sftpClient.ListDirectoryAsync(remotePath, ct).ConfigureAwait(false))
            {
                if (child.Name is "." or "..")
                {
                    continue;
                }

                await DeleteAsync(child.FullName, recursive: true, ct).ConfigureAwait(false);
            }
        }

        await _sftpClient.DeleteDirectoryAsync(remotePath, ct).ConfigureAwait(false);
    }

    public async Task ChangePermissionsAsync(
        string remotePath,
        uint octalMode,
        bool recursive,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);

        short decimalOctalMode = ConvertUnixMaskToDecimalOctal(octalMode);
        await Task.Run(() => _sftpClient.ChangePermissions(remotePath, decimalOctalMode), ct)
            .ConfigureAwait(false);

        if (!recursive)
        {
            return;
        }

        SftpFileAttributes attrs = await _sftpClient.GetAttributesAsync(remotePath, ct).ConfigureAwait(false);
        if (!attrs.IsDirectory || attrs.IsSymbolicLink)
        {
            return;
        }

        await foreach (ISftpFile child in _sftpClient.ListDirectoryAsync(remotePath, ct).ConfigureAwait(false))
        {
            if (child.Name is "." or "..")
            {
                continue;
            }

            await ChangePermissionsAsync(child.FullName, octalMode, recursive: true, ct).ConfigureAwait(false);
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

    public async Task UploadFileAsync(
        string localPath,
        string remotePath,
        long resumeOffset,
        IProgress<long>? progress,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);
        ArgumentOutOfRangeException.ThrowIfNegative(resumeOffset);

        await using var localStream = new FileStream(
            localPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            TransferBufferBytes,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        if (resumeOffset > 0)
        {
            localStream.Seek(resumeOffset, SeekOrigin.Begin);
        }

        FileMode remoteMode = resumeOffset > 0 ? FileMode.OpenOrCreate : FileMode.Create;
        await using SftpFileStream remoteStream = await _sftpClient
            .OpenAsync(remotePath, remoteMode, FileAccess.Write, ct)
            .ConfigureAwait(false);

        if (resumeOffset > 0)
        {
            remoteStream.Seek(resumeOffset, SeekOrigin.Begin);
        }

        await CopyWithProgressAsync(localStream, remoteStream, resumeOffset, progress, ct).ConfigureAwait(false);
    }

    public async Task DownloadFileAsync(
        string remotePath,
        string localPath,
        long resumeOffset,
        IProgress<long>? progress,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
        ArgumentOutOfRangeException.ThrowIfNegative(resumeOffset);

        string? directory = Path.GetDirectoryName(Path.GetFullPath(localPath));
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await using SftpFileStream remoteStream = await _sftpClient
            .OpenAsync(remotePath, FileMode.Open, FileAccess.Read, ct)
            .ConfigureAwait(false);

        if (resumeOffset > 0)
        {
            remoteStream.Seek(resumeOffset, SeekOrigin.Begin);
        }

        FileMode localMode = resumeOffset > 0 ? FileMode.OpenOrCreate : FileMode.Create;
        await using var localStream = new FileStream(
            localPath,
            localMode,
            FileAccess.Write,
            FileShare.None,
            TransferBufferBytes,
            FileOptions.Asynchronous);

        if (resumeOffset > 0)
        {
            localStream.Seek(resumeOffset, SeekOrigin.Begin);
        }

        await CopyWithProgressAsync(remoteStream, localStream, resumeOffset, progress, ct).ConfigureAwait(false);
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

    internal static async Task CopyWithProgressAsync(
        Stream source,
        Stream destination,
        long initialOffset,
        IProgress<long>? progress,
        CancellationToken ct)
    {
        byte[] buffer = new byte[TransferBufferBytes];
        long transferred = initialOffset;
        int read;
        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await destination.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            transferred += read;
            progress?.Report(transferred);
        }

        await destination.FlushAsync(ct).ConfigureAwait(false);
    }

    private static RemoteFileEntry MapEntry(ISftpFile file)
    {
        uint perms = ComputeUnixPermissions(file.Attributes);
        return new RemoteFileEntry(
            Name: file.Name,
            FullPath: file.FullName,
            IsDirectory: file.IsDirectory,
            IsSymlink: file.IsSymbolicLink,
            SymlinkTarget: null,
            SizeBytes: file.Length,
            LastModifiedUtc: new DateTimeOffset(DateTime.SpecifyKind(file.LastWriteTimeUtc, DateTimeKind.Utc)),
            UnixPermissions: perms,
            Owner: file.UserId.ToString(CultureInfo.InvariantCulture),
            Group: file.GroupId.ToString(CultureInfo.InvariantCulture));
    }

    private static uint ComputeUnixPermissions(SftpFileAttributes a)
    {
        uint mode = 0;
        if (a.IsUIDBitSet) { mode |= 0x0800; }
        if (a.IsGroupIDBitSet) { mode |= 0x0400; }
        if (a.IsStickyBitSet) { mode |= 0x0200; }
        if (a.OwnerCanRead) { mode |= 0x0100; }
        if (a.OwnerCanWrite) { mode |= 0x0080; }
        if (a.OwnerCanExecute) { mode |= 0x0040; }
        if (a.GroupCanRead) { mode |= 0x0020; }
        if (a.GroupCanWrite) { mode |= 0x0010; }
        if (a.GroupCanExecute) { mode |= 0x0008; }
        if (a.OthersCanRead) { mode |= 0x0004; }
        if (a.OthersCanWrite) { mode |= 0x0002; }
        if (a.OthersCanExecute) { mode |= 0x0001; }
        return mode;
    }

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
}
