using System.Diagnostics;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;
using OmniXterm.Protocols.Ssh.Health;

namespace OmniXterm.UI.ViewModels.Health;

public sealed class HostHealthSessionEntry
{
    internal HostHealthSessionEntry(
        string sessionId,
        string hostDisplayName,
        string endpointLabel,
        IReadOnlyList<string> tags,
        IHostHealthMonitor monitor,
        Action<HostHealthSnapshot> snapshotHandler,
        Action? focusSessionAction)
    {
        SessionId = sessionId;
        HostDisplayName = hostDisplayName;
        EndpointLabel = endpointLabel;
        Tags = tags;
        Monitor = monitor;
        SnapshotHandler = snapshotHandler;
        FocusSessionAction = focusSessionAction;
    }

    public string SessionId { get; }

    public string HostDisplayName { get; }

    public string EndpointLabel { get; }

    public IReadOnlyList<string> Tags { get; }

    public IHostHealthMonitor Monitor { get; }

    internal Action<HostHealthSnapshot> SnapshotHandler { get; }

    public Action? FocusSessionAction { get; internal set; }

    public bool IsOptedIn { get; internal set; }

    public HostHealthSnapshot? LatestSnapshot { get; internal set; }
}

public sealed class HostHealthFleetRegistry : IAsyncDisposable
{
    private readonly IHostHealthMonitorFactory _monitorFactory;
    private readonly IPolicyService _policyService;
    private readonly TimeSpan _defaultPollInterval;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, HostHealthSessionEntry> _entries = new(StringComparer.Ordinal);
    private int _disposed;

    public HostHealthFleetRegistry(
        IHostHealthMonitorFactory monitorFactory,
        IPolicyService policyService,
        TimeSpan? defaultPollInterval = null)
    {
        ArgumentNullException.ThrowIfNull(monitorFactory);
        ArgumentNullException.ThrowIfNull(policyService);

        _monitorFactory = monitorFactory;
        _policyService = policyService;
        _defaultPollInterval = defaultPollInterval ?? HostHealthProbeCommand.DefaultPollInterval;
    }

    public bool IsPolicyDisabled => _policyService.Current.DisableHostHealthProbes;

    public event Action? SessionsChanged;

    public event Action<HostHealthSnapshot>? SnapshotUpdated;

    public HostHealthSessionEntry RegisterSession(
        string sessionId,
        string hostDisplayName,
        string endpointLabel,
        IReadOnlyList<string>? tags,
        ISshTransport transport,
        Action? focusSessionAction = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(hostDisplayName);
        ArgumentNullException.ThrowIfNull(transport);

        IReadOnlyList<string> safeTags = tags is { Count: > 0 } ? tags.ToArray() : Array.Empty<string>();
        IHostHealthMonitor monitor = _monitorFactory.Create(sessionId, hostDisplayName, transport, safeTags);
        HostHealthSessionEntry? replaced = null;

        Action<HostHealthSnapshot> handler = snapshot => OnMonitorSnapshotUpdated(sessionId, snapshot);
        monitor.SnapshotUpdated += handler;

        var entry = new HostHealthSessionEntry(
            sessionId,
            hostDisplayName,
            endpointLabel,
            safeTags,
            monitor,
            handler,
            focusSessionAction);

        lock (_gate)
        {
            if (_entries.TryGetValue(sessionId, out HostHealthSessionEntry? existing))
            {
                replaced = existing;
            }

            _entries[sessionId] = entry;
        }

        if (replaced is not null)
        {
            _ = DisposeEntrySafelyAsync(replaced);
        }

        SessionsChanged?.Invoke();
        return entry;
    }

    public void UpdateFocusAction(string sessionId, Action? focusSessionAction)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(sessionId, out HostHealthSessionEntry? entry))
            {
                entry.FocusSessionAction = focusSessionAction;
            }
        }
    }

    public bool TryGetSession(string sessionId, out HostHealthSessionEntry? entry)
    {
        lock (_gate)
        {
            return _entries.TryGetValue(sessionId, out entry);
        }
    }

    public IReadOnlyList<HostHealthSessionEntry> GetAllSessions()
    {
        lock (_gate)
        {
            return _entries.Values.ToArray();
        }
    }

    public async Task<bool> EnableSessionAsync(string sessionId, TimeSpan? pollInterval = null, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return false;
        }

        if (!TryGetSession(sessionId, out HostHealthSessionEntry? entry) || entry is null)
        {
            return false;
        }

        if (IsPolicyDisabled)
        {
            entry.IsOptedIn = false;
            await entry.Monitor.StopAsync(ct).ConfigureAwait(false);
            SessionsChanged?.Invoke();
            return false;
        }

        entry.IsOptedIn = true;
        SessionsChanged?.Invoke();
        await entry.Monitor.StartAsync(pollInterval ?? _defaultPollInterval, ct).ConfigureAwait(false);
        return entry.Monitor.IsEnabled;
    }

    public async Task DisableSessionAsync(string sessionId, CancellationToken ct = default)
    {
        if (!TryGetSession(sessionId, out HostHealthSessionEntry? entry) || entry is null)
        {
            return;
        }

        entry.IsOptedIn = false;
        await entry.Monitor.StopAsync(ct).ConfigureAwait(false);
        SessionsChanged?.Invoke();
    }

    public async Task RefreshSessionAsync(string sessionId, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0 || IsPolicyDisabled)
        {
            return;
        }

        if (!TryGetSession(sessionId, out HostHealthSessionEntry? entry) || entry is null || !entry.IsOptedIn)
        {
            return;
        }

        await entry.Monitor.RefreshNowAsync(ct).ConfigureAwait(false);
    }

    public async Task RefreshAllEnabledAsync(CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0 || IsPolicyDisabled)
        {
            return;
        }

        HostHealthSessionEntry[] targets = GetAllSessions().Where(static e => e.IsOptedIn).ToArray();
        foreach (HostHealthSessionEntry entry in targets)
        {
            if (ct.IsCancellationRequested)
            {
                break;
            }

            try
            {
                await entry.Monitor.RefreshNowAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Fleet health refresh failed for '{entry.HostDisplayName}': {ex.Message}");
            }
        }
    }

    public async Task UnregisterSessionAsync(string sessionId)
    {
        HostHealthSessionEntry? removed = null;
        lock (_gate)
        {
            if (_entries.Remove(sessionId, out HostHealthSessionEntry? found))
            {
                removed = found;
            }
        }

        if (removed is null)
        {
            return;
        }

        await DisposeEntrySafelyAsync(removed).ConfigureAwait(false);
        SessionsChanged?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        HostHealthSessionEntry[] all;
        lock (_gate)
        {
            all = _entries.Values.ToArray();
            _entries.Clear();
        }

        foreach (HostHealthSessionEntry entry in all)
        {
            await DisposeEntrySafelyAsync(entry).ConfigureAwait(false);
        }
    }

    private void OnMonitorSnapshotUpdated(string sessionId, HostHealthSnapshot snapshot)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(sessionId, out HostHealthSessionEntry? entry))
            {
                entry.LatestSnapshot = snapshot;
                if (snapshot.State is HostHealthState.Disabled)
                {
                    entry.IsOptedIn = false;
                }
            }
        }

        SnapshotUpdated?.Invoke(snapshot);
    }

    private static async Task DisposeEntrySafelyAsync(HostHealthSessionEntry entry)
    {
        entry.Monitor.SnapshotUpdated -= entry.SnapshotHandler;
        try
        {
            await entry.Monitor.StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Ignoring host health stop error during cleanup: {ex.Message}");
        }

        try
        {
            await entry.Monitor.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Ignoring host health dispose error during cleanup: {ex.Message}");
        }
    }
}
