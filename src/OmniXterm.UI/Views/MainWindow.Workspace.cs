using Avalonia;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Core;
using OmniXterm.UI.Controls.Layout;
using OmniXterm.UI.Controls.Terminal;
using OmniXterm.UI.ViewModels;

namespace OmniXterm.UI.Views;

public sealed partial class MainWindow
{
    private void ConfigureWorkspaceDependencies(
        Func<string, TerminalHostView>? terminalHostFactory,
        ILocalShellDetector? shellDetector,
        IPtySessionFactory? ptySessionFactory,
        bool hasShellDetectorOverride,
        bool hasPtyFactoryOverride)
    {
        WorkspaceHost.TerminalHostFactory = terminalHostFactory;
        if (shellDetector is not null)
        {
            WorkspaceHost.ShellDetector = shellDetector;
            _hasCustomShellDetector = hasShellDetectorOverride;
        }

        if (ptySessionFactory is not null)
        {
            WorkspaceHost.PtySessionFactory = ptySessionFactory;
            _hasCustomPtyFactory = hasPtyFactoryOverride;
        }

        if (_compositionRoot is not null)
        {
            WorkspaceHost.SessionLoggerFactory = _compositionRoot.SessionLoggerFactory;
            WorkspaceHost.DefaultLogDirectory = _compositionRoot.Paths.LogsDirectory;
            WorkspaceHost.SecretRedactor = _compositionRoot.SecretRedactor;
        }
    }

    private TerminalHostView InitializeInitialWorkspaceTab(WorkspaceTab? initialTab)
    {
        if (initialTab is not null)
        {
            AutoStartLocalShell = false;
            WorkspaceHost.AddExistingTab(initialTab, select: true);
        }
        else
        {
            WorkspaceHost.CreateNewTab("Terminal 1", select: true);
        }

        return WorkspaceHost.ActiveTerminalHost
            ?? throw new InvalidOperationException("Initial workspace tab must provide an active terminal host.");
    }

    private void WireWorkspaceEvents()
    {
        WorkspaceHost.ActiveTabChanged += OnActiveTabChanged;
        WorkspaceHost.FocusModeChanged += OnFocusModeChanged;
        WorkspaceHost.TabTearOffRequested += OnTabTearOffRequested;
        WorkspaceHost.LastTabClosed += OnLastTabClosed;
        WorkspaceHost.ActiveTabTitleChanged += OnActiveTabTitleChanged;
        WorkspaceHost.ActiveSessionLoggingStateChanged += OnActiveSessionLoggingStateChanged;
        WorkspaceHost.StatusNotificationRequested += SetStatus;
        WorkspaceHost.DetectedShellsChanged += OnWorkspaceDetectedShellsChanged;
        WorkspaceHost.SelectedDefaultShellChanged += OnWorkspaceSelectedDefaultShellChanged;
    }

    private void UnwireWorkspaceEvents()
    {
        WorkspaceHost.ActiveTabChanged -= OnActiveTabChanged;
        WorkspaceHost.FocusModeChanged -= OnFocusModeChanged;
        WorkspaceHost.TabTearOffRequested -= OnTabTearOffRequested;
        WorkspaceHost.LastTabClosed -= OnLastTabClosed;
        WorkspaceHost.ActiveTabTitleChanged -= OnActiveTabTitleChanged;
        WorkspaceHost.ActiveSessionLoggingStateChanged -= OnActiveSessionLoggingStateChanged;
        WorkspaceHost.StatusNotificationRequested -= SetStatus;
        WorkspaceHost.DetectedShellsChanged -= OnWorkspaceDetectedShellsChanged;
        WorkspaceHost.SelectedDefaultShellChanged -= OnWorkspaceSelectedDefaultShellChanged;
    }

    private void OnActiveTabChanged(WorkspaceTab? tab)
    {
        if (tab?.ActiveTerminalHost is { } host)
        {
            _lastActiveTerminalHost = host;
            SetHomeViewVisible(false);
        }
        else if (WorkspaceHost.Tabs.Count == 0)
        {
            SetHomeViewVisible(true);
        }

        TrackSftpActiveTab(tab);
    }

    private void OnFocusModeChanged(bool isFocusMode)
    {
        StatusBarChrome.IsVisible = !isFocusMode;
        UpdateSidebarLayout();
        SyncHostHealthBarToActiveTerminalHost();
    }

    private void OnTabTearOffRequested(WorkspaceTab tab, PixelPoint? screenPoint)
    {
        if (screenPoint.HasValue)
        {
            MainWindow? dockTarget = _coordinator.FindDockTarget(this, screenPoint.Value);
            if (dockTarget is not null)
            {
                if (_coordinator.DockTabInto(this, tab.TabId, dockTarget))
                {
                    TransferSshBindingsForTab(tab, dockTarget);
                }

                return;
            }
        }

        if (WorkspaceHost.Tabs.Count > 1)
        {
            MainWindow? tornOff = _coordinator.TearOffTab(this, tab.TabId, screenPoint);
            if (tornOff is not null)
            {
                TransferSshBindingsForTab(tab, tornOff);
            }
        }
    }

    private void OnLastTabClosed()
    {
        if (!_isShutdownInProgress && !_isShutdownComplete)
        {
            SetHomeViewVisible(true);
        }
    }

    private void OnActiveTabTitleChanged(string tabTitle)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            vm.Title = AppMetadata.FormatWindowTitle(tabTitle);
        }
    }

    private void OnActiveSessionLoggingStateChanged(bool isActive, string? filePath)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            vm.IsSessionLoggingActive = isActive;
            vm.SessionLoggingLabel = isActive && !string.IsNullOrWhiteSpace(filePath)
                ? $"● LOG: {Path.GetFileName(filePath)}"
                : string.Empty;
        }
    }
}
