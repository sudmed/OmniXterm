using Microsoft.Win32.SafeHandles;

namespace OmniXterm.Protocols.Local.ConPty;

internal sealed class SafePseudoConsoleHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public SafePseudoConsoleHandle()
        : base(ownsHandle: true)
    {
    }

    public SafePseudoConsoleHandle(IntPtr existingHandle, bool ownsHandle = true)
        : base(ownsHandle)
    {
        SetHandle(existingHandle);
    }

    protected override bool ReleaseHandle()
    {
        NativeMethods.ClosePseudoConsole(handle);
        return true;
    }
}

internal sealed class SafeJobObjectHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public SafeJobObjectHandle()
        : base(ownsHandle: true)
    {
    }

    public SafeJobObjectHandle(IntPtr existingHandle, bool ownsHandle = true)
        : base(ownsHandle)
    {
        SetHandle(existingHandle);
    }

    protected override bool ReleaseHandle() => NativeMethods.CloseHandle(handle);
}

internal sealed class SafeThreadHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public SafeThreadHandle()
        : base(ownsHandle: true)
    {
    }

    public SafeThreadHandle(IntPtr existingHandle, bool ownsHandle = true)
        : base(ownsHandle)
    {
        SetHandle(existingHandle);
    }

    protected override bool ReleaseHandle() => NativeMethods.CloseHandle(handle);
}

internal sealed class ProcessExitWaitHandle : WaitHandle
{
    private readonly SafeProcessHandle _processHandle;
    private bool _refAdded;
    private int _disposed;

    public ProcessExitWaitHandle(SafeProcessHandle processHandle)
    {
        ArgumentNullException.ThrowIfNull(processHandle);

        _processHandle = processHandle;
        _processHandle.DangerousAddRef(ref _refAdded);
        SafeWaitHandle = new SafeWaitHandle(_processHandle.DangerousGetHandle(), ownsHandle: false);
    }

    protected override void Dispose(bool explicitDisposing)
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            base.Dispose(explicitDisposing);
            if (_refAdded)
            {
                _processHandle.DangerousRelease();
                _refAdded = false;
            }
        }
    }
}
