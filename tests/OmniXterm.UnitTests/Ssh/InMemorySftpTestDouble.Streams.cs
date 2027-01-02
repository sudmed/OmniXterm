using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Sftp;

namespace OmniXterm.UnitTests.Ssh;

internal sealed partial class InMemorySftpTestDouble
{
    private async Task CopyChunkedAsync(
        Stream source,
        Stream destination,
        string path,
        long initialOffset,
        IProgress<long>? progress,
        CancellationToken ct)
    {
        byte[] buffer = new byte[ChunkSizeBytes];
        long transferred = initialOffset;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0)
        {
            await destination.WriteAsync(buffer.AsMemory(0, read), ct);
            await destination.FlushAsync(ct);
            transferred += read;
            progress?.Report(transferred);

            if (_onChunkHook is not null)
            {
                await _onChunkHook(path, transferred, ct);
            }
        }
    }

    private void EnsureParentDirs(string path)
    {
        string parent = RemotePathHelper.GetRemoteParentPath(path);
        if (parent == path || parent == ".")
        {
            return;
        }

        if (!_entries.ContainsKey(parent))
        {
            EnsureParentDirs(parent);
            _entries.TryAdd(parent, StoredEntry.CreateDirectory(parent, DateTimeOffset.UtcNow));
        }
    }

    private sealed class StoredEntry
    {
        public string FullPath { get; private set; } = string.Empty;
        public bool IsDirectory { get; private set; }
        public string? SymlinkTarget { get; set; }
        public DateTimeOffset LastModifiedUtc { get; set; }
        public uint Permissions { get; set; } = 0x1A4;
        public string Owner { get; set; } = "1000";
        public string Group { get; set; } = "1000";
        public List<byte> Content { get; } = [];
        public List<RemoteFileEntry> InjectedChildren { get; } = [];
        public object LockObj { get; } = new();

        public static StoredEntry CreateDirectory(string path, DateTimeOffset modified) =>
            new() { FullPath = path, IsDirectory = true, LastModifiedUtc = modified, Permissions = 0x1ED };

        public static StoredEntry CreateFile(string path, byte[] bytes, DateTimeOffset modified)
        {
            var e = new StoredEntry { FullPath = path, IsDirectory = false, LastModifiedUtc = modified };
            e.Content.AddRange(bytes);
            return e;
        }

        public void ResetContent()
        {
            lock (LockObj)
            {
                Content.Clear();
            }
        }

        public void Truncate(long length)
        {
            lock (LockObj)
            {
                int target = checked((int)Math.Max(0, length));
                if (Content.Count > target)
                {
                    Content.RemoveRange(target, Content.Count - target);
                }
            }
        }

        public void WriteAt(long offset, ReadOnlySpan<byte> data)
        {
            lock (LockObj)
            {
                int targetEnd = checked((int)offset + data.Length);
                while (Content.Count < targetEnd)
                {
                    Content.Add(0);
                }

                for (int i = 0; i < data.Length; i++)
                {
                    Content[(int)offset + i] = data[i];
                }

                LastModifiedUtc = DateTimeOffset.UtcNow;
            }
        }

        public StoredEntry WithPath(string newPath)
        {
            FullPath = newPath;
            return this;
        }

        public RemoteFileEntry ToRemoteEntry()
        {
            lock (LockObj)
            {
                return new RemoteFileEntry(
                    Name: RemotePathHelper.GetRemoteFileName(FullPath),
                    FullPath: FullPath,
                    IsDirectory: IsDirectory,
                    IsSymlink: SymlinkTarget is not null,
                    SymlinkTarget: SymlinkTarget,
                    SizeBytes: IsDirectory ? 0 : Content.Count,
                    LastModifiedUtc: LastModifiedUtc,
                    UnixPermissions: Permissions,
                    Owner: Owner,
                    Group: Group);
            }
        }
    }

    private sealed class LiveWriteStream(
        StoredEntry entry,
        long startOffset,
        string path,
        Func<string, long, Exception?>? onWriteFault) : Stream
    {
        private long _position = startOffset;

        public override bool CanRead => false;
        public override bool CanSeek => true;
        public override bool CanWrite => true;
        public override long Length => entry.Content.Count;
        public override long Position { get => _position; set => _position = value; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) =>
            _position = origin == SeekOrigin.Begin ? offset : _position + offset;
        public override void SetLength(long value) => entry.Truncate(value);

        public override void Write(byte[] buffer, int offset, int count)
        {
            ThrowIfFaulted();
            entry.WriteAt(_position, buffer.AsSpan(offset, count));
            _position += count;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ThrowIfFaulted();
            entry.WriteAt(_position, buffer.Span);
            _position += buffer.Length;
            return ValueTask.CompletedTask;
        }

        private void ThrowIfFaulted()
        {
            Exception? fault = onWriteFault?.Invoke(path, _position);
            if (fault is not null)
            {
                throw fault;
            }
        }
    }

    private sealed class HookedReadStream(
        MemoryStream inner,
        string path,
        long initialOffset,
        Func<string, long, CancellationToken, Task>? hook) : Stream
    {
        private long _position = initialOffset;

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = await inner.ReadAsync(buffer, cancellationToken);
            if (read > 0)
            {
                _position += read;
                if (hook is not null)
                {
                    await hook(path, _position, cancellationToken);
                }
            }

            return read;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
