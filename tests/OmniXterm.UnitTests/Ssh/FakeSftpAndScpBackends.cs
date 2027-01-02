using System.Reflection;
using System.Runtime.CompilerServices;
using OmniXterm.Protocols.Ssh.Scp;
using OmniXterm.Protocols.Ssh.Sftp;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace OmniXterm.UnitTests.Ssh;

internal sealed class SyncProgress(Action<long> onReport) : IProgress<long>
{
    public void Report(long value) => onReport(value);
}

internal sealed class FakeAsyncLease : IAsyncDisposable
{
    public bool Disposed { get; private set; }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}

internal sealed class FakeScpBackend : IMultiplexedScpBackend
{
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);

    public bool IsConnected => !Disposed;

    public bool Disposed { get; private set; }

    public IRemotePathTransformation RemotePathTransformation { get; set; } = Renci.SshNet.RemotePathTransformation.None;

    public event EventHandler<ScpUploadEventArgs>? Uploading;

    public event EventHandler<ScpDownloadEventArgs>? Downloading;

    public void Upload(FileInfo fileInfo, string path)
    {
        byte[] data = File.ReadAllBytes(fileInfo.FullName);
        _files[path] = data;
        Uploading?.Invoke(this, new ScpUploadEventArgs(fileInfo.Name, data.Length, data.Length));
    }

    public void Upload(Stream source, string path)
    {
        using var ms = new MemoryStream();
        source.CopyTo(ms);
        byte[] data = ms.ToArray();
        _files[path] = data;
        Uploading?.Invoke(this, new ScpUploadEventArgs(path, data.Length, data.Length));
    }

    public void Download(string filename, FileInfo fileInfo)
    {
        byte[] data = _files[filename];
        File.WriteAllBytes(fileInfo.FullName, data);
        Downloading?.Invoke(this, new ScpDownloadEventArgs(filename, data.Length, data.Length));
    }

    public void Download(string filename, Stream destination)
    {
        byte[] data = _files[filename];
        destination.Write(data, 0, data.Length);
        Downloading?.Invoke(this, new ScpDownloadEventArgs(filename, data.Length, data.Length));
    }

    public void Dispose() => Disposed = true;
}

internal sealed class FakeSftpBackend : IMultiplexedSftpBackend
{
    private static readonly ConstructorInfo AttrsCtor = typeof(SftpFileAttributes).GetConstructor(
        BindingFlags.Instance | BindingFlags.NonPublic,
        null,
        [typeof(DateTime), typeof(DateTime), typeof(long), typeof(int), typeof(int), typeof(uint), typeof(Dictionary<string, string>)],
        null)!;

    private readonly HashSet<string> _dirs = new(StringComparer.Ordinal) { "/", "/home", "/home/user" };
    private readonly Dictionary<string, (byte[] Data, uint Mode, int Uid, int Gid)> _files = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _symlinks = new(StringComparer.Ordinal);

    public bool IsConnected => !Disposed;

    public bool Disposed { get; private set; }

    public string WorkingDirectory => "/home/user";

    public uint BufferSize { get; set; }

    public short LastChangedMode { get; private set; }

    public void SetFile(string path, byte[] data, uint mode = 0x81A4) => _files[path] = (data, mode, 1000, 1000);

    public void SetSymlink(string path, string? target) => _symlinks[path] = target;

    public async IAsyncEnumerable<ISftpFile> ListDirectoryAsync(string path, [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();
        string norm = path.TrimEnd('/');
        if (string.IsNullOrEmpty(norm))
        {
            norm = "/";
        }

        yield return new FakeSftpFile(".", norm + "/.", CreateAttrs(0, 0x41ED, 0, 0));
        yield return new FakeSftpFile("..", norm + "/..", CreateAttrs(0, 0x41ED, 0, 0));

        foreach (string d in _dirs.Where(d => GetParent(d) == norm && d != norm))
        {
            yield return new FakeSftpFile(Path.GetFileName(d), d, CreateAttrs(0, 0x41ED, 1000, 1000));
        }

        foreach ((string f, var info) in _files.Where(kv => GetParent(kv.Key) == norm))
        {
            yield return new FakeSftpFile(Path.GetFileName(f), f, CreateAttrs(info.Data.Length, info.Mode, info.Uid, info.Gid));
        }

        foreach (string s in _symlinks.Keys.Where(s => GetParent(s) == norm))
        {
            yield return new FakeSftpFile(Path.GetFileName(s), s, CreateAttrs(0, 0xA1FF, 1000, 1000));
        }
    }

    public Task CreateDirectoryAsync(string path, CancellationToken ct)
    {
        _dirs.Add(path.TrimEnd('/'));
        return Task.CompletedTask;
    }

    public Task RenameFileAsync(string oldPath, string newPath, CancellationToken ct)
    {
        _files[newPath] = _files[oldPath];
        _files.Remove(oldPath);
        return Task.CompletedTask;
    }

    public Task<bool> ExistsAsync(string path, CancellationToken ct)
    {
        string norm = path == "/" ? "/" : path.TrimEnd('/');
        return Task.FromResult(_dirs.Contains(norm) || _files.ContainsKey(norm) || _symlinks.ContainsKey(norm));
    }

    public void ChangePermissions(string path, short mode) => LastChangedMode = mode;

    public Task<Stream> OpenAsync(string path, FileMode mode, FileAccess access, CancellationToken ct)
    {
        if (access == FileAccess.Read)
        {
            if (!_files.TryGetValue(path, out var f))
            {
                throw new SftpPathNotFoundException(path);
            }

            return Task.FromResult<Stream>(new MemoryStream(f.Data, writable: false));
        }

        byte[] existing = mode == FileMode.Create || !_files.TryGetValue(path, out var cur) ? [] : cur.Data;
        return Task.FromResult<Stream>(new CommitMemoryStream(existing, bytes => _files[path] = (bytes, 0x81A4, 1000, 1000)));
    }

    public Task<SftpFileAttributes> StatAsync(string path, CancellationToken ct) =>
        Task.FromResult(ResolveAttrs(path, follow: true));

    public Task<SftpFileAttributes> LStatAsync(string path, CancellationToken ct) =>
        Task.FromResult(ResolveAttrs(path, follow: false));

    public Task SetAttributesAsync(string path, SftpFileAttributes attributes, CancellationToken ct)
    {
        if (_files.TryGetValue(path, out var f))
        {
            _files[path] = (f.Data, f.Mode, attributes.UserId, attributes.GroupId);
        }

        return Task.CompletedTask;
    }

    public Task<string> GetCanonicalPathAsync(string path, CancellationToken ct)
    {
        if (_symlinks.TryGetValue(path, out string? target))
        {
            return target is null
                ? throw new SshException("Broken symlink")
                : Task.FromResult(target);
        }

        return Task.FromResult(path);
    }

    public Task RemoveFileAsync(string path, CancellationToken ct)
    {
        _files.Remove(path);
        _symlinks.Remove(path);
        return Task.CompletedTask;
    }

    public Task RemoveDirectoryAsync(string path, CancellationToken ct)
    {
        _dirs.Remove(path);
        return Task.CompletedTask;
    }

    public void Dispose() => Disposed = true;

    private SftpFileAttributes ResolveAttrs(string path, bool follow)
    {
        if (follow && _symlinks.TryGetValue(path, out string? target) && target is not null)
        {
            path = target;
        }

        if (_symlinks.ContainsKey(path))
        {
            return CreateAttrs(0, 0xA1FF, 1000, 1000);
        }

        if (_files.TryGetValue(path, out var f))
        {
            return CreateAttrs(f.Data.Length, f.Mode, f.Uid, f.Gid);
        }

        if (_dirs.Contains(path))
        {
            return CreateAttrs(0, 0x41ED, 1000, 1000);
        }

        throw new SftpPathNotFoundException(path);
    }

    private static SftpFileAttributes CreateAttrs(long size, uint mode, int uid, int gid) =>
        (SftpFileAttributes)AttrsCtor.Invoke([DateTime.UtcNow, DateTime.UtcNow, size, uid, gid, mode, null]);

    private static string GetParent(string path)
    {
        int idx = path.LastIndexOf('/');
        return idx <= 0 ? "/" : path[..idx];
    }
}

internal sealed class CommitMemoryStream : MemoryStream
{
    private readonly Action<byte[]> _onCommit;

    public CommitMemoryStream(byte[] seed, Action<byte[]> onCommit)
    {
        _onCommit = onCommit;
        if (seed.Length > 0)
        {
            Write(seed, 0, seed.Length);
            Position = 0;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _onCommit(ToArray());
        }

        base.Dispose(disposing);
    }
}

internal sealed class FakeSftpFile(string name, string fullName, SftpFileAttributes attrs) : ISftpFile
{
    public SftpFileAttributes Attributes => attrs;
    public string FullName => fullName;
    public string Name => name;
    public DateTime LastAccessTime { get => attrs.LastAccessTime; set => attrs.LastAccessTime = value; }
    public DateTime LastWriteTime { get => attrs.LastWriteTime; set => attrs.LastWriteTime = value; }
    public DateTime LastAccessTimeUtc { get => attrs.LastAccessTimeUtc; set => attrs.LastAccessTimeUtc = value; }
    public DateTime LastWriteTimeUtc { get => attrs.LastWriteTimeUtc; set => attrs.LastWriteTimeUtc = value; }
    public long Length => attrs.Size;
    public int UserId { get => attrs.UserId; set => attrs.UserId = value; }
    public int GroupId { get => attrs.GroupId; set => attrs.GroupId = value; }
    public bool IsSocket => attrs.IsSocket;
    public bool IsSymbolicLink => attrs.IsSymbolicLink;
    public bool IsRegularFile => attrs.IsRegularFile;
    public bool IsBlockDevice => attrs.IsBlockDevice;
    public bool IsDirectory => attrs.IsDirectory;
    public bool IsCharacterDevice => attrs.IsCharacterDevice;
    public bool IsNamedPipe => attrs.IsNamedPipe;
    public bool OwnerCanRead { get => attrs.OwnerCanRead; set => attrs.OwnerCanRead = value; }
    public bool OwnerCanWrite { get => attrs.OwnerCanWrite; set => attrs.OwnerCanWrite = value; }
    public bool OwnerCanExecute { get => attrs.OwnerCanExecute; set => attrs.OwnerCanExecute = value; }
    public bool GroupCanRead { get => attrs.GroupCanRead; set => attrs.GroupCanRead = value; }
    public bool GroupCanWrite { get => attrs.GroupCanWrite; set => attrs.GroupCanWrite = value; }
    public bool GroupCanExecute { get => attrs.GroupCanExecute; set => attrs.GroupCanExecute = value; }
    public bool OthersCanRead { get => attrs.OthersCanRead; set => attrs.OthersCanRead = value; }
    public bool OthersCanWrite { get => attrs.OthersCanWrite; set => attrs.OthersCanWrite = value; }
    public bool OthersCanExecute { get => attrs.OthersCanExecute; set => attrs.OthersCanExecute = value; }
    public void SetPermissions(short mode) => attrs.SetPermissions(mode);
    public void Delete() { }
    public Task DeleteAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public void MoveTo(string destFileName) { }
    public void UpdateStatus() { }
}
