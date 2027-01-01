using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace OmniXterm.Core.Security;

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
        [SupportedOSPlatform("windows")]
        internal static extern void CredFree(IntPtr cred);
    }
}
