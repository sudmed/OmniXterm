using System.Diagnostics;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Pool;

namespace OmniXterm.Protocols.Ssh;

public sealed partial class SshNetTransport
{
    public async Task CancelReconnectAsync()
    {
        CancellationTokenSource? loopCts = Volatile.Read(ref _reconnectLoopCts);
        if (loopCts is not null)
        {
            try
            {
                await loopCts.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException ex)
            {
                Debug.WriteLine($"Reconnect loop CTS already disposed: {ex.Message}");
            }
        }

        Task? loopTask = Volatile.Read(ref _reconnectLoopTask);
        if (loopTask is not null)
        {
            try
            {
                await loopTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Debug.WriteLine("SSH reconnect loop cancelled.");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"SSH reconnect loop ended with error: {ex.Message}");
            }
        }
    }

    public Task RetryReconnectNowAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Volatile.Read(ref _retryNowSignal)?.TrySetResult(true);
        return Task.CompletedTask;
    }

    internal void HandleUnexpectedDisconnect(string reason)
    {
        if (Volatile.Read(ref _intentionalClose) != 0 || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        // Zero-Replay Invariant: invalidate outbound generation immediately before notifying listeners.
        CancelGenerationWrites();

        SshSessionLease? deadLease = Volatile.Read(ref _lease);
        if (deadLease is not null)
        {
            _pool.EvictDisconnected(deadLease.Session);
        }

        HardDisconnected?.Invoke(reason);
        ConnectionStateChanged?.Invoke(false, reason);
        ReconnectStateChanged?.Invoke(new SshReconnectEventArgs(SshReconnectState.Disconnected, 0, null, reason));
        EmitStatusBanner($"\r\n\x1b[33m--- Connection lost ({reason}). Reconnecting... ---\x1b[0m\r\n");

        StartReconnectLoop(reason);
    }

    private void OnPooledSessionDisconnected(string reason) => HandleUnexpectedDisconnect(reason);

    private void StartReconnectLoop(string initialReason)
    {
        var nextCts = new CancellationTokenSource();
        CancellationTokenSource? existing = Interlocked.CompareExchange(ref _reconnectLoopCts, nextCts, null);
        if (existing is not null)
        {
            nextCts.Dispose();
            return;
        }

        Task loopTask = RunReconnectLoopAsync(initialReason, nextCts);
        Volatile.Write(ref _reconnectLoopTask, loopTask);
    }

    private async Task RunReconnectLoopAsync(string initialReason, CancellationTokenSource ownCts)
    {
        CancellationToken ct = ownCts.Token;
        int attempt = 0;
        string lastReason = initialReason;

        try
        {
            while (!ct.IsCancellationRequested && Volatile.Read(ref _intentionalClose) == 0 && Volatile.Read(ref _disposed) == 0)
            {
                if (!TryScheduleReconnectAttempt(++attempt, lastReason, out TimeSpan delay))
                {
                    return;
                }

                if (!await DelayOrRetryNowAsync(delay, ct).ConfigureAwait(false))
                {
                    break;
                }

                (bool connected, bool cancelled, string? error) = await ExecuteReconnectAttemptAsync(attempt, ct).ConfigureAwait(false);
                if (connected)
                {
                    return;
                }

                if (cancelled)
                {
                    break;
                }

                lastReason = error ?? lastReason;
            }

            if (Volatile.Read(ref _disposed) == 0)
            {
                ReconnectStateChanged?.Invoke(new SshReconnectEventArgs(SshReconnectState.Canceled, attempt, null, "Reconnect cancelled."));
            }
        }
        finally
        {
            Interlocked.CompareExchange(ref _reconnectLoopCts, null, ownCts);
            Volatile.Write(ref _reconnectLoopTask, null);
            ownCts.Dispose();
        }
    }

    private bool TryScheduleReconnectAttempt(int attempt, string lastReason, out TimeSpan delay)
    {
        if (!_reconnectPolicy.ShouldRetry(attempt))
        {
            ReconnectStateChanged?.Invoke(new SshReconnectEventArgs(SshReconnectState.Failed, attempt - 1, null, lastReason));
            EmitStatusBanner("\r\n\x1b[31m--- Reconnect failed: maximum attempts reached. ---\x1b[0m\r\n");
            delay = TimeSpan.Zero;
            return false;
        }

        delay = _reconnectPolicy.ComputeDelay(attempt);
        ReconnectStateChanged?.Invoke(new SshReconnectEventArgs(SshReconnectState.Reconnecting, attempt, delay, lastReason));
        EmitStatusBanner($"\x1b[90m[Reconnect attempt {attempt} in {delay.TotalSeconds:0.#}s...]\x1b[0m\r\n");
        return true;
    }

    private async Task<(bool Connected, bool Cancelled, string? Error)> ExecuteReconnectAttemptAsync(int attempt, CancellationToken ct)
    {
        try
        {
            if (await TryReconnectOnceAsync(ct).ConfigureAwait(false))
            {
                EmitStatusBanner("\r\n\x1b[32m--- Reconnected ---\x1b[0m\r\n");
                ConnectionStateChanged?.Invoke(true, null);
                ReconnectStateChanged?.Invoke(new SshReconnectEventArgs(SshReconnectState.Connected, attempt, null, null));
                return (true, false, null);
            }

            return (false, false, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return (false, true, null);
        }
        catch (Exception ex)
        {
            EmitStatusBanner($"\x1b[33m[Reconnect attempt {attempt} failed: {ex.Message}]\x1b[0m\r\n");
            return (false, false, ex.Message);
        }
    }

    private async Task<bool> TryReconnectOnceAsync(CancellationToken ct)
    {
        if (_options is null || _hostKeyVerifier is null || _interactivePrompt is null)
        {
            return false;
        }

        SshSessionLease newLease = await _pool.AcquireLeaseAsync(
            _options,
            _hostKeyVerifier,
            _interactivePrompt,
            _proxyCommandConsentCallback,
            forceNewConnection: true,
            ct).ConfigureAwait(false);

        return await EnterLifecycleGateAndSwapLeaseAsync(
            newLease,
            token => SwapLeaseLockedAsync(newLease, token),
            ct).ConfigureAwait(false);
    }

    internal async Task<bool> EnterLifecycleGateAndSwapLeaseAsync(
        IAsyncDisposable acquiredLease,
        Func<CancellationToken, Task<bool>> swapLockedAsync,
        CancellationToken ct)
    {
        try
        {
            await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            await acquiredLease.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        try
        {
            return await swapLockedAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async Task<bool> SwapLeaseLockedAsync(SshSessionLease newLease, CancellationToken ct)
    {
        bool attached = false;
        try
        {
            if (Volatile.Read(ref _intentionalClose) != 0 || Volatile.Read(ref _disposed) != 0)
            {
                await newLease.DisposeAsync().ConfigureAwait(false);
                return false;
            }

            await DetachShellLockedAsync().ConfigureAwait(false);
            await AttachLeaseLockedAsync(newLease).ConfigureAwait(false);
            attached = true;

            if (Volatile.Read(ref _shellStarted) != 0)
            {
                await OpenShellChannelLockedAsync(ct).ConfigureAwait(false);
            }

            return true;
        }
        catch
        {
            if (attached)
            {
                await DetachLeaseLockedAsync().ConfigureAwait(false);
            }
            else
            {
                await newLease.DisposeAsync().ConfigureAwait(false);
            }

            throw;
        }
    }

    private async Task<bool> DelayOrRetryNowAsync(TimeSpan delay, CancellationToken ct)
    {
        var signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Volatile.Write(ref _retryNowSignal, signal);
        try
        {
            Task delayTask = Task.Delay(delay, ct);
            Task completed = await Task.WhenAny(delayTask, signal.Task).ConfigureAwait(false);
            if (completed == delayTask)
            {
                await delayTask.ConfigureAwait(false);
            }

            return !ct.IsCancellationRequested;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            Interlocked.CompareExchange(ref _retryNowSignal, null, signal);
        }
    }

    private void CancelGenerationWrites()
    {
        Interlocked.Increment(ref _connectionGeneration);
        CancellationTokenSource current = Volatile.Read(ref _generationCts);
        try
        {
            current.Cancel();
        }
        catch (ObjectDisposedException ex)
        {
            Debug.WriteLine($"Generation CTS already disposed: {ex.Message}");
        }
    }

    private void ResetGenerationCts()
    {
        var next = new CancellationTokenSource();
        CancellationTokenSource previous = Interlocked.Exchange(ref _generationCts, next);
        previous.Dispose();
        Interlocked.Increment(ref _connectionGeneration);
    }
}
