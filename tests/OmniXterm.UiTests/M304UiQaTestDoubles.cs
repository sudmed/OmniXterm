using System.Collections.Concurrent;
using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Sftp;
using OmniXterm.UI.Composition;
using Xunit;
using static OmniXterm.UiTests.WorkspaceUiTestHelpers;

namespace OmniXterm.UiTests;

internal static class M304UiQaTestHelpers
{
    public static AppCompositionRoot CreateSftpCompositionRoot(
        ISshTransportFactory sshFactory,
        bool autoOpenSftpOnSshConnect,
        out string tempDir)
    {
        tempDir = Path.Combine(Path.GetTempPath(), $"ox-m304-qa-ui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        File.WriteAllText(Path.Combine(tempDir, "portable.marker"), string.Empty);

        return new AppCompositionRoot(new AppCompositionOptions
        {
            BaseDirectory = tempDir,
            RoamingAppDataDirectory = Path.Combine(tempDir, "roaming"),
            LocalAppDataDirectory = Path.Combine(tempDir, "local"),
            OpenSshConfigPath = Path.Combine(tempDir, "empty-ssh-config"),
            EnableSystemLockMonitor = false,
            EnableOpenSshWatcher = false,
            InitializeScrollbackSecurity = false,
            AutoStartLocalShell = false,
            AutoOpenSftpOnSshConnect = autoOpenSftpOnSshConnect,
            SshTransportFactory = sshFactory,
            VaultArgon2MemoryKiB = 8192,
            VaultArgon2Iterations = 1,
            VaultArgon2Parallelism = 1,
        });
    }

    public static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout, string? failureMessage = null)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            FlushUi();
            if (condition())
            {
                return;
            }

            await Task.Delay(20);
        }

        Assert.True(condition(), failureMessage ?? "Timed out waiting for expected UI condition.");
    }
}

internal sealed class QaFakeSshTransportFactory(Func<int, ISftpClient> sftpProvider) : ISshTransportFactory
{
    private readonly object _gate = new();
    private readonly List<QaFakeSshTransport> _created = [];

    public ISshTransport Create(Func<SshProxyCommandConsentChallenge, Task<bool>>? proxyCommandConsentCallback = null)
    {
        lock (_gate)
        {
            int idx = _created.Count;
            var transport = new QaFakeSshTransport(() => sftpProvider(idx));
            _created.Add(transport);
            return transport;
        }
    }

    public async Task<QaFakeSshTransport> WaitForStartedAsync(int index, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            QaFakeSshTransport? candidate = null;
            lock (_gate)
            {
                if (index < _created.Count)
                {
                    candidate = _created[index];
                }
            }

            if (candidate is not null && candidate.StartedTask.IsCompleted)
            {
                return candidate;
            }

            await Task.Delay(15);
        }

        throw new TimeoutException($"Timed out waiting for transport[{index}].");
    }
}

internal sealed class QaFakeSshTransport(Func<ISftpClient> sftpFactory) : ISshTransport
{
    private readonly StringBuilder _written = new();
    private readonly TaskCompletionSource<bool> _startedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string SessionId { get; } = $"qa-ssh-{Guid.NewGuid():N}";
    public bool IsConnected { get; private set; }
    public bool IsRunning { get; private set; }
    public int? ProcessId => null;
    public int? ExitCode => null;
    public List<string> ExecutedCommands { get; } = [];
    public Task StartedTask => _startedTcs.Task;
    public string WrittenText => _written.ToString();

    public event Action<ReadOnlyMemory<byte>>? DataReceived;
    public event Action<int>? Exited;
    public event Action<bool, string?>? ConnectionStateChanged;

    public Task ConnectAsync(SshConnectionOptions options, Func<HostKeyChallenge, Task<HostKeyDecision>> hostKeyVerifier, Func<string, string, bool, Task<string?>> interactivePrompt, CancellationToken ct = default)
    {
        IsConnected = true;
        ConnectionStateChanged?.Invoke(true, null);
        return Task.CompletedTask;
    }

    public Task StartAsync(int columns, int rows, CancellationToken ct = default)
    {
        IsRunning = true;
        _startedTcs.TrySetResult(true);
        return Task.CompletedTask;
    }

    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        _written.Append(Encoding.UTF8.GetString(data.Span));
        return ValueTask.CompletedTask;
    }

    public Task ResizeAsync(int columns, int rows, CancellationToken ct = default) => Task.CompletedTask;

    public Task TerminateAsync(CancellationToken ct = default)
    {
        IsRunning = false;
        IsConnected = false;
        Exited?.Invoke(0);
        return Task.CompletedTask;
    }

    public Task<ISftpClient> OpenSftpAsync(CancellationToken ct = default) => Task.FromResult(sftpFactory());

    public Task<SshExecResult> ExecuteCommandAsync(string command, TimeSpan timeout, int maxOutputBytes = 65536, CancellationToken ct = default)
    {
        ExecutedCommands.Add(command);
        return Task.FromResult(new SshExecResult(0, string.Empty, string.Empty));
    }

    public ValueTask DisposeAsync() { IsRunning = false; IsConnected = false; return ValueTask.CompletedTask; }

    public void EmitOutput(string text) => DataReceived?.Invoke(Encoding.UTF8.GetBytes(text));
}

internal sealed class QaFakeSftpClient : ISftpClient
{
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly string _workingDir;

    public QaFakeSftpClient(string workingDir)
    {
        _workingDir = RemotePathHelper.NormalizeRemotePath(workingDir);
        _entries["/"] = Entry.Dir("/");
        SeedDirectory(_workingDir);
    }

    public bool IsConnected => true;
    public Func<CancellationToken, Task>? OnUploadChunkAsync { get; set; }

    public void SeedDirectory(string path)
    {
        string norm = RemotePathHelper.NormalizeRemotePath(path);
        _entries[norm] = Entry.Dir(norm);
    }

    public void SeedFile(string path, byte[] bytes)
    {
        string norm = RemotePathHelper.NormalizeRemotePath(path);
        _entries[norm] = Entry.File(norm, bytes);
    }

    public bool ContainsPath(string path) => _entries.ContainsKey(RemotePathHelper.NormalizeRemotePath(path));

    public byte[] ReadBytes(string path) => _entries[RemotePathHelper.NormalizeRemotePath(path)].Bytes;

    public Task<string> GetWorkingDirectoryAsync(CancellationToken ct = default) => Task.FromResult(_workingDir);

    public Task<IReadOnlyList<RemoteFileEntry>> ListDirectoryAsync(string remotePath, CancellationToken ct = default)
    {
        string norm = RemotePathHelper.NormalizeRemotePath(remotePath);
        if (!_entries.TryGetValue(norm, out Entry? dir) || !dir.IsDirectory)
        {
            throw new DirectoryNotFoundException($"Directory not found: '{norm}'.");
        }

        string prefix = norm == "/" ? "/" : norm + "/";
        var list = new List<RemoteFileEntry>();
        foreach (KeyValuePair<string, Entry> kv in _entries)
        {
            if (kv.Key == norm || !kv.Key.StartsWith(prefix, StringComparison.Ordinal)) { continue; }
            string rem = kv.Key[prefix.Length..];
            if (rem.Length == 0 || rem.Contains('/')) { continue; }
            list.Add(kv.Value.ToRemote());
        }

        return Task.FromResult<IReadOnlyList<RemoteFileEntry>>(list);
    }

    public Task CreateDirectoryAsync(string remotePath, CancellationToken ct = default) => CreateDirectoryAsync(remotePath, false, ct);
    public Task CreateDirectoryAsync(string remotePath, bool recursive, CancellationToken ct = default) { SeedDirectory(remotePath); return Task.CompletedTask; }

    public Task RenameAsync(string oldPath, string newPath, CancellationToken ct = default)
    {
        if (_entries.TryRemove(RemotePathHelper.NormalizeRemotePath(oldPath), out Entry? e))
        {
            string target = RemotePathHelper.NormalizeRemotePath(newPath);
            _entries[target] = e with { Path = target };
        }

        return Task.CompletedTask;
    }

    public Task DeleteAsync(string remotePath, bool recursive, CancellationToken ct = default)
    {
        string norm = RemotePathHelper.NormalizeRemotePath(remotePath);
        if (recursive)
        {
            string prefix = norm == "/" ? "/" : norm + "/";
            foreach (string key in _entries.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
            {
                _entries.TryRemove(key, out _);
            }
        }

        _entries.TryRemove(norm, out _);
        return Task.CompletedTask;
    }
    public Task ChangePermissionsAsync(string remotePath, uint octalMode, bool recursive, CancellationToken ct = default)
    {
        string norm = RemotePathHelper.NormalizeRemotePath(remotePath);
        if (_entries.TryGetValue(norm, out Entry? e)) { _entries[norm] = e with { Permissions = octalMode }; }
        return Task.CompletedTask;
    }
    public Task ChangeOwnerAsync(string remotePath, int? userId, int? groupId, bool recursive = false, CancellationToken ct = default) => Task.CompletedTask;
    public Task<RemoteFileEntry?> TryStatAsync(string remotePath, bool followSymlinks = true, CancellationToken ct = default) =>
        Task.FromResult(_entries.TryGetValue(RemotePathHelper.NormalizeRemotePath(remotePath), out Entry? e) ? e.ToRemote() : null);
    public Task<bool> ExistsAsync(string remotePath, CancellationToken ct = default) =>
        Task.FromResult(_entries.ContainsKey(RemotePathHelper.NormalizeRemotePath(remotePath)));
    public Task<string?> ReadLinkAsync(string remotePath, CancellationToken ct = default) => Task.FromResult<string?>(null);

    public Task<Stream> OpenReadAsync(string remotePath, long offset = 0, CancellationToken ct = default)
    {
        byte[] bytes = ReadBytes(remotePath);
        var ms = new MemoryStream(bytes, writable: false);
        ms.Seek(offset, SeekOrigin.Begin);
        return Task.FromResult<Stream>(ms);
    }

    public Task<Stream> OpenWriteAsync(string remotePath, long offset = 0, bool truncate = true, CancellationToken ct = default)
    {
        string norm = RemotePathHelper.NormalizeRemotePath(remotePath);
        return Task.FromResult<Stream>(new CommitMemoryStream(data => _entries[norm] = Entry.File(norm, data)));
    }

    public async Task UploadFileAsync(string localPath, string remotePath, long resumeOffset, IProgress<long>? progress, CancellationToken ct = default)
    {
        byte[] data = await File.ReadAllBytesAsync(localPath, ct);
        int half = Math.Max(1, data.Length / 2);
        progress?.Report(Math.Min(half, data.Length));
        if (OnUploadChunkAsync is not null)
        {
            await OnUploadChunkAsync(ct);
        }

        ct.ThrowIfCancellationRequested();
        SeedFile(remotePath, data);
        progress?.Report(data.Length);
    }

    public async Task DownloadFileAsync(string remotePath, string localPath, long resumeOffset, IProgress<long>? progress, CancellationToken ct = default)
    {
        byte[] data = ReadBytes(remotePath);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(localPath))!);
        await File.WriteAllBytesAsync(localPath, data, ct);
        progress?.Report(data.Length);
    }

    public async Task UploadDirectoryAsync(string localDirectory, string remoteDirectory, IProgress<long>? progress = null, CancellationToken ct = default)
    {
        SeedDirectory(remoteDirectory);
        foreach (string file in Directory.EnumerateFiles(localDirectory, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(localDirectory, file).Replace('\\', '/');
            string remoteFile = RemotePathHelper.CombineRemotePath(remoteDirectory, rel);
            int slash = remoteFile.LastIndexOf('/');
            if (slash > 0) { SeedDirectory(remoteFile[..slash]); }
            await UploadFileAsync(file, remoteFile, 0, progress, ct);
        }
    }

    public async Task DownloadDirectoryAsync(string remoteDirectory, string localDirectory, IProgress<long>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(localDirectory);
        string prefix = RemotePathHelper.NormalizeRemotePath(remoteDirectory) + "/";
        foreach (KeyValuePair<string, Entry> kv in _entries.Where(e => !e.Value.IsDirectory && e.Key.StartsWith(prefix, StringComparison.Ordinal)))
        {
            string rel = kv.Key[prefix.Length..].Replace('/', Path.DirectorySeparatorChar);
            await DownloadFileAsync(kv.Key, Path.Combine(localDirectory, rel), 0, progress, ct);
        }
    }

    public Task<IReadOnlyList<RemoteFileEntry>> SearchAsync(string rootRemotePath, RemoteFileSearchOptions options, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<RemoteFileEntry>>([]);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private sealed record Entry(string Path, bool IsDirectory, byte[] Bytes, uint Permissions)
    {
        public static Entry Dir(string path) => new(path, true, [], 0x1ED);
        public static Entry File(string path, byte[] bytes) => new(path, false, bytes, 0x1A4);
        public RemoteFileEntry ToRemote() => new(
            RemotePathHelper.GetRemoteFileName(Path), Path, IsDirectory, false, null, Bytes.Length, DateTimeOffset.UtcNow, Permissions, "1000", "1000");
    }

    private sealed class CommitMemoryStream(Action<byte[]> onCommit) : MemoryStream
    {
        protected override void Dispose(bool disposing)
        {
            if (disposing) { onCommit(ToArray()); }
            base.Dispose(disposing);
        }
    }
}
