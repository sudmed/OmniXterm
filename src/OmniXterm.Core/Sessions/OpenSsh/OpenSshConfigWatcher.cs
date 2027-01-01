using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Sessions.OpenSsh;

public sealed class OpenSshConfigWatcher : IOpenSshConfigWatcher
{
    public static readonly TimeSpan DefaultDebounceDelay = TimeSpan.FromMilliseconds(300);

    private readonly IOpenSshConfigParser _parser;
    private readonly TimeSpan _debounceDelay;
    private readonly Lock _stateLock = new();
    private readonly SemaphoreSlim _reloadGate = new(1, 1);

    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private CancellationTokenSource? _watchCts;
    private OpenSshConfigSnapshot _current = OpenSshConfigParser.CreateEmptySnapshot();
    private int _activeReloads;
    private bool _isWatching;
    private bool _watchingParentForDirCreation;
    private bool _disposed;
    private bool _gateDisposed;

    public OpenSshConfigWatcher(
        IOpenSshConfigParser parser,
        string? configFilePath = null,
        TimeSpan? debounceDelay = null)
    {
        ArgumentNullException.ThrowIfNull(parser);

        _parser = parser;
        ConfigFilePath = string.IsNullOrWhiteSpace(configFilePath)
            ? GetDefaultConfigFilePath()
            : Path.GetFullPath(configFilePath);
        _debounceDelay = debounceDelay is { } delay && delay >= TimeSpan.Zero
            ? delay
            : DefaultDebounceDelay;
    }

    public string ConfigFilePath { get; }

    public OpenSshConfigSnapshot Current => Volatile.Read(ref _current);

    public bool IsWatching => Volatile.Read(ref _isWatching);

    public event Action<OpenSshConfigSnapshot>? ConfigReloaded;

    public event Action<Exception>? WatchError;

    public static string GetDefaultConfigFilePath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".ssh",
            "config");

    public async Task StartAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await ReloadAsync(ct).ConfigureAwait(false);

        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            StopCoreLocked();

            _watchCts = new CancellationTokenSource();
            _debounceTimer = new Timer(OnDebounceTimerElapsed, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            AttachWatcherLocked();
            _isWatching = true;
        }
    }

    public Task ReloadAsync(CancellationToken ct = default) =>
        ReloadInternalAsync(fromWatcherTimer: false, ct);

    private async Task ReloadInternalAsync(bool fromWatcherTimer, CancellationToken ct)
    {
        if (!TryEnterReload(fromWatcherTimer))
        {
            return;
        }

        bool acquiredGate = false;
        try
        {
            await _reloadGate.WaitAsync(ct).ConfigureAwait(false);
            acquiredGate = true;
            if (ShouldAbortReload(fromWatcherTimer))
            {
                return;
            }

            OpenSshConfigSnapshot snapshot = await _parser.ParseAsync(ConfigFilePath, ct).ConfigureAwait(false);
            if (ShouldAbortReload(fromWatcherTimer))
            {
                return;
            }

            Volatile.Write(ref _current, snapshot);
            ReattachWatcherIfDirectoryAppeared();
            ConfigReloaded?.Invoke(snapshot);
        }
        finally
        {
            if (acquiredGate)
            {
                _reloadGate.Release();
            }

            ReleaseReloadReference();
        }
    }

    private bool TryEnterReload(bool fromWatcherTimer)
    {
        lock (_stateLock)
        {
            if (_disposed)
            {
                return fromWatcherTimer ? false : throw new ObjectDisposedException(nameof(OpenSshConfigWatcher));
            }

            if (fromWatcherTimer && !_isWatching)
            {
                return false;
            }

            _activeReloads++;
            return true;
        }
    }

    private bool ShouldAbortReload(bool fromWatcherTimer)
    {
        lock (_stateLock)
        {
            return _disposed || (fromWatcherTimer && !_isWatching);
        }
    }

    private void ReattachWatcherIfDirectoryAppeared()
    {
        lock (_stateLock)
        {
            if (!_disposed &&
                _isWatching &&
                _watchingParentForDirCreation &&
                Directory.Exists(Path.GetDirectoryName(ConfigFilePath)))
            {
                AttachWatcherLocked();
            }
        }
    }

    private void ReleaseReloadReference()
    {
        bool disposeGate = false;
        lock (_stateLock)
        {
            _activeReloads--;
            if (_disposed && _activeReloads == 0 && !_gateDisposed)
            {
                _gateDisposed = true;
                disposeGate = true;
            }
        }

        if (disposeGate)
        {
            _reloadGate.Dispose();
        }
    }

    public void Stop()
    {
        lock (_stateLock)
        {
            StopCoreLocked();
        }
    }

    public void Dispose()
    {
        bool disposeGate = false;
        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            StopCoreLocked();
            if (_activeReloads == 0 && !_gateDisposed)
            {
                _gateDisposed = true;
                disposeGate = true;
            }
        }

        if (disposeGate)
        {
            _reloadGate.Dispose();
        }
    }

    private void AttachWatcherLocked()
    {
        DisposeWatcherLocked();

        string? configDir = Path.GetDirectoryName(ConfigFilePath);
        if (string.IsNullOrWhiteSpace(configDir))
        {
            return;
        }

        if (Directory.Exists(configDir))
        {
            _watchingParentForDirCreation = false;
            _watcher = CreateWatcher(configDir, includeSubdirectories: true);
            return;
        }

        string? parentDir = Path.GetDirectoryName(configDir);
        if (!string.IsNullOrWhiteSpace(parentDir) && Directory.Exists(parentDir))
        {
            _watchingParentForDirCreation = true;
            _watcher = CreateWatcher(parentDir, includeSubdirectories: false);
        }
    }

    private FileSystemWatcher CreateWatcher(string directory, bool includeSubdirectories)
    {
        var watcher = new FileSystemWatcher(directory)
        {
            IncludeSubdirectories = includeSubdirectories,
            NotifyFilter = NotifyFilters.FileName |
                           NotifyFilters.DirectoryName |
                           NotifyFilters.LastWrite |
                           NotifyFilters.Size |
                           NotifyFilters.CreationTime,
        };

        watcher.Changed += OnFileSystemChanged;
        watcher.Created += OnFileSystemChanged;
        watcher.Deleted += OnFileSystemChanged;
        watcher.Renamed += OnFileSystemRenamed;
        watcher.Error += OnFileSystemError;
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    private void OnFileSystemChanged(object sender, FileSystemEventArgs e) => ScheduleDebouncedReload();

    private void OnFileSystemRenamed(object sender, RenamedEventArgs e) => ScheduleDebouncedReload();

    private void OnFileSystemError(object sender, ErrorEventArgs e)
    {
        Exception ex = e.GetException();
        WatchError?.Invoke(ex);
    }

    private void ScheduleDebouncedReload()
    {
        lock (_stateLock)
        {
            if (_disposed || !_isWatching || _debounceTimer is null)
            {
                return;
            }

            _debounceTimer.Change(_debounceDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnDebounceTimerElapsed(object? state)
    {
        CancellationToken token;
        lock (_stateLock)
        {
            if (_disposed || !_isWatching || _watchCts is null)
            {
                return;
            }

            token = _watchCts.Token;
        }

        _ = ReloadFromTimerAsync(token);
    }

    private async Task ReloadFromTimerAsync(CancellationToken ct)
    {
        try
        {
            await ReloadInternalAsync(fromWatcherTimer: true, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        catch (Exception ex)
        {
            WatchError?.Invoke(ex);
        }
    }

    private void StopCoreLocked()
    {
        _isWatching = false;
        _watchingParentForDirCreation = false;

        DisposeWatcherLocked();

        if (_debounceTimer is not null)
        {
            _debounceTimer.Dispose();
            _debounceTimer = null;
        }

        if (_watchCts is not null)
        {
            _watchCts.Cancel();
            _watchCts.Dispose();
            _watchCts = null;
        }
    }

    private void DisposeWatcherLocked()
    {
        if (_watcher is null)
        {
            return;
        }

        _watcher.EnableRaisingEvents = false;
        _watcher.Changed -= OnFileSystemChanged;
        _watcher.Created -= OnFileSystemChanged;
        _watcher.Deleted -= OnFileSystemChanged;
        _watcher.Renamed -= OnFileSystemRenamed;
        _watcher.Error -= OnFileSystemError;
        _watcher.Dispose();
        _watcher = null;
    }
}
