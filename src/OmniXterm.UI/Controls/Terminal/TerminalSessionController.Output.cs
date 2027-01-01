using System.Diagnostics;
using Avalonia.Threading;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.UI.Controls.Terminal;

public sealed partial class TerminalSessionController
{
    public async Task StartLoggingAsync(ISessionLogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        if (Volatile.Read(ref _disposed) != 0)
        {
            await logger.DisposeAsync().ConfigureAwait(false);
            throw new ObjectDisposedException(nameof(TerminalSessionController));
        }

        var nextPipe = new SessionLogPipe(logger);
        SessionLogPipe? previous = Interlocked.Exchange(ref _logPipe, nextPipe);
        if (previous is not null)
        {
            await previous.DisposeAsync().ConfigureAwait(false);
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _logPipe, null, nextPipe), nextPipe))
            {
                await nextPipe.DisposeAsync().ConfigureAwait(false);
            }

            throw new ObjectDisposedException(nameof(TerminalSessionController));
        }

        LoggingStateChanged?.Invoke(true, logger.FilePath);
    }

    public async Task StopLoggingAsync()
    {
        SessionLogPipe? pipe = Interlocked.Exchange(ref _logPipe, null);
        if (pipe is null)
        {
            return;
        }

        await pipe.DisposeAsync().ConfigureAwait(false);
        if (Volatile.Read(ref _disposed) == 0)
        {
            LoggingStateChanged?.Invoke(false, null);
        }
    }

    public Task FlushLoggingAsync(CancellationToken ct = default)
    {
        SessionLogPipe? pipe = Volatile.Read(ref _logPipe);
        return pipe is not null ? pipe.FlushAsync(ct) : Task.CompletedTask;
    }

    private void OnPtyDataReceived(ReadOnlyMemory<byte> chunk)
    {
        if (Volatile.Read(ref _disposed) != 0 || chunk.IsEmpty)
        {
            return;
        }

        Volatile.Read(ref _logPipe)?.Enqueue(chunk.Span);
        _pendingOutput.Enqueue(chunk.ToArray());
        ScheduleUiDrain();
    }

    private void OnPtyExited(int exitCode)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                SessionExited?.Invoke(exitCode);
            }
        });
    }

    private void ScheduleUiDrain()
    {
        if (Interlocked.Exchange(ref _drainScheduled, 1) != 0)
        {
            return;
        }

        Dispatcher.UIThread.Post(DrainPendingOutputOnUiThread, DispatcherPriority.Render);
    }

    private void DrainPendingOutputOnUiThread()
    {
        Interlocked.Exchange(ref _drainScheduled, 0);
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        bool anyProcessed = false;
        lock (_bufferGate)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            int bytesProcessed = 0;
            while (bytesProcessed < MaxBytesPerUiDrain
                && Volatile.Read(ref _disposed) == 0
                && _pendingOutput.TryDequeue(out byte[]? chunk))
            {
                _parser.Feed(chunk);
                bytesProcessed += chunk.Length;
                anyProcessed = true;
            }
        }

        if (anyProcessed && Volatile.Read(ref _disposed) == 0)
        {
            OutputProcessed?.Invoke();
        }

        if (!_pendingOutput.IsEmpty && Volatile.Read(ref _disposed) == 0)
        {
            ScheduleUiDrain();
        }
    }

    private void UnsubscribeParserEvents()
    {
        _parser.TitleChanged -= OnParserTitleChanged;
        _parser.WorkingDirectoryChanged -= OnParserWorkingDirectoryChanged;
        _parser.ModeChanged -= OnParserModeChanged;
        _parser.BellRang -= OnParserBellRang;
        _parser.ResponseGenerated -= OnParserResponseGenerated;
    }

    private void DisposeLogPipeSync()
    {
        SessionLogPipe? pipe = Interlocked.Exchange(ref _logPipe, null);
        pipe?.DisposeSyncBestEffort();
    }

    private async Task DisposeLogPipeAsync()
    {
        SessionLogPipe? pipe = Interlocked.Exchange(ref _logPipe, null);
        if (pipe is not null)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void ClearPendingQueue()
    {
        while (_pendingOutput.TryDequeue(out _))
        {
        }
    }

    private void OnParserTitleChanged(string title)
    {
        Volatile.Write(ref _currentTitle, title);
        TitleChanged?.Invoke(title);
    }

    private void OnParserWorkingDirectoryChanged(string cwd) => WorkingDirectoryChanged?.Invoke(cwd);

    private void OnParserModeChanged(TerminalModeFlags mode, bool enabled)
    {
        if (mode == TerminalModeFlags.SynchronizedOutput)
        {
            SynchronizedOutputChanged?.Invoke(enabled);
        }
    }

    private void OnParserBellRang() => BellRang?.Invoke();

    private void OnParserResponseGenerated(ReadOnlyMemory<byte> response)
    {
        if (response.IsEmpty || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _ = SendParserResponseAsync(response.ToArray());
    }

    private async Task SendParserResponseAsync(byte[] payload)
    {
        try
        {
            await SendInputAsync(payload).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Debug.WriteLine("Terminal parser response write cancelled.");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed sending terminal parser response: {ex.Message}");
        }
    }
}
