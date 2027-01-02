using System.Collections.Concurrent;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Sftp;

namespace OmniXterm.UnitTests.Ssh;

internal sealed partial class InMemorySftpTestDouble : ISftpClient
{
    private readonly ConcurrentDictionary<string, StoredEntry> _entries = new(StringComparer.Ordinal);
    private readonly Func<string, long, CancellationToken, Task>? _onChunkHook;

    public InMemorySftpTestDouble(Func<string, long, CancellationToken, Task>? onChunkHook = null)
    {
        _onChunkHook = onChunkHook;
        _entries["/"] = StoredEntry.CreateDirectory("/", DateTimeOffset.UtcNow);
    }

    public bool IsConnected { get; set; } = true;

    public string WorkingDirectory { get; set; } = "/home/user";

    public bool ThrowOnExistingNonRecursiveMkdir { get; set; }

    public Func<string, long, Exception?>? OnWriteChunkFault { get; set; }

    public List<long> ObservedUploadResumeOffsets { get; } = [];

    public List<long> ObservedDownloadResumeOffsets { get; } = [];

    public List<long> ObservedOpenReadOffsets { get; } = [];

    public List<long> ObservedOpenWriteOffsets { get; } = [];

    public int ChunkSizeBytes { get; set; } = 16_384;

    public void SeedDirectory(string path, DateTimeOffset? modifiedUtc = null)
    {
        string normalized = RemotePathHelper.NormalizeRemotePath(path);
        _entries[normalized] = StoredEntry.CreateDirectory(normalized, modifiedUtc ?? DateTimeOffset.UtcNow);
    }

    public void SeedFile(string path, byte[] content, DateTimeOffset? modifiedUtc = null)
    {
        string normalized = RemotePathHelper.NormalizeRemotePath(path);
        EnsureParentDirs(normalized);
        _entries[normalized] = StoredEntry.CreateFile(normalized, content, modifiedUtc ?? DateTimeOffset.UtcNow);
    }

    public void SeedRawEntry(string parentDir, RemoteFileEntry rawEntry)
    {
        string normalizedParent = RemotePathHelper.NormalizeRemotePath(parentDir);
        SeedDirectory(normalizedParent);
        _entries[normalizedParent].InjectedChildren.Add(rawEntry);
    }

    public byte[] ReadStoredBytes(string path) =>
        _entries[RemotePathHelper.NormalizeRemotePath(path)].Content.ToArray();

    public bool ContainsPath(string path) =>
        _entries.ContainsKey(RemotePathHelper.NormalizeRemotePath(path));

    public Task<string> GetWorkingDirectoryAsync(CancellationToken ct = default) => Task.FromResult(WorkingDirectory);

    public Task<IReadOnlyList<RemoteFileEntry>> ListDirectoryAsync(string remotePath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string normalized = RemotePathHelper.NormalizeRemotePath(remotePath);
        if (!_entries.TryGetValue(normalized, out StoredEntry? dir) || !dir.IsDirectory)
        {
            throw new DirectoryNotFoundException($"Remote directory not found: '{normalized}'.");
        }

        var result = new List<RemoteFileEntry>(dir.InjectedChildren);
        string prefix = normalized == "/" ? "/" : normalized + "/";

        foreach (KeyValuePair<string, StoredEntry> kv in _entries)
        {
            if (kv.Key == normalized || !kv.Key.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            string remainder = kv.Key[prefix.Length..];
            if (remainder.Length == 0 || remainder.Contains('/', StringComparison.Ordinal))
            {
                continue;
            }

            result.Add(kv.Value.ToRemoteEntry());
        }

        return Task.FromResult<IReadOnlyList<RemoteFileEntry>>(result);
    }

    public Task CreateDirectoryAsync(string remotePath, CancellationToken ct = default) =>
        CreateDirectoryAsync(remotePath, recursive: false, ct);

    public Task CreateDirectoryAsync(string remotePath, bool recursive, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string normalized = RemotePathHelper.NormalizeRemotePath(remotePath);
        if (!recursive && ThrowOnExistingNonRecursiveMkdir && _entries.ContainsKey(normalized))
        {
            throw new IOException($"Remote directory already exists: '{normalized}'.");
        }

        if (recursive)
        {
            EnsureParentDirs(normalized);
        }

        _entries.TryAdd(normalized, StoredEntry.CreateDirectory(normalized, DateTimeOffset.UtcNow));
        return Task.CompletedTask;
    }

    public Task RenameAsync(string oldPath, string newPath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string oldNorm = RemotePathHelper.NormalizeRemotePath(oldPath);
        string newNorm = RemotePathHelper.NormalizeRemotePath(newPath);
        if (!_entries.TryRemove(oldNorm, out StoredEntry? entry))
        {
            throw new FileNotFoundException("Source not found.", oldNorm);
        }

        _entries[newNorm] = entry.WithPath(newNorm);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string remotePath, bool recursive, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string normalized = RemotePathHelper.NormalizeRemotePath(remotePath);
        if (recursive)
        {
            string prefix = normalized == "/" ? "/" : normalized + "/";
            foreach (string key in _entries.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
            {
                _entries.TryRemove(key, out _);
            }
        }

        _entries.TryRemove(normalized, out _);
        return Task.CompletedTask;
    }

    public Task ChangePermissionsAsync(string remotePath, uint octalMode, bool recursive, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (_entries.TryGetValue(RemotePathHelper.NormalizeRemotePath(remotePath), out StoredEntry? entry))
        {
            entry.Permissions = octalMode;
        }

        return Task.CompletedTask;
    }

    public Task ChangeOwnerAsync(
        string remotePath,
        int? userId,
        int? groupId,
        bool recursive = false,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (_entries.TryGetValue(RemotePathHelper.NormalizeRemotePath(remotePath), out StoredEntry? entry))
        {
            if (userId.HasValue) { entry.Owner = userId.Value.ToString(); }
            if (groupId.HasValue) { entry.Group = groupId.Value.ToString(); }
        }

        return Task.CompletedTask;
    }

    public Task<RemoteFileEntry?> TryStatAsync(
        string remotePath,
        bool followSymlinks = true,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_entries.TryGetValue(RemotePathHelper.NormalizeRemotePath(remotePath), out StoredEntry? entry)
            ? entry.ToRemoteEntry()
            : null);
    }

    public Task<bool> ExistsAsync(string remotePath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_entries.ContainsKey(RemotePathHelper.NormalizeRemotePath(remotePath)));
    }

    public Task<string?> ReadLinkAsync(string remotePath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_entries.TryGetValue(RemotePathHelper.NormalizeRemotePath(remotePath), out StoredEntry? entry)
            ? entry.SymlinkTarget
            : null);
    }

    public Task<Stream> OpenReadAsync(string remotePath, long offset = 0, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string normalized = RemotePathHelper.NormalizeRemotePath(remotePath);
        if (!_entries.TryGetValue(normalized, out StoredEntry? entry) || entry.IsDirectory)
        {
            throw new FileNotFoundException("Remote file not found.", normalized);
        }

        lock (ObservedOpenReadOffsets)
        {
            ObservedOpenReadOffsets.Add(offset);
        }

        var ms = new MemoryStream(entry.Content.ToArray(), writable: false);
        MultiplexedSftpClient.ValidateAndSeekStream(ms, offset, truncateToOffset: false);
        return Task.FromResult<Stream>(new HookedReadStream(ms, normalized, offset, _onChunkHook));
    }

    public Task<Stream> OpenWriteAsync(
        string remotePath,
        long offset = 0,
        bool truncate = true,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string normalized = RemotePathHelper.NormalizeRemotePath(remotePath);
        EnsureParentDirs(normalized);

        lock (ObservedOpenWriteOffsets)
        {
            ObservedOpenWriteOffsets.Add(offset);
        }

        StoredEntry entry = _entries.GetOrAdd(
            normalized,
            p => StoredEntry.CreateFile(p, [], DateTimeOffset.UtcNow));

        if (truncate && offset == 0)
        {
            entry.ResetContent();
        }

        return Task.FromResult<Stream>(new LiveWriteStream(entry, offset, normalized, OnWriteChunkFault));
    }

    public async Task UploadFileAsync(
        string localPath,
        string remotePath,
        long resumeOffset,
        IProgress<long>? progress,
        CancellationToken ct = default)
    {
        lock (ObservedUploadResumeOffsets)
        {
            ObservedUploadResumeOffsets.Add(resumeOffset);
        }

        await using var local = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        MultiplexedSftpClient.ValidateAndSeekStream(local, resumeOffset, truncateToOffset: false);

        await using Stream remote = await OpenWriteAsync(remotePath, resumeOffset, truncate: resumeOffset == 0, ct);
        await CopyChunkedAsync(local, remote, remotePath, resumeOffset, progress, ct);
    }

    public async Task DownloadFileAsync(
        string remotePath,
        string localPath,
        long resumeOffset,
        IProgress<long>? progress,
        CancellationToken ct = default)
    {
        lock (ObservedDownloadResumeOffsets)
        {
            ObservedDownloadResumeOffsets.Add(resumeOffset);
        }

        string? dir = Path.GetDirectoryName(Path.GetFullPath(localPath));
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        await using Stream remote = await OpenReadAsync(remotePath, resumeOffset, ct);
        FileMode mode = resumeOffset > 0 ? FileMode.OpenOrCreate : FileMode.Create;
        await using var local = new FileStream(localPath, mode, FileAccess.Write, FileShare.None);
        MultiplexedSftpClient.ValidateAndSeekStream(local, resumeOffset, truncateToOffset: resumeOffset > 0);

        await CopyChunkedAsync(remote, local, remotePath, resumeOffset, progress, ct);
    }

    public Task UploadDirectoryAsync(
        string localDirectory,
        string remoteDirectory,
        IProgress<long>? progress = null,
        CancellationToken ct = default) =>
        SftpDirectoryOperations.UploadDirectoryAsync(this, localDirectory, remoteDirectory, progress, ct);

    public Task DownloadDirectoryAsync(
        string remoteDirectory,
        string localDirectory,
        IProgress<long>? progress = null,
        CancellationToken ct = default) =>
        SftpDirectoryOperations.DownloadDirectoryAsync(this, remoteDirectory, localDirectory, progress, ct);

    public Task<IReadOnlyList<RemoteFileEntry>> SearchAsync(
        string rootRemotePath,
        RemoteFileSearchOptions options,
        CancellationToken ct = default) =>
        SftpDirectoryOperations.SearchAsync(this, rootRemotePath, options, ct);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
