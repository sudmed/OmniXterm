using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace OmniXterm.Protocols.Local.Security;

internal sealed class SafeCredentialHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public SafeCredentialHandle()
        : base(ownsHandle: true)
    {
    }

    protected override bool ReleaseHandle()
    {
        if (OperatingSystem.IsWindows() && handle != IntPtr.Zero)
        {
            NativeMethods.CredFree(handle);
        }

        return true;
    }

    private static class NativeMethods
    {
        [DllImport("advapi32.dll", SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [SupportedOSPlatform("windows")]
        internal static extern void CredFree(IntPtr cred);
    }
}
