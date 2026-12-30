using System.Runtime.InteropServices;

namespace OmniXterm.E2eTests;

internal sealed record NativeWindowSnapshot(
    nint Handle,
    string Title,
    int WindowWidth,
    int WindowHeight,
    int ClientWidth,
    int ClientHeight,
    bool IsResponsive);

internal static partial class Win32WindowProbe
{
    private const uint WmNull = 0x0000;
    private const uint WmClose = 0x0010;
    private const uint SmtoAbortIfHung = 0x0002;

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    public static NativeWindowSnapshot? TryFindVisibleWindow(int processId)
    {
        nint matchedHandle = FindFirstVisibleWindowHandle(unchecked((uint)processId));
        if (matchedHandle == nint.Zero)
        {
            return null;
        }

        _ = GetWindowRect(matchedHandle, out Rect rect);
        _ = GetClientRect(matchedHandle, out Rect clientRect);
        string title = ReadWindowTitle(matchedHandle);
        bool isResponsive = SendMessageTimeoutW(
            matchedHandle,
            WmNull,
            nuint.Zero,
            nint.Zero,
            SmtoAbortIfHung,
            2000,
            out _) != nint.Zero;

        return new NativeWindowSnapshot(
            matchedHandle,
            title,
            rect.Right - rect.Left,
            rect.Bottom - rect.Top,
            clientRect.Right - clientRect.Left,
            clientRect.Bottom - clientRect.Top,
            isResponsive);
    }

    public static bool RequestClose(nint hwnd)
    {
        return PostMessageW(hwnd, WmClose, nuint.Zero, nint.Zero);
    }

    private static nint FindFirstVisibleWindowHandle(uint targetPid)
    {
        nint matchedHandle = nint.Zero;

        EnumWindows((hwnd, lParam) =>
        {
            _ = lParam;
            _ = GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != targetPid || !IsWindowVisible(hwnd))
            {
                return true;
            }

            if (!GetWindowRect(hwnd, out Rect windowRect))
            {
                return true;
            }

            int width = windowRect.Right - windowRect.Left;
            int height = windowRect.Bottom - windowRect.Top;
            if (width <= 0 || height <= 0)
            {
                return true;
            }

            matchedHandle = hwnd;
            return false;
        }, nint.Zero);

        return matchedHandle;
    }

    private static unsafe string ReadWindowTitle(nint hwnd)
    {
        int length = GetWindowTextLengthW(hwnd);
        if (length <= 0)
        {
            return string.Empty;
        }

        char[] buffer = new char[length + 1];
        fixed (char* ptr = buffer)
        {
            int copied = GetWindowTextW(hwnd, ptr, buffer.Length);
            return copied > 0 ? new string(buffer, 0, copied) : string.Empty;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hWnd);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint hWnd, out Rect lpRect);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetClientRect(nint hWnd, out Rect lpRect);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GetWindowTextLengthW(nint hWnd);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial int GetWindowTextW(nint hWnd, char* lpString, int nMaxCount);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint SendMessageTimeoutW(
        nint hWnd,
        uint msg,
        nuint wParam,
        nint lParam,
        uint fuFlags,
        uint uTimeout,
        out nuint lpdwResult);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint hWnd, uint msg, nuint wParam, nint lParam);
}
