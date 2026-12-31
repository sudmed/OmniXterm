using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace OmniXterm.Protocols.Local.ConPty;

internal static class ConPtyPipeIo
{
    public const int DefaultReadBufferSize = 4096;

    public static (THandle? Handle, bool AddedRef) TryAcquireHandle<THandle>(
        object syncRoot,
        Func<THandle?> getter)
        where THandle : SafeHandle
    {
        lock (syncRoot)
        {
            THandle? handle = getter();
            if (handle is null || handle.IsInvalid || handle.IsClosed)
            {
                return (null, false);
            }

            bool addedRef = false;
            handle.DangerousAddRef(ref addedRef);
            return (handle, addedRef);
        }
    }

    public static void ValidateDimensions(int columns, int rows)
    {
        if (columns is <= 0 or > short.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(columns), columns, "Columns must be between 1 and 32767.");
        }

        if (rows is <= 0 or > short.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(rows), rows, "Rows must be between 1 and 32767.");
        }
    }

    public static unsafe void ReadLoop(
        Func<(SafeFileHandle? Handle, bool AddedRef)> acquirePipe,
        Action<ReadOnlyMemory<byte>> onDataReceived)
    {
        byte[] buffer = new byte[DefaultReadBufferSize];
        while (true)
        {
            (SafeFileHandle? outputPipe, bool addedRef) = acquirePipe();
            if (outputPipe is null)
            {
                break;
            }

            uint bytesRead;
            bool ok;
            try
            {
                fixed (byte* ptr = buffer)
                {
                    ok = NativeMethods.ReadFile(outputPipe, ptr, (uint)buffer.Length, out bytesRead, IntPtr.Zero);
                }
            }
            finally
            {
                if (addedRef)
                {
                    outputPipe.DangerousRelease();
                }
            }

            if (!ok || bytesRead == 0)
            {
                break;
            }

            byte[] chunk = buffer.AsSpan(0, checked((int)bytesRead)).ToArray();
            onDataReceived(chunk);
        }
    }

    public static unsafe void WriteAll(
        SafeFileHandle inputPipe,
        ReadOnlySpan<byte> data,
        Func<bool> isRunning,
        CancellationToken ct)
    {
        using CancellationTokenRegistration cancelRegistration = ct.Register(CancelPendingPipeIo, inputPipe);

        int offset = 0;
        while (offset < data.Length)
        {
            ct.ThrowIfCancellationRequested();
            uint written;
            bool ok;
            fixed (byte* ptr = &data[offset])
            {
                ok = NativeMethods.WriteFile(inputPipe, ptr, (uint)(data.Length - offset), out written, IntPtr.Zero);
            }

            if (!ok)
            {
                int err = Marshal.GetLastWin32Error();
                if (err == NativeConstants.ErrorOperationAborted && ct.IsCancellationRequested)
                {
                    ct.ThrowIfCancellationRequested();
                }

                if (IsExpectedPipeCloseError(err) || !isRunning())
                {
                    return;
                }

                throw new Win32Exception(err, "WriteFile to ConPTY input pipe failed.");
            }

            if (written == 0)
            {
                return;
            }

            offset += checked((int)written);
        }
    }

    private static void CancelPendingPipeIo(object? state)
    {
        if (state is SafeFileHandle pipe && !pipe.IsInvalid && !pipe.IsClosed)
        {
            NativeMethods.CancelIoEx(pipe, IntPtr.Zero);
        }
    }

    public static bool IsExpectedPipeCloseError(int error)
    {
        return error is NativeConstants.ErrorBrokenPipe
            or NativeConstants.ErrorNoData
            or NativeConstants.ErrorOperationAborted
            or NativeConstants.ErrorInvalidHandle;
    }
}
