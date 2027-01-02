using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Core;
using OmniXterm.UI.Composition;
using OmniXterm.UI.Controls.Layout;
using OmniXterm.UI.Controls.Terminal;
using OmniXterm.UI.Platform;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.Views.SessionTree;

namespace OmniXterm.UI.Views;

public sealed partial class MainWindow : Window
{
    private const double DefaultSidebarWidth = 268.0;

    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly WorkspaceWindowCoordinator _coordinator;
    private readonly AppCompositionRoot? _compositionRoot;
    private readonly bool _hasInitialTab;

    private TerminalHostView _lastActiveTerminalHost;
    private Task? _shellStartTask;
    private Task? _sessionsInitTask;
    private bool _hasCustomShellDetector;
    private bool _hasCustomPtyFactory;
    private bool _isSidebarCollapsed;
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
        Func<string, TerminalHostView>? terminalHostFactory = null,
        ILocalShellDetector? shellDetector = null,
        IPtySessionFactory? ptySessionFactory = null)
        : this(
            compositionRoot: null,
            viewModel: null,
            isPortableMode: isPortableMode,
            coordinator: coordinator,
            initialTab: initialTab,
            terminalHostFactory: terminalHostFactory,
            shellDetector: shellDetector,
            ptySessionFactory: ptySessionFactory,
            hasShellDetectorOverride: shellDetector is not null,
            hasPtyFactoryOverride: ptySessionFactory is not null)
    {
    }

    internal MainWindow(
        AppCompositionRoot compositionRoot,
        MainWindowViewModel viewModel,
        WorkspaceWindowCoordinator coordinator,
        WorkspaceTab? initialTab = null,
        Func<string, TerminalHostView>? terminalHostFactory = null,
        ILocalShellDetector? shellDetector = null,
        IPtySessionFactory? ptySessionFactory = null,
        bool hasShellDetectorOverride = false,
        bool hasPtyFactoryOverride = false)
        : this(
            compositionRoot: compositionRoot,
            viewModel: viewModel,
            isPortableMode: compositionRoot.IsPortableMode,
            coordinator: coordinator,
            initialTab: initialTab,
            terminalHostFactory: terminalHostFactory,
            shellDetector: shellDetector,
            ptySessionFactory: ptySessionFactory,
            hasShellDetectorOverride: hasShellDetectorOverride,
            hasPtyFactoryOverride: hasPtyFactoryOverride)
    {
    }

    private MainWindow(
        AppCompositionRoot? compositionRoot,
        MainWindowViewModel? viewModel,
        bool isPortableMode,
        WorkspaceWindowCoordinator coordinator,
        WorkspaceTab? initialTab,
        Func<string, TerminalHostView>? terminalHostFactory,
        ILocalShellDetector? shellDetector,
        IPtySessionFactory? ptySessionFactory,
        bool hasShellDetectorOverride,
        bool hasPtyFactoryOverride)
    {
        ArgumentNullException.ThrowIfNull(coordinator);

        _compositionRoot = compositionRoot;
        IsPortableMode = isPortableMode;
        _coordinator = coordinator;
        _hasInitialTab = initialTab is not null;

        InitializeComponent();
        AutomationProperties.SetAutomationId(this, "OmniXtermMainWindow");
        if (viewModel is not null)
        {
            DataContext = viewModel;
        }

        ConfigureWorkspaceDependencies(
            terminalHostFactory,
            shellDetector,
            ptySessionFactory,
            hasShellDetectorOverride,
            hasPtyFactoryOverride);
        WireWorkspaceEvents();
        WireSessionTreeEvents();
        WireSftpEvents();
        WireHostHealthEvents();
        InitializeSidebarShells();
        _lastActiveTerminalHost = InitializeInitialWorkspaceTab(initialTab);
        _coordinator.RegisterWindow(this);
    }

    public AppCompositionRoot? CompositionRoot => _compositionRoot;

    public bool IsPortableMode { get; }

    public bool IsDarkTitleBarApplied { get; private set; }

    public bool AutoStartLocalShell { get; set; } = true;

    public ILocalShellDetector ShellDetector
    {
        get => WorkspaceHost.ShellDetector;
        set
        {
            WorkspaceHost.ShellDetector = value;
            _hasCustomShellDetector = value is not null;
        }
    }

    public IPtySessionFactory PtySessionFactory
    {
        get => WorkspaceHost.PtySessionFactory;
        set
        {
            WorkspaceHost.PtySessionFactory = value;
            _hasCustomPtyFactory = value is not null;
        }
    }

    public IReadOnlyList<LocalShellInfo> DetectedShells => WorkspaceHost.DetectedShells;

    public SessionTreeView SessionTreeView => SessionTreeControl;

    public WorkspaceHomeView WorkspaceHomeView => WorkspaceHomeControl;

    public bool IsHomeViewVisible => WorkspaceHomeContainer.IsVisible;

    internal ILocalShellDetector? CustomShellDetector => _hasCustomShellDetector ? ShellDetector : null;

    internal IPtySessionFactory? CustomPtySessionFactory => _hasCustomPtyFactory ? PtySessionFactory : null;

    public WorkspaceHostView Workspace => WorkspaceHost;

    public WorkspaceWindowCoordinator Coordinator => _coordinator;

    public bool IsFocusMode => WorkspaceHost.IsFocusMode;

    public bool IsSidebarVisible => SidebarChrome.IsVisible;

    public bool IsSidebarCollapsed => _isSidebarCollapsed;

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

        bool isDesktopLifetime = Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime;
        bool shouldAutoStart = AutoStartLocalShell && (_hasCustomPtyFactory || isDesktopLifetime);
        bool shouldDetectShells = _hasCustomShellDetector || shouldAutoStart || isDesktopLifetime;

        WorkspaceHost.AutoStartPaneSessions = shouldAutoStart;
        if (shouldDetectShells || shouldAutoStart)
        {
            _shellStartTask = InitializeWorkspaceSessionsAsync(shouldDetectShells, shouldAutoStart);
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (!_isShutdownInProgress && !_isShutdownComplete && !_lifetimeCts.IsCancellationRequested)
            {
                _sessionsInitTask = InitializeSessionTreeAsync();
            }
        });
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
            WorkspaceHost.HasActiveSessionLoggers ||
            WorkspaceHost.HasPendingSessionStarts ||
            HasPendingSshLaunches ||
            HasActiveSshBindings ||
            (_shellStartTask is not null && !_shellStartTask.IsCompleted) ||
            (_sessionsInitTask is not null && !_sessionsInitTask.IsCompleted);

        if (requiresAsyncCleanup)
        {
            e.Cancel = true;
            _isShutdownInProgress = true;
            _ = DisposeWorkspaceAndCloseAsync();
            return;
        }

        _isShutdownComplete = true;
        UnwireWorkspaceEvents();
        UnwireSessionTreeEvents();
        UnwireSftpEvents();
        UnwireHostHealthEvents();
        WorkspaceHost.DisposeSyncResources();
        DisposeViewModel();
        _lifetimeCts.Dispose();
    }

    private void ApplyNativeChrome()
    {
        nint hwnd = TryGetPlatformHandle()?.Handle ?? nint.Zero;
        bool useDarkTitleBar = DataContext is not MainWindowViewModel vm || vm.IsDarkTitleBarEnabled;
        IsDarkTitleBarApplied = Win32DwmInterop.TryApplyDarkTitleBar(hwnd, useDarkTitleBar);
    }

    private async Task InitializeWorkspaceSessionsAsync(bool shouldDetectShells, bool shouldAutoStart)
    {
        try
        {
            if (shouldDetectShells && WorkspaceHost.DetectedShells.Count == 0)
            {
                await WorkspaceHost.RefreshDetectedShellsAsync(_lifetimeCts.Token).ConfigureAwait(true);
            }

            if (shouldAutoStart && !_hasInitialTab)
            {
                await WorkspaceHost.EnsureAllPanesStartedAsync(_lifetimeCts.Token).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            Debug.WriteLine("Workspace session initialization cancelled during window shutdown.");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to initialize workspace sessions: {ex.Message}");
        }
    }

    private async Task DisposeWorkspaceAndCloseAsync()
    {
        UnwireWorkspaceEvents();
        UnwireSessionTreeEvents();
        UnwireSftpEvents();
        try
        {
            if (_shellStartTask is not null)
            {
                await _shellStartTask.ConfigureAwait(true);
            }

            await WaitForPendingSshLaunchesAsync().ConfigureAwait(true);
            await DisposeAllSftpBindingsAsync().ConfigureAwait(true);
            await WorkspaceHost.DisposeAsync().ConfigureAwait(true);

            if (_sessionsInitTask is not null)
            {
                await _sessionsInitTask.ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error disposing workspace sessions on close: {ex.Message}");
        }
        finally
        {
            UnwireHostHealthEvents();
            _isShutdownComplete = true;
            DisposeViewModel();
            _lifetimeCts.Dispose();
            Close();
        }
    }

    private void DisposeViewModel()
    {
        if (DataContext is MainWindowViewModel vm)
        {
            vm.Dispose();
        }
    }
}
