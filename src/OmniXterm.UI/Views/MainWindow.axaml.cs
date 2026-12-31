using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using OmniXterm.UI.Controls.Terminal;
using OmniXterm.UI.Platform;
using OmniXterm.UI.ViewModels;

namespace OmniXterm.UI.Views;

public sealed partial class MainWindow : Window
{
    private readonly CancellationTokenSource _lifetimeCts = new();

    private Task? _shellStartTask;
    private bool _isShutdownInProgress;
    private bool _isShutdownComplete;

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

    public bool AutoStartLocalShell { get; set; } = true;

    public TerminalHostView TerminalHost => PrimaryTerminalHost;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        ApplyNativeChrome();
        PrimaryTerminalHost.TerminalControl.Focus();

        if (AutoStartLocalShell &&
            Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime)
        {
            _shellStartTask = StartLocalShellSafelyAsync();
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_isShutdownComplete)
        {
            return;
        }

        if (_isShutdownInProgress)
        {
            e.Cancel = true;
            return;
        }

        _lifetimeCts.Cancel();

        bool requiresAsyncCleanup =
            PrimaryTerminalHost.HasAttachedSession ||
            (_shellStartTask is not null && !_shellStartTask.IsCompleted);

        if (requiresAsyncCleanup)
        {
            e.Cancel = true;
            _isShutdownInProgress = true;
            _ = DisposeTerminalAndCloseAsync();
            return;
        }

        _isShutdownComplete = true;
        PrimaryTerminalHost.DisposeSyncResources();
        _lifetimeCts.Dispose();
    }

    private void ApplyNativeChrome()
    {
        nint hwnd = TryGetPlatformHandle()?.Handle ?? nint.Zero;
        bool useDarkTitleBar = DataContext is not MainWindowViewModel vm || vm.IsDarkTitleBarEnabled;
        IsDarkTitleBarApplied = Win32DwmInterop.TryApplyDarkTitleBar(hwnd, useDarkTitleBar);
    }

    private async Task StartLocalShellSafelyAsync()
    {
        try
        {
            await PrimaryTerminalHost.StartLocalShellAsync(ct: _lifetimeCts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            Debug.WriteLine("Local shell startup cancelled during window shutdown.");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to start local shell: {ex.Message}");
        }
    }

    private async Task DisposeTerminalAndCloseAsync()
    {
        try
        {
            if (_shellStartTask is not null)
            {
                await _shellStartTask.ConfigureAwait(true);
            }

            await PrimaryTerminalHost.DisposeAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error disposing terminal session on close: {ex.Message}");
        }
        finally
        {
            _isShutdownComplete = true;
            _lifetimeCts.Dispose();
            Close();
        }
    }
}
