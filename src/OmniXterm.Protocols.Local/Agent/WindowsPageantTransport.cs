using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using OmniXterm.Contracts.Protocols;

namespace OmniXterm.Protocols.Local.Agent;

[SupportedOSPlatform("windows")]
public sealed class WindowsPageantTransport : IPageantTransport
{
    private const string PageantWindowClass = "Pageant";
    private const string PageantWindowTitle = "Pageant";
    private const uint WmCopyData = 0x004A;
    private const uint SmtoAbortIfHung = 0x0002;
    private const uint SendMessageTimeoutMs = 5000;
    private const nuint AgentCopyDataId = 0x804E50BA;
    private const int AgentMaxMessageLength = 8192;
    private const uint PageReadWrite = 0x04;
    private const uint FileMapAllAccess = 0x000F001F;
    private const uint SddlRevision1 = 1;
    private const int ErrorAlreadyExists = 183;

    private static int _requestSequence;

    public bool IsAvailable =>
        OperatingSystem.IsWindows() && FindWindowW(PageantWindowClass, PageantWindowTitle) != nint.Zero;

    public Task<byte[]> SendRequestAsync(ReadOnlyMemory<byte> requestPayload, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("PuTTY Pageant IPC is only supported on Windows.");
        }

        if (requestPayload.Length is <= 0 or > AgentMaxMessageLength - 4)
        {
            throw new ArgumentOutOfRangeException(
                nameof(requestPayload),
                $"Pageant request payload size {requestPayload.Length} exceeds limit {AgentMaxMessageLength - 4}.");
        }

        ct.ThrowIfCancellationRequested();
        byte[] copy = requestPayload.ToArray();
        return Task.Run(() => ExecutePageantExchange(copy), ct);
    }

    private static byte[] ExecutePageantExchange(byte[] requestPayload)
    {
        try
        {
            nint hwnd = FindWindowW(PageantWindowClass, PageantWindowTitle);
            if (hwnd == nint.Zero)
            {
                throw new InvalidOperationException("PuTTY Pageant window was not found.");
            }

            string mapName = BuildRandomMappingName();
            using SafeFileMappingHandle mapping = CreateExclusiveFileMapping(mapName);
            using SafeMappedViewHandle view = MapViewOfFile(mapping, FileMapAllAccess, 0, 0, (nuint)AgentMaxMessageLength);
            if (view.IsInvalid)
            {
                int err = Marshal.GetLastPInvokeError();
                throw new IOException($"MapViewOfFile failed for Pageant IPC with Win32 error 0x{err:X8}.");
            }

            WriteRequestToView(view, requestPayload);
            SendCopyData(hwnd, mapName);
            return ReadResponseFromView(view);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(requestPayload);
        }
    }

    private static SafeFileMappingHandle CreateExclusiveFileMapping(string mapName)
    {
        using SafeSecurityDescriptorHandle sd = CreateCurrentUserSecurityDescriptor();
        var sa = new SecurityAttributes
        {
            Length = Marshal.SizeOf<SecurityAttributes>(),
            SecurityDescriptor = sd.DangerousGetHandle(),
            InheritHandle = false,
        };

        SafeFileMappingHandle mapping = CreateFileMappingW(
            new nint(-1),
            ref sa,
            PageReadWrite,
            0,
            AgentMaxMessageLength,
            mapName);
        int createError = Marshal.GetLastPInvokeError();
        if (mapping.IsInvalid)
        {
            mapping.Dispose();
            throw new IOException($"CreateFileMappingW failed for Pageant IPC with Win32 error 0x{createError:X8}.");
        }

        if (createError == ErrorAlreadyExists)
        {
            mapping.Dispose();
            throw new IOException("Refusing to reuse a pre-existing Pageant shared memory mapping (ERROR_ALREADY_EXISTS).");
        }

        return mapping;
    }

    internal static string BuildRandomMappingName()
    {
        int seq = Interlocked.Increment(ref _requestSequence);
        Span<byte> nonce = stackalloc byte[8];
        RandomNumberGenerator.Fill(nonce);
        return $"PageantRequest{Environment.ProcessId:x8}_{seq:x8}_{Convert.ToHexStringLower(nonce)}";
    }

    private static SafeSecurityDescriptorHandle CreateCurrentUserSecurityDescriptor()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value
            ?? throw new InvalidOperationException("Unable to determine current Windows user SID for Pageant IPC.");

        // Allow full access strictly to the current user SID (matches PuTTY Pageant security model).
        string sddl = $"D:(A;;GA;;;{sid})";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(
                sddl,
                SddlRevision1,
                out nint sdPtr,
                out _))
        {
            int err = Marshal.GetLastPInvokeError();
            throw new IOException($"Failed to build current-user security descriptor (Win32 error 0x{err:X8}).");
        }

        return new SafeSecurityDescriptorHandle(sdPtr);
    }

    private static unsafe void WriteRequestToView(SafeMappedViewHandle view, byte[] payload)
    {
        Span<byte> buffer = new((void*)view.DangerousGetHandle(), AgentMaxMessageLength);
        buffer.Clear();
        BinaryPrimitives.WriteUInt32BigEndian(buffer[..4], (uint)payload.Length);
        payload.CopyTo(buffer.Slice(4, payload.Length));
    }

    private static unsafe byte[] ReadResponseFromView(SafeMappedViewHandle view)
    {
        ReadOnlySpan<byte> buffer = new((void*)view.DangerousGetHandle(), AgentMaxMessageLength);
        uint length = BinaryPrimitives.ReadUInt32BigEndian(buffer[..4]);
        if (length == 0 || length > AgentMaxMessageLength - 4)
        {
            throw new FormatException($"Pageant returned an invalid message length {length}.");
        }

        return buffer.Slice(4, (int)length).ToArray();
    }

    private static void SendCopyData(nint hwnd, string mapName)
    {
        byte[] mapNameAnsi = Encoding.ASCII.GetBytes(mapName + "\0");
        GCHandle pinnedName = GCHandle.Alloc(mapNameAnsi, GCHandleType.Pinned);
        try
        {
            var cds = new CopyDataStruct
            {
                DwData = AgentCopyDataId,
                CbData = (uint)mapNameAnsi.Length,
                LpData = pinnedName.AddrOfPinnedObject(),
            };

            nint sent = SendMessageTimeoutW(
                hwnd,
                WmCopyData,
                nint.Zero,
                ref cds,
                SmtoAbortIfHung,
                SendMessageTimeoutMs,
                out nint result);

            if (sent == nint.Zero || result == nint.Zero)
            {
                int err = Marshal.GetLastPInvokeError();
                throw new IOException($"Pageant rejected or timed out WM_COPYDATA IPC (Win32 error 0x{err:X8}).");
            }
        }
        finally
        {
            if (pinnedName.IsAllocated)
            {
                pinnedName.Free();
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public nint SecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)]
        public bool InheritHandle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CopyDataStruct
    {
        public nuint DwData;
        public uint CbData;
        public nint LpData;
    }

    private sealed class SafeFileMappingHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        private SafeFileMappingHandle()
            : base(ownsHandle: true)
        {
        }

        protected override bool ReleaseHandle() => CloseHandle(handle);
    }

    private sealed class SafeMappedViewHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        private SafeMappedViewHandle()
            : base(ownsHandle: true)
        {
        }

        protected override unsafe bool ReleaseHandle()
        {
            if (!IsInvalid)
            {
                CryptographicOperations.ZeroMemory(new Span<byte>((void*)handle, AgentMaxMessageLength));
            }

            return UnmapViewOfFile(handle);
        }
    }

    private sealed class SafeSecurityDescriptorHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeSecurityDescriptorHandle(nint handle)
            : base(ownsHandle: true)
        {
            SetHandle(handle);
        }

        protected override bool ReleaseHandle() => LocalFree(handle) == nint.Zero;
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint SendMessageTimeoutW(
        nint hWnd,
        uint msg,
        nint wParam,
        ref CopyDataStruct lParam,
        uint fuFlags,
        uint uTimeout,
        out nint lpdwResult);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileMappingHandle CreateFileMappingW(
        nint hFile,
        ref SecurityAttributes lpFileMappingAttributes,
        uint flProtect,
        uint dwMaximumSizeHigh,
        uint dwMaximumSizeLow,
        string lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeMappedViewHandle MapViewOfFile(
        SafeFileMappingHandle hFileMappingObject,
        uint dwDesiredAccess,
        uint dwFileOffsetHigh,
        uint dwFileOffsetLow,
        nuint dwNumberOfBytesToMap);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnmapViewOfFile(nint lpBaseAddress);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint LocalFree(nint hMem);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string stringSecurityDescriptor,
        uint stringSDRevision,
        out nint securityDescriptor,
        out uint securityDescriptorSize);
}
