using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using OmniXterm.Contracts.Security;

namespace OmniXterm.Protocols.Local.Security;

public sealed class WindowsCredentialStore : IWindowsCredentialStore
{
    private const uint CredTypeGeneric = 1;
    private const uint CredPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;
    private const int MaxCredentialBlobBytes = 5 * 512;

    public bool IsSupported => OperatingSystem.IsWindows();

    public WindowsCredentialRecord? ReadGeneric(string targetName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetName);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows Credential Manager is only supported on Windows.");
        }

        var ok = NativeMethods.CredReadW(targetName, CredTypeGeneric, 0, out var handle);
        var err = ok ? 0 : Marshal.GetLastWin32Error();
        using (handle)
        {
            if (!ok)
            {
                return err == ErrorNotFound ? null : throw new Win32Exception(err);
            }

            var cred = Marshal.PtrToStructure<NativeMethods.CREDENTIAL>(handle.DangerousGetHandle());
            var secretBytes = CopyBlob(cred.CredentialBlob, cred.CredentialBlobSize);
            var resolvedTarget = Marshal.PtrToStringUni(cred.TargetName) ?? targetName;
            var userName = cred.UserName != IntPtr.Zero ? Marshal.PtrToStringUni(cred.UserName) : null;
            return new WindowsCredentialRecord(resolvedTarget, userName, secretBytes);
        }
    }

    public void WriteGeneric(string targetName, string? userName, ReadOnlySpan<byte> secretBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetName);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows Credential Manager is only supported on Windows.");
        }

        if (secretBytes.Length > MaxCredentialBlobBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(secretBytes),
                $"Credential blob exceeds {MaxCredentialBlobBytes} bytes.");
        }

        var targetPtr = IntPtr.Zero;
        var userPtr = IntPtr.Zero;
        var blobPtr = IntPtr.Zero;
        byte[]? tempBlob = null;

        try
        {
            targetPtr = Marshal.StringToHGlobalUni(targetName);
            userPtr = userName is not null ? Marshal.StringToHGlobalUni(userName) : IntPtr.Zero;
            if (!secretBytes.IsEmpty)
            {
                tempBlob = secretBytes.ToArray();
                blobPtr = Marshal.AllocHGlobal(tempBlob.Length);
                Marshal.Copy(tempBlob, 0, blobPtr, tempBlob.Length);
            }

            WriteNativeCredential(targetPtr, userPtr, blobPtr, (uint)secretBytes.Length);
        }
        finally
        {
            if (tempBlob is not null)
            {
                CryptographicOperations.ZeroMemory(tempBlob);
            }

            ZeroAndFreeHGlobal(blobPtr, secretBytes.Length);
            Marshal.ZeroFreeGlobalAllocUnicode(userPtr);
            Marshal.ZeroFreeGlobalAllocUnicode(targetPtr);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void WriteNativeCredential(IntPtr targetPtr, IntPtr userPtr, IntPtr blobPtr, uint blobSize)
    {
        var cred = new NativeMethods.CREDENTIAL
        {
            Type = CredTypeGeneric,
            TargetName = targetPtr,
            UserName = userPtr,
            CredentialBlobSize = blobSize,
            CredentialBlob = blobPtr,
            Persist = CredPersistLocalMachine,
        };

        if (!NativeMethods.CredWriteW(in cred, 0))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    public bool DeleteGeneric(string targetName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetName);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows Credential Manager is only supported on Windows.");
        }

        if (NativeMethods.CredDeleteW(targetName, CredTypeGeneric, 0))
        {
            return true;
        }

        var err = Marshal.GetLastWin32Error();
        return err == ErrorNotFound ? false : throw new Win32Exception(err);
    }

    public IReadOnlyList<string> EnumerateGenericTargets(string? filter = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows Credential Manager is only supported on Windows.");
        }

        var ok = NativeMethods.CredEnumerateW(filter, 0, out var count, out var handle);
        var err = ok ? 0 : Marshal.GetLastWin32Error();
        using (handle)
        {
            if (!ok)
            {
                return err == ErrorNotFound ? Array.Empty<string>() : throw new Win32Exception(err);
            }

            var results = new List<string>((int)count);
            var arrayPtr = handle.DangerousGetHandle();
            for (var i = 0; i < (int)count; i++)
            {
                var entryPtr = Marshal.ReadIntPtr(arrayPtr, i * IntPtr.Size);
                if (entryPtr == IntPtr.Zero)
                {
                    continue;
                }

                var cred = Marshal.PtrToStructure<NativeMethods.CREDENTIAL>(entryPtr);
                if (cred.Type == CredTypeGeneric && cred.TargetName != IntPtr.Zero)
                {
                    var name = Marshal.PtrToStringUni(cred.TargetName);
                    if (!string.IsNullOrEmpty(name))
                    {
                        results.Add(name);
                    }
                }
            }

            return results;
        }
    }

    private static byte[] CopyBlob(IntPtr blobPtr, uint blobSize)
    {
        if (blobPtr == IntPtr.Zero || blobSize == 0)
        {
            return Array.Empty<byte>();
        }

        var bytes = new byte[checked((int)blobSize)];
        Marshal.Copy(blobPtr, bytes, 0, bytes.Length);
        return bytes;
    }

    private static void ZeroAndFreeHGlobal(IntPtr ptr, int length)
    {
        if (ptr == IntPtr.Zero)
        {
            return;
        }

        for (var i = 0; i < length; i++)
        {
            Marshal.WriteByte(ptr, i, 0);
        }

        Marshal.FreeHGlobal(ptr);
    }

    [SupportedOSPlatform("windows")]
    private static class NativeMethods
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct CREDENTIAL
        {
            public uint Flags;
            public uint Type;
            public IntPtr TargetName;
            public IntPtr Comment;
            public FILETIME LastWritten;
            public uint CredentialBlobSize;
            public IntPtr CredentialBlob;
            public uint Persist;
            public uint AttributeCount;
            public IntPtr Attributes;
            public IntPtr TargetAlias;
            public IntPtr UserName;
        }

        [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CredReadW(
            string target,
            uint type,
            uint flags,
            out SafeCredentialHandle credential);

        [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CredWriteW(in CREDENTIAL credential, uint flags);

        [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CredDeleteW(string target, uint type, uint flags);

        [DllImport("advapi32.dll", EntryPoint = "CredEnumerateW", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CredEnumerateW(
            string? filter,
            uint flags,
            out uint count,
            out SafeCredentialHandle credentials);
    }
}
