using System.Diagnostics;
using System.Security.Cryptography;
using System.Threading.Channels;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.UI.Controls.Terminal;

internal sealed class SessionLogPipe : IAsyncDisposable
{
    private static readonly TimeSpan SyncDisposeTimeout = TimeSpan.FromSeconds(2);

    private readonly ISessionLogger _logger;
    private readonly Channel<LogWorkItem> _channel;
    private readonly Task _pumpTask;
    private int _disposed;

    public SessionLogPipe(ISessionLogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        _channel = Channel.CreateUnbounded<LogWorkItem>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });
        _pumpTask = Task.Run(PumpAsync);
    }

    public ISessionLogger Logger => _logger;

    public void Enqueue(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        byte[] copy = data.ToArray();
        if (!_channel.Writer.TryWrite(new LogWorkItem(copy, null)))
        {
            CryptographicOperations.ZeroMemory(copy);
        }
    }

    public async Task FlushAsync(CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_channel.Writer.TryWrite(new LogWorkItem(null, tcs)))
        {
            await _pumpTask.WaitAsync(ct).ConfigureAwait(false);
            return;
        }

        await tcs.Task.WaitAsync(ct).ConfigureAwait(false);
    }

    public void DisposeSyncBestEffort()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _channel.Writer.TryComplete();
        try
        {
            Task.Run(DisposePumpAndLoggerCoreAsync).Wait(SyncDisposeTimeout);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error disposing session log pipe during sync cleanup: {ex.Message}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _channel.Writer.TryComplete();
        await DisposePumpAndLoggerCoreAsync().ConfigureAwait(false);
    }

    private async Task DisposePumpAndLoggerCoreAsync()
    {
        try
        {
            await _pumpTask.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error draining session log pipe: {ex.Message}");
        }

        try
        {
            await _logger.FlushAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error flushing session logger on dispose: {ex.Message}");
        }
        finally
        {
            await _logger.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task PumpAsync()
    {
        try
        {
            while (await _channel.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (_channel.Reader.TryRead(out LogWorkItem item))
                {
                    await ProcessWorkItemAsync(item).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Session log pump terminated unexpectedly: {ex.Message}");
        }
    }

    private async Task ProcessWorkItemAsync(LogWorkItem item)
    {
        try
        {
            if (item.Data is not null)
            {
                try
                {
                    await _logger.WriteAsync(item.Data).ConfigureAwait(false);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(item.Data);
                }
            }
            else if (item.FlushCompletion is not null)
            {
                await _logger.FlushAsync().ConfigureAwait(false);
                item.FlushCompletion.TrySetResult();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Session log write/flush failed: {ex.Message}");
            item.FlushCompletion?.TrySetException(ex);
        }
    }

    private readonly record struct LogWorkItem(byte[]? Data, TaskCompletionSource? FlushCompletion);
}
