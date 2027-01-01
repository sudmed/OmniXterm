using Avalonia.Controls;
using Avalonia.Interactivity;

namespace OmniXterm.UI.Platform;

public static class Win32ModalChrome
{
    private static int _globalHandlerRegistered;

    public static void EnsureGlobalDarkTitleBarHook()
    {
        if (Interlocked.Exchange(ref _globalHandlerRegistered, 1) != 0)
        {
            return;
        }

        Window.WindowOpenedEvent.AddClassHandler<Window>(OnAnyWindowOpened, RoutingStrategies.Direct);
    }

    public static void ConfigureModal(Window window, bool canResize = false)
    {
        ArgumentNullException.ThrowIfNull(window);
        EnsureGlobalDarkTitleBarHook();

        window.CanMinimize = false;
        window.CanMaximize = false;
        window.CanResize = canResize;
        window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
    }

    public static bool ApplyDarkTitleBar(Window window, bool enabled = true)
    {
        ArgumentNullException.ThrowIfNull(window);
        nint hwnd = window.TryGetPlatformHandle()?.Handle ?? nint.Zero;
        return Win32DwmInterop.TryApplyDarkTitleBar(hwnd, enabled);
    }

    private static void OnAnyWindowOpened(Window window, RoutedEventArgs e)
    {
        _ = ApplyDarkTitleBar(window, enabled: true);
    }
}
