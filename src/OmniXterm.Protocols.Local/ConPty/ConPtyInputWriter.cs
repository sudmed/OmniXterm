using Microsoft.Win32.SafeHandles;

namespace OmniXterm.Protocols.Local.ConPty;

internal sealed class ConPtyInputWriter : IAsyncDisposable
{
    private readonly object _sync = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();

    private TaskCompletionSource? _writersDrainedTcs;
    private int _activeWriters;
    private bool _disposing;
    private bool _disposed;

    public async ValueTask WriteAsync(
        ReadOnlyMemory<byte> data,
        Func<(SafeFileHandle? Handle, bool AddedRef)> acquireInputPipe,
        Func<bool> isRunning,
        CancellationToken ct)
    {
        if (!TryEnterWriter())
        {
            return;
        }

        try
        {
            using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeCts.Token);
            await _writeLock.WaitAsync(linkedCts.Token).ConfigureAwait(false);
            try
            {
                if (!isRunning() || IsDisposing())
                {
                    return;
                }

                await WriteToInputPipeAsync(data, acquireInputPipe, isRunning, linkedCts.Token).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }
        }
        catch (OperationCanceledException) when (_disposeCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            return;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            ct.ThrowIfCancellationRequested();
        }
        finally
        {
            ExitWriter();
        }
    }

    public void BeginDispose()
    {
        lock (_sync)
        {
            if (_disposing)
            {
                return;
            }

            _disposing = true;
            if (_activeWriters > 0)
            {
                _writersDrainedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        _disposeCts.Cancel();
    }

    public async ValueTask DisposeAsync()
    {
        BeginDispose();

        Task? drainTask;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            drainTask = _writersDrainedTcs?.Task;
        }

        if (drainTask is not null)
        {
            await drainTask.ConfigureAwait(false);
        }

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _writeLock.Dispose();
        _disposeCts.Dispose();
    }

    private static async Task WriteToInputPipeAsync(
        ReadOnlyMemory<byte> data,
        Func<(SafeFileHandle? Handle, bool AddedRef)> acquireInputPipe,
        Func<bool> isRunning,
        CancellationToken ct)
    {
        (SafeFileHandle? inputPipe, bool addedRef) = acquireInputPipe();
        if (inputPipe is null)
        {
            return;
        }

        try
        {
            await Task.Run(
                () => ConPtyPipeIo.WriteAll(inputPipe, data.Span, isRunning, ct),
                ct).ConfigureAwait(false);
        }
        finally
        {
            if (addedRef)
            {
                inputPipe.DangerousRelease();
            }
        }
    }

    private bool TryEnterWriter()
    {
        lock (_sync)
        {
            if (_disposing)
            {
                return false;
            }

            _activeWriters++;
            return true;
        }
    }

    private void ExitWriter()
    {
        TaskCompletionSource? drainTcs = null;
        lock (_sync)
        {
            _activeWriters--;
            if (_activeWriters == 0 && _disposing)
            {
                drainTcs = _writersDrainedTcs;
            }
        }

        drainTcs?.TrySetResult();
    }

    private bool IsDisposing()
    {
        lock (_sync)
        {
            return _disposing;
        }
    }
}
