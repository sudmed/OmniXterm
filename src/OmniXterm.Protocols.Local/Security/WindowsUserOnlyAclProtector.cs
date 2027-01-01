using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using OmniXterm.Contracts.Security;

namespace OmniXterm.Protocols.Local.Security;

public sealed class WindowsUserOnlyAclProtector : IUserOnlyPathAclProtector
{
    private const uint TokenQuery = 0x0008;
    private const uint TokenUserInformationClass = 1;
    private const int ErrorInsufficientBuffer = 122;
    private const uint SddlRevision1 = 1;
    private const uint SeFileObject = 1;
    private const uint DaclSecurityInformation = 0x00000004;
    private const uint ProtectedDaclSecurityInformation = 0x80000000;

    private readonly Lazy<string> _currentUserSid = new(ResolveCurrentUserSid, LazyThreadSafetyMode.ExecutionAndPublication);

    public void ProtectDirectory(string directoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        EnsureWindows();
        ApplyProtectedDacl(directoryPath, $"D:P(A;OICI;FA;;;{_currentUserSid.Value})");
    }

    public void ProtectFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        EnsureWindows();
        ApplyProtectedDacl(filePath, $"D:P(A;;FA;;;{_currentUserSid.Value})");
    }

    private static void EnsureWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows NTFS ACL protection is only supported on Windows.");
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ApplyProtectedDacl(string path, string sddl)
    {
        if (!NativeMethods.ConvertStringSecurityDescriptorToSecurityDescriptorW(
                sddl,
                SddlRevision1,
                out var securityDescriptor,
                out _))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        using (securityDescriptor)
        {
            if (!NativeMethods.GetSecurityDescriptorDacl(
                    securityDescriptor,
                    out var daclPresent,
                    out var daclPtr,
                    out _))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            if (!daclPresent || daclPtr == nint.Zero)
            {
                throw new InvalidOperationException("Failed to extract DACL from generated security descriptor.");
            }

            uint result = NativeMethods.SetNamedSecurityInfoW(
                path,
                SeFileObject,
                DaclSecurityInformation | ProtectedDaclSecurityInformation,
                nint.Zero,
                nint.Zero,
                daclPtr,
                nint.Zero);

            if (result != 0)
            {
                throw new Win32Exception(unchecked((int)result));
            }
        }
    }

    private static string ResolveCurrentUserSid()
    {
        EnsureWindows();
        return QueryProcessUserSid();
    }

    [SupportedOSPlatform("windows")]
    private static string QueryProcessUserSid()
    {
        if (!NativeMethods.OpenProcessToken(NativeMethods.GetCurrentProcess(), TokenQuery, out var tokenHandle))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        using (tokenHandle)
        {
            _ = NativeMethods.GetTokenInformation(tokenHandle, TokenUserInformationClass, nint.Zero, 0, out uint requiredBytes);
            int sizeError = Marshal.GetLastWin32Error();
            if (sizeError != ErrorInsufficientBuffer || requiredBytes == 0)
            {
                throw new Win32Exception(sizeError);
            }

            using var buffer = new SafeHGlobalMemoryHandle(checked((int)requiredBytes));
            if (!NativeMethods.GetTokenInformation(
                    tokenHandle,
                    TokenUserInformationClass,
                    buffer.DangerousGetHandle(),
                    requiredBytes,
                    out _))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            nint sidPtr = Marshal.ReadIntPtr(buffer.DangerousGetHandle());
            if (!NativeMethods.ConvertSidToStringSidW(sidPtr, out var sidStringHandle))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            using (sidStringHandle)
            {
                return Marshal.PtrToStringUni(sidStringHandle.DangerousGetHandle())
                    ?? throw new InvalidOperationException("Failed to decode current user SID string.");
            }
        }
    }

    private sealed class SafeTokenHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeTokenHandle()
            : base(ownsHandle: true)
        {
        }

        protected override bool ReleaseHandle() =>
            !OperatingSystem.IsWindows() || NativeMethods.CloseHandle(handle);
    }

    private sealed class SafeLocalMemHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeLocalMemHandle()
            : base(ownsHandle: true)
        {
        }

        protected override bool ReleaseHandle() =>
            !OperatingSystem.IsWindows() || NativeMethods.LocalFree(handle) == nint.Zero;
    }

    private sealed class SafeHGlobalMemoryHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeHGlobalMemoryHandle(int byteCount)
            : base(ownsHandle: true)
        {
            SetHandle(Marshal.AllocHGlobal(byteCount));
        }

        protected override bool ReleaseHandle()
        {
            Marshal.FreeHGlobal(handle);
            return true;
        }
    }

    [SupportedOSPlatform("windows")]
    private static class NativeMethods
    {
        [DllImport("kernel32.dll", SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern nint GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CloseHandle(nint hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern nint LocalFree(nint hMem);

        [DllImport("advapi32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool OpenProcessToken(
            nint processHandle,
            uint desiredAccess,
            out SafeTokenHandle tokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetTokenInformation(
            SafeTokenHandle tokenHandle,
            uint tokenInformationClass,
            nint tokenInformation,
            uint tokenInformationLength,
            out uint returnLength);

        [DllImport("advapi32.dll", EntryPoint = "ConvertSidToStringSidW", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool ConvertSidToStringSidW(
            nint sid,
            out SafeLocalMemHandle stringSid);

        [DllImport("advapi32.dll", EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
            string stringSecurityDescriptor,
            uint stringSdRevision,
            out SafeLocalMemHandle securityDescriptor,
            out uint securityDescriptorSize);

        [DllImport("advapi32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetSecurityDescriptorDacl(
            SafeLocalMemHandle securityDescriptor,
            [MarshalAs(UnmanagedType.Bool)] out bool daclPresent,
            out nint dacl,
            [MarshalAs(UnmanagedType.Bool)] out bool daclDefaulted);

        [DllImport("advapi32.dll", EntryPoint = "SetNamedSecurityInfoW", CharSet = CharSet.Unicode, SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern uint SetNamedSecurityInfoW(
            string objectName,
            uint objectType,
            uint securityInfo,
            nint owner,
            nint group,
            nint dacl,
            nint sacl);
    }
}
