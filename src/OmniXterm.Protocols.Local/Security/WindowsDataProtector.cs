using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using OmniXterm.Contracts.Security;

namespace OmniXterm.Protocols.Local.Security;

public sealed class WindowsDataProtector : IDataProtector
{
    private const int CryptProtectUiForbidden = 0x1;

    public bool IsSupported => OperatingSystem.IsWindows();

    public byte[] Protect(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> entropy = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows DPAPI is only supported on Windows.");
        }

        return ExecuteDpapi(protect: true, plaintext, entropy);
    }

    public byte[] Unprotect(ReadOnlySpan<byte> protectedData, ReadOnlySpan<byte> entropy = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows DPAPI is only supported on Windows.");
        }

        return ExecuteDpapi(protect: false, protectedData, entropy);
    }

    [SupportedOSPlatform("windows")]
    private static byte[] ExecuteDpapi(bool protect, ReadOnlySpan<byte> input, ReadOnlySpan<byte> entropy)
    {
        var inputCopy = input.ToArray();
        var entropyCopy = entropy.IsEmpty ? null : entropy.ToArray();
        var inputHandle = default(GCHandle);
        var entropyHandle = default(GCHandle);

        try
        {
            inputHandle = GCHandle.Alloc(inputCopy, GCHandleType.Pinned);
            if (entropyCopy is not null)
            {
                entropyHandle = GCHandle.Alloc(entropyCopy, GCHandleType.Pinned);
            }

            var inBlob = new DataBlob(inputCopy.Length, inputHandle.AddrOfPinnedObject());
            var entropyBlob = entropyCopy is not null
                ? new DataBlob(entropyCopy.Length, entropyHandle.AddrOfPinnedObject())
                : default;

            var ok = InvokeWin32(protect, ref inBlob, entropyCopy is not null, ref entropyBlob, out var outBlob);
            if (!ok)
            {
                var error = Marshal.GetLastPInvokeError();
                throw new CryptographicException($"DPAPI operation failed with Win32 error 0x{error:X8}.");
            }

            using var outputHandle = new SafeLocalDataHandle(outBlob.PbData, outBlob.CbData);
            return outputHandle.CopyToManagedArray();
        }
        finally
        {
            if (inputHandle.IsAllocated)
            {
                inputHandle.Free();
            }

            if (entropyHandle.IsAllocated)
            {
                entropyHandle.Free();
            }

            CryptographicOperations.ZeroMemory(inputCopy);
            if (entropyCopy is not null)
            {
                CryptographicOperations.ZeroMemory(entropyCopy);
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool InvokeWin32(
        bool protect,
        ref DataBlob inBlob,
        bool hasEntropy,
        ref DataBlob entropyBlob,
        out DataBlob outBlob)
    {
        if (protect)
        {
            return hasEntropy
                ? CryptProtectData(ref inBlob, null, ref entropyBlob, nint.Zero, nint.Zero, CryptProtectUiForbidden, out outBlob)
                : CryptProtectDataNoEntropy(ref inBlob, null, nint.Zero, nint.Zero, nint.Zero, CryptProtectUiForbidden, out outBlob);
        }

        return hasEntropy
            ? CryptUnprotectData(ref inBlob, nint.Zero, ref entropyBlob, nint.Zero, nint.Zero, CryptProtectUiForbidden, out outBlob)
            : CryptUnprotectDataNoEntropy(ref inBlob, nint.Zero, nint.Zero, nint.Zero, nint.Zero, CryptProtectUiForbidden, out outBlob);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct DataBlob(int cbData, nint pbData)
    {
        public readonly int CbData = cbData;
        public readonly nint PbData = pbData;
    }

    private sealed class SafeLocalDataHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        private readonly int _length;

        public SafeLocalDataHandle(nint handle, int length)
            : base(ownsHandle: true)
        {
            _length = Math.Max(0, length);
            SetHandle(handle);
        }

        public byte[] CopyToManagedArray()
        {
            if (IsInvalid || _length == 0)
            {
                return [];
            }

            var result = new byte[_length];
            Marshal.Copy(handle, result, 0, _length);
            return result;
        }

        protected override bool ReleaseHandle()
        {
            for (var i = 0; i < _length; i++)
            {
                Marshal.WriteByte(handle, i, 0);
            }

            return LocalFree(handle) == nint.Zero;
        }
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob dataIn,
        string? dataDescr,
        ref DataBlob optionalEntropy,
        nint reserved,
        nint promptStruct,
        int flags,
        out DataBlob dataOut);

    [DllImport("crypt32.dll", EntryPoint = "CryptProtectData", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectDataNoEntropy(
        ref DataBlob dataIn,
        string? dataDescr,
        nint optionalEntropy,
        nint reserved,
        nint promptStruct,
        int flags,
        out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob dataIn,
        nint dataDescr,
        ref DataBlob optionalEntropy,
        nint reserved,
        nint promptStruct,
        int flags,
        out DataBlob dataOut);

    [DllImport("crypt32.dll", EntryPoint = "CryptUnprotectData", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectDataNoEntropy(
        ref DataBlob dataIn,
        nint dataDescr,
        nint optionalEntropy,
        nint reserved,
        nint promptStruct,
        int flags,
        out DataBlob dataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint LocalFree(nint hMem);
}
