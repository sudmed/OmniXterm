using System.ComponentModel;
using System.Runtime.InteropServices;

namespace OmniXterm.Protocols.Local.ConPty;

internal sealed class ProcThreadAttributeList : IDisposable
{
    private IntPtr _buffer;
    private bool _initialized;
    private bool _disposed;

    private ProcThreadAttributeList(IntPtr buffer)
    {
        _buffer = buffer;
        _initialized = true;
    }

    public IntPtr DangerousGetBuffer()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _buffer;
    }

    public static ProcThreadAttributeList CreateForPseudoConsole(SafePseudoConsoleHandle pseudoConsole)
    {
        ArgumentNullException.ThrowIfNull(pseudoConsole);

        nuint size = QueryAttributeListSize();
        IntPtr buffer = Marshal.AllocHGlobal(checked((nint)size));
        ProcThreadAttributeList? list = null;
        try
        {
            if (!NativeMethods.InitializeProcThreadAttributeList(buffer, 1, 0, ref size))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "InitializeProcThreadAttributeList failed.");
            }

            list = new ProcThreadAttributeList(buffer);
            buffer = IntPtr.Zero;
            AttachPseudoConsole(list._buffer, pseudoConsole);
            return list;
        }
        catch
        {
            list?.Dispose();
            if (buffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(buffer);
            }

            throw;
        }
    }

    private static nuint QueryAttributeListSize()
    {
        nuint size = 0;
        NativeMethods.InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
        int lastError = Marshal.GetLastWin32Error();
        if (size == 0 || lastError != NativeConstants.ErrorInsufficientBuffer)
        {
            throw new Win32Exception(lastError, "Failed to query PROC_THREAD_ATTRIBUTE_LIST size.");
        }

        return size;
    }

    private static void AttachPseudoConsole(IntPtr attributeListBuffer, SafePseudoConsoleHandle pseudoConsole)
    {
        bool addedRef = false;
        try
        {
            pseudoConsole.DangerousAddRef(ref addedRef);
            bool updated = NativeMethods.UpdateProcThreadAttribute(
                attributeListBuffer,
                0,
                NativeConstants.ProcThreadAttributePseudoConsole,
                pseudoConsole.DangerousGetHandle(),
                (nuint)IntPtr.Size,
                IntPtr.Zero,
                IntPtr.Zero);

            if (!updated)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "UpdateProcThreadAttribute(PSEUDOCONSOLE) failed.");
            }
        }
        finally
        {
            if (addedRef)
            {
                pseudoConsole.DangerousRelease();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_initialized && _buffer != IntPtr.Zero)
        {
            NativeMethods.DeleteProcThreadAttributeList(_buffer);
            _initialized = false;
        }

        if (_buffer != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_buffer);
            _buffer = IntPtr.Zero;
        }
    }
}
