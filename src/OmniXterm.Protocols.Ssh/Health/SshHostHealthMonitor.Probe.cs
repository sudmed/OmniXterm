using System.Diagnostics;
using OmniXterm.Contracts.Protocols;
using Renci.SshNet.Common;

namespace OmniXterm.Protocols.Ssh.Health;

public sealed partial class SshHostHealthMonitor
{
    private async Task RunPollingLoopAsync(TimeSpan pollInterval, CancellationToken loopCt)
    {
        while (!loopCt.IsCancellationRequested && Volatile.Read(ref _disposed) == 0)
        {
            (HostHealthSnapshot snapshot, bool stopPolling) = await ExecuteSingleProbeAsync(loopCt).ConfigureAwait(false);
            if (loopCt.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
            {
                break;
            }

            if (stopPolling)
            {
                Volatile.Write(ref _isEnabled, 0);
            }

            EmitSnapshot(snapshot);
            if (stopPolling)
            {
                break;
            }

            try
            {
                await Task.Delay(pollInterval, _timeProvider, loopCt).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task<(HostHealthSnapshot Snapshot, bool StopPolling)> ExecuteSingleProbeAsync(CancellationToken ct)
    {
        if (TryBuildShortCircuitSnapshot(out HostHealthSnapshot? blockedOrDown))
        {
            return (blockedOrDown!, true);
        }

        await _probeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (TryBuildShortCircuitSnapshot(out HostHealthSnapshot? rechecked))
            {
                return (rechecked!, true);
            }

            return await RunBoundedExecProbeLockedAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _probeGate.Release();
        }
    }

    private bool TryBuildShortCircuitSnapshot(out HostHealthSnapshot? snapshot)
    {
        if (IsPolicyBlocked())
        {
            snapshot = CreateSnapshot(HostHealthState.Disabled, "Disabled by Enterprise Policy.");
            StoreSnapshot(snapshot);
            return true;
        }

        if (!_transport.IsConnected)
        {
            _previousSample = null;
            snapshot = CreateSnapshot(HostHealthState.Disconnected, "SSH session disconnected.");
            StoreSnapshot(snapshot);
            return true;
        }

        snapshot = null;
        return false;
    }

    private async Task<(HostHealthSnapshot Snapshot, bool StopPolling)> RunBoundedExecProbeLockedAsync(CancellationToken ct)
    {
        long startTimestamp = _timeProvider.GetTimestamp();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_probeTimeout);

        try
        {
            SshExecResult result = await _transport.ExecuteCommandAsync(
                HostHealthProbeCommand.ReadOnlyPosixProbe,
                _probeTimeout,
                _maxOutputBytes,
                timeoutCts.Token).ConfigureAwait(false);

            return ProcessProbeResultLocked(result, startTimestamp);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return (LatestSnapshot ?? CreateSnapshot(HostHealthState.Disabled, "Health probe cancelled."), true);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            return HandleProbeTimeout();
        }
        catch (Exception ex)
        {
            return HandleProbeExceptionLocked(ex);
        }
    }

    private (HostHealthSnapshot Snapshot, bool StopPolling) ProcessProbeResultLocked(
        SshExecResult result,
        long startTimestamp)
    {
        DateTimeOffset capturedUtc = _timeProvider.GetUtcNow();
        double latencyMs = _timeProvider.GetElapsedTime(startTimestamp).TotalMilliseconds;

        bool parsed = HostHealthProbeParser.TryParse(
            result,
            capturedUtc,
            latencyMs,
            _sessionId,
            _hostDisplayName,
            _tags,
            _previousSample,
            out HostHealthSnapshot snapshot,
            out HostHealthSampleState? nextSample);

        if (parsed)
        {
            _previousSample = nextSample;
            Volatile.Write(ref _hasEverSucceeded, 1);
            Volatile.Write(ref _consecutiveTimeouts, 0);
            StoreSnapshot(snapshot);
            return (snapshot, false);
        }

        _previousSample = null;
        StoreSnapshot(snapshot);
        return (snapshot, true);
    }

    private (HostHealthSnapshot Snapshot, bool StopPolling) HandleProbeExceptionLocked(Exception ex)
    {
        _previousSample = null;
        if (ex is SshException or NotSupportedException)
        {
            HostHealthSnapshot unsupported = CreateSnapshot(
                HostHealthState.Unsupported,
                $"SSH exec probe rejected ({ex.Message}); health polling paused.");
            StoreSnapshot(unsupported);
            return (unsupported, true);
        }

        Debug.WriteLine($"Host health probe error for '{_hostDisplayName}': {ex.Message}");
        HostHealthState state = _transport.IsConnected ? HostHealthState.Unsupported : HostHealthState.Disconnected;
        HostHealthSnapshot failure = CreateSnapshot(state, ex.Message);
        StoreSnapshot(failure);
        return (failure, true);
    }

    private (HostHealthSnapshot Snapshot, bool StopPolling) HandleProbeTimeout()
    {
        int timeouts = Interlocked.Increment(ref _consecutiveTimeouts);
        if (Volatile.Read(ref _hasEverSucceeded) == 0 || timeouts >= MaxConsecutiveTimeoutsAfterHealthy)
        {
            _previousSample = null;
            HostHealthSnapshot unsupported = CreateSnapshot(
                HostHealthState.Unsupported,
                "Health probe timed out (<= 2s limit); polling paused.");
            StoreSnapshot(unsupported);
            return (unsupported, true);
        }

        HostHealthSnapshot warning = CreateSnapshot(
            HostHealthState.Warning,
            "Health probe timed out (<= 2s limit); retrying next cycle.");
        StoreSnapshot(warning);
        return (warning, false);
    }

    private void OnTransportConnectionStateChanged(bool isConnected, string? reason)
    {
        if (isConnected || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        Volatile.Write(ref _isEnabled, 0);
        _previousSample = null;
        CancellationTokenSource? cts = Volatile.Read(ref _loopCts);
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException ex)
            {
                Debug.WriteLine($"Health monitor CTS already disposed on disconnect: {ex.Message}");
            }
        }

        HostHealthSnapshot disconnected = CreateSnapshot(
            HostHealthState.Disconnected,
            string.IsNullOrWhiteSpace(reason) ? "SSH session disconnected." : reason);
        StoreSnapshot(disconnected);
        EmitSnapshot(disconnected);
    }

    private void SubscribeConnectionState()
    {
        if (Interlocked.Exchange(ref _connectionSubscribed, 1) == 0)
        {
            _transport.ConnectionStateChanged += OnTransportConnectionStateChanged;
        }
    }

    private void UnsubscribeConnectionState()
    {
        if (Interlocked.Exchange(ref _connectionSubscribed, 0) != 0)
        {
            _transport.ConnectionStateChanged -= OnTransportConnectionStateChanged;
        }
    }
}
