using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using OmniXterm.Core;
using OmniXterm.UI.Controls.Layout;
using OmniXterm.UI.Controls.Terminal;
using OmniXterm.UI.Platform;
using OmniXterm.UI.ViewModels;

namespace OmniXterm.UI.Views;

public sealed partial class MainWindow : Window
{
    private const double DefaultSidebarWidth = 260.0;

    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly WorkspaceWindowCoordinator _coordinator;
    private readonly bool _hasInitialTab;

    private TerminalHostView _lastActiveTerminalHost;
    private Task? _shellStartTask;
    private bool _isShutdownInProgress;
    private bool _isShutdownComplete;

    public MainWindow()
        : this(PortableRuntimePaths.Resolve().IsPortableMode)
    {
    }

    public MainWindow(bool isPortableMode)
        : this(isPortableMode, WorkspaceWindowCoordinator.Shared, initialTab: null, terminalHostFactory: null)
    {
    }

    public MainWindow(
        bool isPortableMode,
        WorkspaceWindowCoordinator coordinator,
        WorkspaceTab? initialTab = null,
        Func<string, TerminalHostView>? terminalHostFactory = null)
    {
        ArgumentNullException.ThrowIfNull(coordinator);

        IsPortableMode = isPortableMode;
        _coordinator = coordinator;
        _hasInitialTab = initialTab is not null;

        InitializeComponent();
        AutomationProperties.SetAutomationId(this, "OmniXtermMainWindow");

        WorkspaceHost.TerminalHostFactory = terminalHostFactory;
        WireWorkspaceEvents();

        if (initialTab is not null)
        {
            AutoStartLocalShell = false;
            WorkspaceHost.AddExistingTab(initialTab, select: true);
        }
        else
        {
            WorkspaceHost.CreateNewTab("Terminal 1", select: true);
        }

        _lastActiveTerminalHost = WorkspaceHost.ActiveTerminalHost
            ?? throw new InvalidOperationException("Initial workspace tab must provide an active terminal host.");

        _coordinator.RegisterWindow(this);
    }

    public bool IsPortableMode { get; }

    public bool IsDarkTitleBarApplied { get; private set; }

    public bool AutoStartLocalShell { get; set; } = true;

    public WorkspaceHostView Workspace => WorkspaceHost;

    public WorkspaceWindowCoordinator Coordinator => _coordinator;

    public bool IsFocusMode => WorkspaceHost.IsFocusMode;

    public bool IsSidebarVisible => SidebarChrome.IsVisible;

    public bool IsStatusBarVisible => StatusBarChrome.IsVisible;

    public bool IsClosingOrClosed => _isShutdownInProgress || _isShutdownComplete || WorkspaceHost.IsDisposed;

    public TerminalHostView PrimaryTerminalHost
    {
        get
        {
            if (WorkspaceHost.ActiveTerminalHost is { } activeHost)
            {
                _lastActiveTerminalHost = activeHost;
                return activeHost;
            }

            return _lastActiveTerminalHost;
        }
    }

    public TerminalHostView TerminalHost => PrimaryTerminalHost;

    public void SetFocusMode(bool enabled) => WorkspaceHost.SetFocusMode(enabled);

    public void ToggleFocusMode() => WorkspaceHost.ToggleFocusMode();

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        ApplyNativeChrome();
        WorkspaceHost.ActiveTerminalHost?.TerminalControl.Focus();

        if (AutoStartLocalShell &&
            !_hasInitialTab &&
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
            WorkspaceHost.HasAttachedSessions ||
            (_shellStartTask is not null && !_shellStartTask.IsCompleted);

        if (requiresAsyncCleanup)
        {
            e.Cancel = true;
            _isShutdownInProgress = true;
            _ = DisposeWorkspaceAndCloseAsync();
            return;
        }

        _isShutdownComplete = true;
        UnwireWorkspaceEvents();
        WorkspaceHost.DisposeSyncResources();
        _lifetimeCts.Dispose();
    }

    private void WireWorkspaceEvents()
    {
        WorkspaceHost.ActiveTabChanged += OnActiveTabChanged;
        WorkspaceHost.FocusModeChanged += OnFocusModeChanged;
        WorkspaceHost.TabTearOffRequested += OnTabTearOffRequested;
        WorkspaceHost.LastTabClosed += OnLastTabClosed;
        WorkspaceHost.ActiveTabTitleChanged += OnActiveTabTitleChanged;
    }

    private void UnwireWorkspaceEvents()
    {
        WorkspaceHost.ActiveTabChanged -= OnActiveTabChanged;
        WorkspaceHost.FocusModeChanged -= OnFocusModeChanged;
        WorkspaceHost.TabTearOffRequested -= OnTabTearOffRequested;
        WorkspaceHost.LastTabClosed -= OnLastTabClosed;
        WorkspaceHost.ActiveTabTitleChanged -= OnActiveTabTitleChanged;
    }

    private void OnActiveTabChanged(WorkspaceTab? tab)
    {
        if (tab?.ActiveTerminalHost is { } host)
        {
            _lastActiveTerminalHost = host;
        }
    }

    private void OnFocusModeChanged(bool isFocusMode)
    {
        SidebarChrome.IsVisible = !isFocusMode;
        StatusBarChrome.IsVisible = !isFocusMode;
        RootLayoutGrid.ColumnDefinitions[0].Width = isFocusMode
            ? new GridLength(0, GridUnitType.Pixel)
            : new GridLength(DefaultSidebarWidth, GridUnitType.Pixel);
    }

    private void OnTabTearOffRequested(WorkspaceTab tab, PixelPoint? screenPoint)
    {
        if (screenPoint.HasValue)
        {
            MainWindow? dockTarget = _coordinator.FindDockTarget(this, screenPoint.Value);
            if (dockTarget is not null)
            {
                _coordinator.DockTabInto(this, tab.TabId, dockTarget);
                return;
            }
        }

        if (WorkspaceHost.Tabs.Count > 1)
        {
            _coordinator.TearOffTab(this, tab.TabId, screenPoint);
        }
    }

    private void OnLastTabClosed()
    {
        if (!_isShutdownInProgress && !_isShutdownComplete)
        {
            Close();
        }
    }

    private void OnActiveTabTitleChanged(string tabTitle)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            vm.Title = AppMetadata.FormatWindowTitle(tabTitle);
        }
    }

    private void ApplyNativeChrome()
    {
        nint hwnd = TryGetPlatformHandle()?.Handle ?? nint.Zero;
        bool useDarkTitleBar = DataContext is not MainWindowViewModel vm || vm.IsDarkTitleBarEnabled;
        IsDarkTitleBarApplied = Win32DwmInterop.TryApplyDarkTitleBar(hwnd, useDarkTitleBar);
    }

    private async Task StartLocalShellSafelyAsync()
    {
        TerminalHostView? initialHost = WorkspaceHost.ActiveTerminalHost;
        if (initialHost is null)
        {
            return;
        }

        try
        {
            await initialHost.StartLocalShellAsync(ct: _lifetimeCts.Token).ConfigureAwait(true);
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

    private async Task DisposeWorkspaceAndCloseAsync()
    {
        UnwireWorkspaceEvents();
        try
        {
            if (_shellStartTask is not null)
            {
                await _shellStartTask.ConfigureAwait(true);
            }

            await WorkspaceHost.DisposeAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error disposing workspace sessions on close: {ex.Message}");
        }
        finally
        {
            _isShutdownComplete = true;
            _lifetimeCts.Dispose();
            Close();
        }
    }
}
