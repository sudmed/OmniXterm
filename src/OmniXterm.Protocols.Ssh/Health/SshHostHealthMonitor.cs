using System.Diagnostics;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;

namespace OmniXterm.Protocols.Ssh.Health;

public sealed partial class SshHostHealthMonitor : IHostHealthMonitor
{
    private const int MaxConsecutiveTimeoutsAfterHealthy = 3;

    private readonly string _sessionId;
    private readonly string _hostDisplayName;
    private readonly ISshTransport _transport;
    private readonly IPolicyService? _policyService;
    private readonly IReadOnlyList<string>? _tags;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _probeTimeout;
    private readonly int _maxOutputBytes;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly SemaphoreSlim _probeGate = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();

    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private HostHealthSampleState? _previousSample;
    private HostHealthSnapshot? _latestSnapshot;
    private int _activeOperations = 1;
    private int _isEnabled;
    private int _connectionSubscribed;
    private int _hasEverSucceeded;
    private int _consecutiveTimeouts;
    private int _disposed;

    public SshHostHealthMonitor(
        string sessionId,
        string hostDisplayName,
        ISshTransport transport,
        IPolicyService? policyService = null,
        IReadOnlyList<string>? tags = null,
        TimeProvider? timeProvider = null,
        TimeSpan? probeTimeout = null,
        int maxOutputBytes = HostHealthProbeCommand.MaxOutputBytesCap)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(hostDisplayName);
        ArgumentNullException.ThrowIfNull(transport);

        _sessionId = sessionId;
        _hostDisplayName = hostDisplayName;
        _transport = transport;
        _policyService = policyService;
        _tags = tags is { Count: > 0 } ? tags.ToArray() : null;
        _timeProvider = timeProvider ?? TimeProvider.System;

        TimeSpan effectiveTimeout = probeTimeout ?? HostHealthProbeCommand.MaxProbeTimeout;
        if (effectiveTimeout <= TimeSpan.Zero || effectiveTimeout > HostHealthProbeCommand.MaxProbeTimeout)
        {
            effectiveTimeout = HostHealthProbeCommand.MaxProbeTimeout;
        }

        _probeTimeout = effectiveTimeout;
        _maxOutputBytes = Math.Clamp(maxOutputBytes, 1, HostHealthProbeCommand.MaxOutputBytesCap);
    }

    public bool IsEnabled => Volatile.Read(ref _isEnabled) != 0 && Volatile.Read(ref _disposed) == 0;

    public HostHealthSnapshot? LatestSnapshot => Volatile.Read(ref _latestSnapshot);

    public event Action<HostHealthSnapshot>? SnapshotUpdated;

    public async Task StartAsync(TimeSpan pollInterval, CancellationToken ct = default)
    {
        if (!TryEnterOperation())
        {
            throw new ObjectDisposedException(nameof(SshHostHealthMonitor));
        }

        HostHealthSnapshot? immediateSnapshot = null;
        try
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeCts.Token);
            await _lifecycleGate.WaitAsync(linkedCts.Token).ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return;
                }

                immediateSnapshot = await StartLockedAsync(pollInterval).ConfigureAwait(false);
            }
            finally
            {
                _lifecycleGate.Release();
            }
        }
        catch (OperationCanceledException) when (_disposeCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            ExitOperation();
        }

        if (immediateSnapshot is not null)
        {
            EmitSnapshot(immediateSnapshot);
        }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        if (!TryEnterOperation())
        {
            return;
        }

        HostHealthSnapshot? disabledSnapshot = null;
        try
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeCts.Token);
            await _lifecycleGate.WaitAsync(linkedCts.Token).ConfigureAwait(false);
            try
            {
                bool wasActive = Volatile.Read(ref _isEnabled) != 0 || _loopTask is not null;
                await StopLoopLockedAsync().ConfigureAwait(false);
                UnsubscribeConnectionState();
                _previousSample = null;
                if (wasActive && Volatile.Read(ref _disposed) == 0)
                {
                    disabledSnapshot = CreateSnapshot(HostHealthState.Disabled, "Host health monitoring stopped.");
                    StoreSnapshot(disabledSnapshot);
                }
            }
            finally
            {
                _lifecycleGate.Release();
            }
        }
        catch (OperationCanceledException) when (_disposeCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            ExitOperation();
        }

        if (disabledSnapshot is not null)
        {
            EmitSnapshot(disabledSnapshot);
        }
    }

    public async Task RefreshNowAsync(CancellationToken ct = default)
    {
        if (!TryEnterOperation())
        {
            throw new ObjectDisposedException(nameof(SshHostHealthMonitor));
        }

        try
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeCts.Token);
            (HostHealthSnapshot snapshot, _) = await ExecuteSingleProbeAsync(linkedCts.Token).ConfigureAwait(false);
            EmitSnapshot(snapshot);
        }
        catch (OperationCanceledException) when (_disposeCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            Debug.WriteLine($"Host health refresh cancelled cleanly during monitor disposal for '{_hostDisplayName}'.");
        }
        finally
        {
            ExitOperation();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        UnsubscribeConnectionState();
        await _disposeCts.CancelAsync().ConfigureAwait(false);

        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopLoopLockedAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }

        // Drain any concurrent RefreshNowAsync holding _probeGate before releasing monitor lifetime ref.
        await _probeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            _previousSample = null;
        }
        finally
        {
            _probeGate.Release();
        }

        ExitOperation();
    }

    private async Task<HostHealthSnapshot> StartLockedAsync(TimeSpan pollInterval)
    {
        await StopLoopLockedAsync().ConfigureAwait(false);

        if (IsPolicyBlocked())
        {
            HostHealthSnapshot blocked = CreateSnapshot(HostHealthState.Disabled, "Disabled by Enterprise Policy.");
            StoreSnapshot(blocked);
            return blocked;
        }

        if (!_transport.IsConnected)
        {
            HostHealthSnapshot down = CreateSnapshot(HostHealthState.Disconnected, "SSH session is not connected.");
            StoreSnapshot(down);
            return down;
        }

        TimeSpan clampedInterval = ClampPollInterval(pollInterval);
        SubscribeConnectionState();
        Volatile.Write(ref _consecutiveTimeouts, 0);
        Volatile.Write(ref _isEnabled, 1);

        HostHealthSnapshot collecting = CreateSnapshot(HostHealthState.Collecting, "Collecting initial host health sample...");
        StoreSnapshot(collecting);

        var cts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
        _loopCts = cts;
        _loopTask = Task.Run(() => RunPollingLoopAsync(clampedInterval, cts.Token), CancellationToken.None);
        return collecting;
    }

    private async Task StopLoopLockedAsync()
    {
        Volatile.Write(ref _isEnabled, 0);
        CancellationTokenSource? cts = Interlocked.Exchange(ref _loopCts, null);
        Task? loopTask = Interlocked.Exchange(ref _loopTask, null);

        if (cts is not null)
        {
            try
            {
                await cts.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException ex)
            {
                Debug.WriteLine($"Health monitor CTS already disposed: {ex.Message}");
            }
        }

        if (loopTask is not null)
        {
            try
            {
                await loopTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Debug.WriteLine("Host health polling loop cancelled cleanly.");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Ignoring host health loop error during stop: {ex.Message}");
            }
        }

        cts?.Dispose();
    }

    private bool TryEnterOperation()
    {
        while (true)
        {
            int current = Volatile.Read(ref _activeOperations);
            if (current <= 0 || Volatile.Read(ref _disposed) != 0)
            {
                return false;
            }

            if (Interlocked.CompareExchange(ref _activeOperations, current + 1, current) == current)
            {
                return true;
            }
        }
    }

    private void ExitOperation()
    {
        if (Interlocked.Decrement(ref _activeOperations) == 0)
        {
            _lifecycleGate.Dispose();
            _probeGate.Dispose();
            _disposeCts.Dispose();
        }
    }

    private bool IsPolicyBlocked() => _policyService?.Current.DisableHostHealthProbes == true;

    private void StoreSnapshot(HostHealthSnapshot snapshot) =>
        Volatile.Write(ref _latestSnapshot, snapshot);

    private void EmitSnapshot(HostHealthSnapshot snapshot)
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            SnapshotUpdated?.Invoke(snapshot);
        }
    }

    private HostHealthSnapshot CreateSnapshot(HostHealthState state, string? detail) =>
        HostHealthProbeParser.CreateStateSnapshot(
            _sessionId,
            _hostDisplayName,
            state,
            _timeProvider.GetUtcNow(),
            _tags,
            detail);

    private static TimeSpan ClampPollInterval(TimeSpan requested) =>
        requested < HostHealthProbeCommand.MinPollInterval ? HostHealthProbeCommand.MinPollInterval
        : requested > HostHealthProbeCommand.MaxPollInterval ? HostHealthProbeCommand.MaxPollInterval
        : requested;
}
