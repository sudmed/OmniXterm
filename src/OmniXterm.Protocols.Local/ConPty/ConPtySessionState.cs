using Microsoft.Win32.SafeHandles;

namespace OmniXterm.Protocols.Local.ConPty;

internal sealed class ConPtySessionState : IDisposable
{
    private readonly object _sync = new();

    private SafePseudoConsoleHandle? _pseudoConsole;
    private SafeFileHandle? _inputWrite;
    private SafeFileHandle? _outputRead;
    private SafeProcessHandle? _processHandle;
    private SafeJobObjectHandle? _jobHandle;
    private ProcessExitWaitHandle? _processWaitHandle;
    private RegisteredWaitHandle? _registeredWait;
    private Thread? _readThread;
    private bool _pseudoConsoleClosed;

    public void Attach(
        ConPtyLaunchResult launched,
        Thread readThread,
        WaitOrTimerCallback onProcessExited)
    {
        var processWaitHandle = new ProcessExitWaitHandle(launched.Process);
        RegisteredWaitHandle registeredWait;
        try
        {
            registeredWait = ThreadPool.RegisterWaitForSingleObject(
                processWaitHandle,
                onProcessExited,
                state: null,
                millisecondsTimeOutInterval: Timeout.Infinite,
                executeOnlyOnce: true);
        }
        catch
        {
            processWaitHandle.Dispose();
            throw;
        }

        lock (_sync)
        {
            _pseudoConsole = launched.PseudoConsole;
            _inputWrite = launched.InputWrite;
            _outputRead = launched.OutputRead;
            _processHandle = launched.Process;
            _jobHandle = launched.JobObject;
            _readThread = readThread;
            _processWaitHandle = processWaitHandle;
            _registeredWait = registeredWait;
        }
    }

    public (SafeFileHandle? Handle, bool AddedRef) AcquireInputPipe()
        => ConPtyPipeIo.TryAcquireHandle(_sync, () => _inputWrite);

    public (SafeFileHandle? Handle, bool AddedRef) AcquireOutputPipe()
        => ConPtyPipeIo.TryAcquireHandle(_sync, () => _outputRead);

    public (SafePseudoConsoleHandle? Handle, bool AddedRef) AcquirePseudoConsole(bool isRunning)
        => ConPtyPipeIo.TryAcquireHandle(_sync, () => _pseudoConsoleClosed || !isRunning ? null : _pseudoConsole);

    public void TerminateChildProcess()
    {
        (SafeJobObjectHandle? job, bool jobRefAdded) = ConPtyPipeIo.TryAcquireHandle(_sync, () => _jobHandle);
        if (job is not null)
        {
            try
            {
                NativeMethods.TerminateJobObject(job, 1);
            }
            finally
            {
                if (jobRefAdded)
                {
                    job.DangerousRelease();
                }
            }

            return;
        }

        (SafeProcessHandle? process, bool processRefAdded) = ConPtyPipeIo.TryAcquireHandle(_sync, () => _processHandle);
        if (process is not null)
        {
            try
            {
                NativeMethods.TerminateProcess(process, 1);
            }
            finally
            {
                if (processRefAdded)
                {
                    process.DangerousRelease();
                }
            }
        }
    }

    public void CloseInputPipe()
    {
        SafeFileHandle? inputPipe;
        lock (_sync)
        {
            inputPipe = _inputWrite;
            _inputWrite = null;
        }

        if (inputPipe is { IsInvalid: false, IsClosed: false })
        {
            NativeMethods.CancelIoEx(inputPipe, IntPtr.Zero);
            inputPipe.Dispose();
        }
    }

    public void ClosePseudoConsole()
    {
        SafePseudoConsoleHandle? handle;
        lock (_sync)
        {
            if (_pseudoConsoleClosed)
            {
                return;
            }

            _pseudoConsoleClosed = true;
            handle = _pseudoConsole;
            _pseudoConsole = null;
        }

        handle?.Dispose();
    }

    public void CancelAndCloseOutputPipe()
    {
        SafeFileHandle? outputPipe;
        lock (_sync)
        {
            outputPipe = _outputRead;
            _outputRead = null;
        }

        if (outputPipe is { IsInvalid: false, IsClosed: false })
        {
            NativeMethods.CancelIoEx(outputPipe, IntPtr.Zero);
            outputPipe.Dispose();
        }
    }

    public int CaptureProcessExitCode(bool waitForExit, int? fallbackExitCode)
    {
        (SafeProcessHandle? process, bool addedRef) = ConPtyPipeIo.TryAcquireHandle(_sync, () => _processHandle);
        if (process is null)
        {
            return fallbackExitCode ?? 0;
        }

        try
        {
            if (waitForExit)
            {
                NativeMethods.WaitForSingleObject(process, 2000);
            }

            return NativeMethods.GetExitCodeProcess(process, out uint rawCode) && rawCode != NativeConstants.StillActive
                ? unchecked((int)rawCode)
                : -1;
        }
        finally
        {
            if (addedRef)
            {
                process.DangerousRelease();
            }
        }
    }

    public void UnregisterExitWaitAndJoinReader()
    {
        RegisteredWaitHandle? reg;
        Thread? readThread;
        lock (_sync)
        {
            reg = _registeredWait;
            _registeredWait = null;
            readThread = _readThread;
            _readThread = null;
        }

        if (reg is not null)
        {
            using var unregistered = new ManualResetEvent(false);
            if (reg.Unregister(unregistered))
            {
                unregistered.WaitOne(TimeSpan.FromSeconds(5));
            }
        }

        if (readThread is not null && readThread != Thread.CurrentThread)
        {
            readThread.Join(TimeSpan.FromMilliseconds(500));
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _processWaitHandle?.Dispose();
            _processWaitHandle = null;
            _pseudoConsole?.Dispose();
            _pseudoConsole = null;
            _inputWrite?.Dispose();
            _inputWrite = null;
            _outputRead?.Dispose();
            _outputRead = null;
            _jobHandle?.Dispose();
            _jobHandle = null;
            _processHandle?.Dispose();
            _processHandle = null;
        }
    }
}
