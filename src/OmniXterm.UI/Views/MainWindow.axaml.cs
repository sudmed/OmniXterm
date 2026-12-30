using Avalonia.Automation;
using Avalonia.Controls;
using OmniXterm.UI.Platform;
using OmniXterm.UI.ViewModels;

namespace OmniXterm.UI.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow()
        : this(PortableRuntimePaths.Resolve().IsPortableMode)
    {
    }

    public MainWindow(bool isPortableMode)
    {
        IsPortableMode = isPortableMode;
        InitializeComponent();
        AutomationProperties.SetAutomationId(this, "OmniXtermMainWindow");
    }

    public bool IsPortableMode { get; }

    public bool IsDarkTitleBarApplied { get; private set; }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        ApplyNativeChrome();
    }

    private void ApplyNativeChrome()
    {
        nint hwnd = TryGetPlatformHandle()?.Handle ?? nint.Zero;
        bool useDarkTitleBar = DataContext is not MainWindowViewModel vm || vm.IsDarkTitleBarEnabled;
        IsDarkTitleBarApplied = Win32DwmInterop.TryApplyDarkTitleBar(hwnd, useDarkTitleBar);
    }
}
