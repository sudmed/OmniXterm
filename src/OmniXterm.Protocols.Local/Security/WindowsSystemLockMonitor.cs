using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using OmniXterm.Contracts.Security;

namespace OmniXterm.Protocols.Local.Security;

public sealed class WindowsSystemLockMonitor : ISystemLockMonitor
{
    private const uint WmClose = 0x0010;
    private const uint WmDestroy = 0x0002;
    private const uint WmPowerBroadcast = 0x0218;
    private const uint WmWtsSessionChange = 0x02B1;
    private const int PbtApmSuspend = 0x0004;
    private const int WtsRemoteDisconnect = 0x0004;
    private const int WtsSessionLock = 0x0007;
    private const int NotifyForThisSession = 0;

    private readonly ManualResetEventSlim? _readyEvent;
    private readonly Thread? _messageThread;
    private readonly WndProcDelegate? _wndProc;
    private nint _hwnd;
    private bool _wtsRegistered;
    private int _disposed;

    public WindowsSystemLockMonitor()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        _wndProc = WindowProc;
        _readyEvent = new ManualResetEventSlim(false);
        _messageThread = new Thread(RunMessageLoop)
        {
            IsBackground = true,
            Name = "OmniXterm.SystemLockMonitor",
        };
        _messageThread.Start();
        _readyEvent.Wait();
    }

    public bool IsSupported => OperatingSystem.IsWindows();

    public event Action<SystemLockReason>? SystemLocked;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            ShutdownWindow();
        }

        _readyEvent?.Dispose();
    }

    [SupportedOSPlatform("windows")]
    private void ShutdownWindow()
    {
        var hwnd = Interlocked.Exchange(ref _hwnd, nint.Zero);
        if (hwnd != nint.Zero)
        {
            _ = PostMessageW(hwnd, WmClose, nint.Zero, nint.Zero);
        }

        if (_messageThread is { IsAlive: true })
        {
            _messageThread.Join(TimeSpan.FromSeconds(2));
        }

        GC.KeepAlive(_wndProc);
    }

    [SupportedOSPlatform("windows")]
    private void RunMessageLoop()
    {
        var className = $"OmniXtermLockMon_{Environment.ProcessId}_{Environment.CurrentManagedThreadId}";
        var hInstance = GetModuleHandleW(null);
        var wndClass = new WndClassExW
        {
            CbSize = (uint)Marshal.SizeOf<WndClassExW>(),
            LpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc!),
            HInstance = hInstance,
            LpszClassName = className,
        };

        var atom = RegisterClassExW(ref wndClass);
        if (atom == 0)
        {
            _readyEvent?.Set();
            return;
        }

        nint hwnd = nint.Zero;
        try
        {
            hwnd = CreateWindowExW(0, className, string.Empty, 0, 0, 0, 0, 0, nint.Zero, nint.Zero, hInstance, nint.Zero);
            if (hwnd != nint.Zero)
            {
                _hwnd = hwnd;
                _wtsRegistered = WtsRegisterSessionNotification(hwnd, NotifyForThisSession);
            }

            _readyEvent?.Set();
            if (hwnd != nint.Zero)
            {
                PumpMessages();
            }
        }
        finally
        {
            CleanupWindow(hwnd, className, hInstance);
            _readyEvent?.Set();
        }
    }

    [SupportedOSPlatform("windows")]
    private static void PumpMessages()
    {
        while (GetMessageW(out var msg, nint.Zero, 0, 0) > 0)
        {
            _ = TranslateMessage(ref msg);
            _ = DispatchMessageW(ref msg);
        }
    }

    [SupportedOSPlatform("windows")]
    private void CleanupWindow(nint hwnd, string className, nint hInstance)
    {
        if (hwnd != nint.Zero)
        {
            if (_wtsRegistered)
            {
                _ = WtsUnRegisterSessionNotification(hwnd);
                _wtsRegistered = false;
            }

            if (IsWindow(hwnd))
            {
                _ = DestroyWindow(hwnd);
            }
        }

        _ = UnregisterClassW(className, hInstance);
    }

    [SupportedOSPlatform("windows")]
    private nint WindowProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WmWtsSessionChange)
        {
            HandleSessionChange((int)wParam);
        }
        else if (msg == WmPowerBroadcast && (int)wParam == PbtApmSuspend)
        {
            DispatchSystemLocked(SystemLockReason.SessionLock);
        }
        else if (msg == WmClose)
        {
            _ = Interlocked.Exchange(ref _hwnd, nint.Zero);
            _ = DestroyWindow(hwnd);
            return nint.Zero;
        }
        else if (msg == WmDestroy)
        {
            if (_wtsRegistered)
            {
                _ = WtsUnRegisterSessionNotification(hwnd);
                _wtsRegistered = false;
            }

            PostQuitMessage(0);
            return nint.Zero;
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void HandleSessionChange(int reason)
    {
        if (reason == WtsSessionLock)
        {
            DispatchSystemLocked(SystemLockReason.SessionLock);
        }
        else if (reason == WtsRemoteDisconnect)
        {
            DispatchSystemLocked(SystemLockReason.RemoteDisconnect);
        }
    }

    private void DispatchSystemLocked(SystemLockReason reason)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        var handler = SystemLocked;
        if (handler is null)
        {
            return;
        }

        ThreadPool.QueueUserWorkItem(static state =>
        {
            var (callback, lockReason) = ((Action<SystemLockReason>, SystemLockReason))state!;
            try
            {
                callback(lockReason);
            }
            catch (Exception ex)
            {
                Trace.TraceError($"SystemLocked handler failed with {ex.GetType().Name}.");
            }
        }, (handler, reason));
    }

    private delegate nint WndProcDelegate(nint hwnd, uint msg, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassExW
    {
        public uint CbSize;
        public uint Style;
        public nint LpfnWndProc;
        public int CbClsExtra;
        public int CbWndExtra;
        public nint HInstance;
        public nint HIcon;
        public nint HCursor;
        public nint HbrBackground;
        public string? LpszMenuName;
        public string LpszClassName;
        public nint HIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint Hwnd;
        public uint Message;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public int PtX;
        public int PtY;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern ushort RegisterClassExW(ref WndClassExW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool UnregisterClassW(string lpClassName, nint hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight, nint hWndParent, nint hMenu, nint hInstance, nint lpParam);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool IsWindow(nint hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool DestroyWindow(nint hWnd);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetMessageW(out Msg lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool TranslateMessage(ref Msg lpMsg);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint DispatchMessageW(ref Msg lpMsg);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint DefWindowProcW(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool PostMessageW(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void PostQuitMessage(int nExitCode);

    [DllImport("wtsapi32.dll", EntryPoint = "WTSRegisterSessionNotification", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool WtsRegisterSessionNotification(nint hWnd, int dwFlags);

    [DllImport("wtsapi32.dll", EntryPoint = "WTSUnRegisterSessionNotification", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool WtsUnRegisterSessionNotification(nint hWnd);
}
