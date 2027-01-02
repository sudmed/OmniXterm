using System.Buffers;
using System.Globalization;
using OmniXterm.Contracts.Protocols;
using Renci.SshNet.Sftp;

namespace OmniXterm.Protocols.Ssh.Sftp;

internal sealed partial class MultiplexedSftpClient
{
    public async Task<Stream> OpenReadAsync(string remotePath, long offset = 0, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        string normalized = RemotePathHelper.NormalizeRemotePath(remotePath);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);

        SftpFileStream stream = await _sftpClient
            .OpenAsync(normalized, FileMode.Open, FileAccess.Read, ct)
            .ConfigureAwait(false);

        try
        {
            ValidateAndSeekStream(stream, offset, truncateToOffset: false);
            return stream;
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task<Stream> OpenWriteAsync(
        string remotePath,
        long offset = 0,
        bool truncate = true,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        string normalized = RemotePathHelper.NormalizeRemotePath(remotePath);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);

        FileMode mode = offset > 0 || !truncate ? FileMode.OpenOrCreate : FileMode.Create;
        SftpFileStream stream = await _sftpClient
            .OpenAsync(normalized, mode, FileAccess.Write, ct)
            .ConfigureAwait(false);

        try
        {
            ValidateAndSeekStream(stream, offset, truncateToOffset: offset > 0);
            return stream;
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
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
        string normalizedRemote = RemotePathHelper.NormalizeRemotePath(remotePath);
        ArgumentOutOfRangeException.ThrowIfNegative(resumeOffset);

        await using var localStream = new FileStream(
            localPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            TransferBufferBytes,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        ValidateAndSeekStream(localStream, resumeOffset, truncateToOffset: false);

        await using Stream remoteStream = await OpenWriteAsync(
            normalizedRemote,
            resumeOffset,
            truncate: resumeOffset == 0,
            ct).ConfigureAwait(false);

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
        string normalizedRemote = RemotePathHelper.NormalizeRemotePath(remotePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
        ArgumentOutOfRangeException.ThrowIfNegative(resumeOffset);

        string fullLocalPath = Path.GetFullPath(localPath);
        string? directory = Path.GetDirectoryName(fullLocalPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await using Stream remoteStream = await OpenReadAsync(normalizedRemote, resumeOffset, ct)
            .ConfigureAwait(false);

        FileMode localMode = resumeOffset > 0 ? FileMode.OpenOrCreate : FileMode.Create;
        await using var localStream = new FileStream(
            fullLocalPath,
            localMode,
            FileAccess.Write,
            FileShare.None,
            TransferBufferBytes,
            FileOptions.Asynchronous);

        ValidateAndSeekStream(localStream, resumeOffset, truncateToOffset: resumeOffset > 0);
        await CopyWithProgressAsync(remoteStream, localStream, resumeOffset, progress, ct).ConfigureAwait(false);
    }

    public Task UploadDirectoryAsync(
        string localDirectory,
        string remoteDirectory,
        IProgress<long>? progress = null,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        return SftpDirectoryOperations.UploadDirectoryAsync(this, localDirectory, remoteDirectory, progress, ct);
    }

    public Task DownloadDirectoryAsync(
        string remoteDirectory,
        string localDirectory,
        IProgress<long>? progress = null,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        return SftpDirectoryOperations.DownloadDirectoryAsync(this, remoteDirectory, localDirectory, progress, ct);
    }

    public Task<IReadOnlyList<RemoteFileEntry>> SearchAsync(
        string rootRemotePath,
        RemoteFileSearchOptions options,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        return SftpDirectoryOperations.SearchAsync(this, rootRemotePath, options, ct);
    }

    internal static void ValidateAndSeekStream(Stream stream, long offset, bool truncateToOffset)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        if (offset == 0)
        {
            return;
        }

        if (!stream.CanSeek)
        {
            throw new NotSupportedException("Cannot resume transfer on a non-seekable stream.");
        }

        if (!truncateToOffset && offset > stream.Length)
        {
            throw new ArgumentOutOfRangeException(
                nameof(offset),
                offset,
                "Resume offset exceeds stream length.");
        }

        if (truncateToOffset && stream.Length > offset)
        {
            stream.SetLength(offset);
        }

        stream.Seek(offset, SeekOrigin.Begin);
    }

    internal static async Task CopyWithProgressAsync(
        Stream source,
        Stream destination,
        long initialOffset,
        IProgress<long>? progress,
        CancellationToken ct)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(TransferBufferBytes);
        try
        {
            long transferred = initialOffset;
            if (transferred > 0)
            {
                progress?.Report(transferred);
            }

            int read;
            while ((read = await source.ReadAsync(buffer.AsMemory(0, TransferBufferBytes), ct).ConfigureAwait(false)) > 0)
            {
                await destination.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                transferred += read;
                progress?.Report(transferred);
            }

            await destination.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static RemoteFileEntry MapEntry(ISftpFile file, string? symlinkTarget) =>
        new(
            Name: file.Name,
            FullPath: file.FullName,
            IsDirectory: file.IsDirectory,
            IsSymlink: file.IsSymbolicLink,
            SymlinkTarget: symlinkTarget,
            SizeBytes: file.Length,
            LastModifiedUtc: new DateTimeOffset(DateTime.SpecifyKind(file.LastWriteTimeUtc, DateTimeKind.Utc)),
            UnixPermissions: ComputeUnixPermissions(file.Attributes),
            Owner: file.UserId.ToString(CultureInfo.InvariantCulture),
            Group: file.GroupId.ToString(CultureInfo.InvariantCulture));

    private static RemoteFileEntry MapAttributesEntry(
        string normalizedPath,
        SftpFileAttributes attrs,
        string? symlinkTarget) =>
        new(
            Name: RemotePathHelper.GetRemoteFileName(normalizedPath),
            FullPath: normalizedPath,
            IsDirectory: attrs.IsDirectory,
            IsSymlink: attrs.IsSymbolicLink,
            SymlinkTarget: symlinkTarget,
            SizeBytes: attrs.Size,
            LastModifiedUtc: new DateTimeOffset(DateTime.SpecifyKind(attrs.LastWriteTimeUtc, DateTimeKind.Utc)),
            UnixPermissions: ComputeUnixPermissions(attrs),
            Owner: attrs.UserId.ToString(CultureInfo.InvariantCulture),
            Group: attrs.GroupId.ToString(CultureInfo.InvariantCulture));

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
}
