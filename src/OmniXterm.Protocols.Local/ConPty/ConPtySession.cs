using System.ComponentModel;
using System.Runtime.InteropServices;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Protocols.Local.ConPty;

public sealed class ConPtySession : IPtySession
{
    private enum SessionLifecycleState { NotStarted, Starting, Started, Disposing, Disposed }

    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(2);

    private readonly PtyOptions _options;
    private readonly object _lifecycleLock = new();
    private readonly ConPtyInputWriter _writer = new();
    private readonly ConPtySessionState _state = new();

    private Task? _readLoopTask;
    private Task? _exitHandlerTask;
    private Task? _shutdownTask;

    private SessionLifecycleState _lifecycleState;
    private volatile bool _isRunning;
    private int? _processId;
    private int? _exitCode;
    private int _exitedRaised;

    public ConPtySession(PtyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        SessionId = Guid.NewGuid().ToString("N");
    }

    public string SessionId { get; }
    public bool IsRunning => _isRunning;
    public int? ProcessId => _processId;
    public int? ExitCode => _exitCode;

    public event Action<ReadOnlyMemory<byte>>? DataReceived;
    public event Action<int>? Exited;

    public Task StartAsync(int columns, int rows, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ConPtyPipeIo.ValidateDimensions(columns, rows);
        ct.ThrowIfCancellationRequested();

        lock (_lifecycleLock)
        {
            ThrowIfDisposedLocked();
            if (_lifecycleState != SessionLifecycleState.NotStarted)
            {
                throw new InvalidOperationException("ConPTY session has already been started.");
            }

            _lifecycleState = SessionLifecycleState.Starting;
        }

        ConPtyLaunchResult? launched = null;
        bool attached = false;
        try
        {
            launched = ConPtyProcessLauncher.Launch(_options, (short)columns, (short)rows);
            AttachLaunchedSession(launched, ref attached);
            return Task.CompletedTask;
        }
        catch
        {
            CleanupFailedStart(launched, attached);
            throw;
        }
    }

    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        EnsureStarted();
        if (data.IsEmpty || !_isRunning)
        {
            return ValueTask.CompletedTask;
        }

        return _writer.WriteAsync(data, _state.AcquireInputPipe, () => _isRunning, ct);
    }

    public Task ResizeAsync(int columns, int rows, CancellationToken ct = default)
    {
        EnsureStarted();
        ConPtyPipeIo.ValidateDimensions(columns, rows);
        ct.ThrowIfCancellationRequested();

        (SafePseudoConsoleHandle? handle, bool addedRef) = _state.AcquirePseudoConsole(_isRunning);
        if (handle is null)
        {
            return Task.CompletedTask;
        }

        try
        {
            int hr = NativeMethods.ResizePseudoConsole(handle, new Coord((short)columns, (short)rows));
            if (hr != 0 && _isRunning)
            {
                throw Marshal.GetExceptionForHR(hr)
                    ?? new Win32Exception(Marshal.GetLastWin32Error(), $"ResizePseudoConsole failed with HRESULT 0x{hr:X8}.");
            }
        }
        finally
        {
            if (addedRef)
            {
                handle.DangerousRelease();
            }
        }

        return Task.CompletedTask;
    }

    public async Task TerminateAsync(CancellationToken ct = default)
    {
        lock (_lifecycleLock)
        {
            ThrowIfDisposedLocked();
            if (_lifecycleState != SessionLifecycleState.Started)
            {
                return;
            }
        }

        ct.ThrowIfCancellationRequested();
        await EnsureShutdownAsync(terminateProcess: true).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        bool wasStarted;
        lock (_lifecycleLock)
        {
            if (_lifecycleState >= SessionLifecycleState.Disposing)
            {
                return;
            }

            wasStarted = _lifecycleState == SessionLifecycleState.Started;
            _lifecycleState = SessionLifecycleState.Disposing;
        }

        _writer.BeginDispose();

        try
        {
            await AwaitShutdownAndExitHandlerAsync(wasStarted).ConfigureAwait(false);
        }
        finally
        {
            await CompleteDisposalAsync().ConfigureAwait(false);
        }
    }

    private async Task AwaitShutdownAndExitHandlerAsync(bool wasStarted)
    {
        if (wasStarted)
        {
            await EnsureShutdownAsync(terminateProcess: true).ConfigureAwait(false);
        }

        Task? exitTask;
        lock (_lifecycleLock)
        {
            exitTask = _exitHandlerTask;
        }

        if (exitTask is not null)
        {
            await exitTask.ConfigureAwait(false);
        }
    }

    private async Task CompleteDisposalAsync()
    {
        _state.CloseInputPipe();
        _state.UnregisterExitWaitAndJoinReader();
        await _writer.DisposeAsync().ConfigureAwait(false);
        _state.Dispose();

        lock (_lifecycleLock)
        {
            _lifecycleState = SessionLifecycleState.Disposed;
        }
    }

    private void AttachLaunchedSession(ConPtyLaunchResult launched, ref bool attached)
    {
        lock (_lifecycleLock)
        {
            ThrowIfDisposedLocked();

            (Thread readThread, Task readTask) = CreateReaderThread();
            _state.Attach(launched, readThread, OnProcessExitedCallback);
            attached = true;

            _processId = launched.ProcessId;
            _readLoopTask = readTask;
            _isRunning = true;
            readThread.Start();
            _lifecycleState = SessionLifecycleState.Started;
        }
    }

    private void CleanupFailedStart(ConPtyLaunchResult? launched, bool attached)
    {
        if (attached)
        {
            _isRunning = false;
            _state.TerminateChildProcess();
            _state.UnregisterExitWaitAndJoinReader();
            _state.Dispose();
        }
        else
        {
            launched?.TerminateAndDispose();
        }

        lock (_lifecycleLock)
        {
            if (_lifecycleState == SessionLifecycleState.Starting)
            {
                _lifecycleState = SessionLifecycleState.NotStarted;
            }
        }
    }

    private (Thread Thread, Task Completion) CreateReaderThread()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                ConPtyPipeIo.ReadLoop(_state.AcquireOutputPipe, chunk => DataReceived?.Invoke(chunk));
            }
            finally
            {
                completion.TrySetResult();
            }
        })
        {
            IsBackground = true,
            Name = $"ConPty-Read-{SessionId[..8]}",
        };

        return (thread, completion.Task);
    }

    private void OnProcessExitedCallback(object? state, bool timedOut)
    {
        lock (_lifecycleLock)
        {
            if (_lifecycleState >= SessionLifecycleState.Disposing)
            {
                return;
            }

            _exitHandlerTask ??= Task.Run(() => EnsureShutdownAsync(terminateProcess: false));
        }
    }

    private Task EnsureShutdownAsync(bool terminateProcess)
    {
        if (terminateProcess)
        {
            _state.TerminateChildProcess();
        }

        lock (_lifecycleLock)
        {
            _shutdownTask ??= ShutdownCoreAsync(terminateProcess);
            return _shutdownTask;
        }
    }

    private async Task ShutdownCoreAsync(bool terminateProcess)
    {
        await Task.Yield();
        _state.CloseInputPipe();
        _state.ClosePseudoConsole();
        await DrainOutputReaderAsync().ConfigureAwait(false);

        int exitCode = _state.CaptureProcessExitCode(waitForExit: terminateProcess, _exitCode);
        _exitCode = exitCode;
        _isRunning = false;

        if (Interlocked.Exchange(ref _exitedRaised, 1) == 0)
        {
            Exited?.Invoke(exitCode);
        }
    }

    private async Task DrainOutputReaderAsync()
    {
        Task? readTask;
        lock (_lifecycleLock)
        {
            readTask = _readLoopTask;
        }

        if (readTask is null)
        {
            return;
        }

        Task completed = await Task.WhenAny(readTask, Task.Delay(DrainTimeout)).ConfigureAwait(false);
        if (completed == readTask)
        {
            await readTask.ConfigureAwait(false);
            return;
        }

        _state.CancelAndCloseOutputPipe();
        await Task.WhenAny(readTask, Task.Delay(DrainTimeout)).ConfigureAwait(false);
    }

    private void EnsureStarted()
    {
        lock (_lifecycleLock)
        {
            ThrowIfDisposedLocked();
            if (_lifecycleState != SessionLifecycleState.Started)
            {
                throw new InvalidOperationException("ConPTY session has not been started.");
            }
        }
    }

    private void ThrowIfDisposed()
    {
        lock (_lifecycleLock)
        {
            ThrowIfDisposedLocked();
        }
    }

    private void ThrowIfDisposedLocked()
        => ObjectDisposedException.ThrowIf(_lifecycleState >= SessionLifecycleState.Disposing, this);
}
