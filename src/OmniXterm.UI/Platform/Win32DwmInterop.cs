using System.Runtime.InteropServices;

namespace OmniXterm.UI.Platform;

public static partial class Win32DwmInterop
{
    public const int DwmwaUseImmersiveDarkMode = 20;

    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;

    public static bool TryApplyDarkTitleBar(nint hwnd, bool enabled)
    {
        if (hwnd == nint.Zero || !OperatingSystem.IsWindows())
        {
            return false;
        }

        int useDarkMode = enabled ? 1 : 0;
        int hr = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, in useDarkMode, sizeof(int));
        if (hr == 0)
        {
            return true;
        }

        hr = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeBefore20H1, in useDarkMode, sizeof(int));
        return hr == 0;
    }

    [LibraryImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int DwmSetWindowAttribute(
        nint hwnd,
        int dwAttribute,
        in int pvAttribute,
        int cbAttribute);
}
