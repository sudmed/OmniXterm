using Avalonia.Automation;
using Avalonia.Controls;
using OmniXterm.Contracts.Layout;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Core.Layout;
using OmniXterm.UI.Controls.Terminal;

namespace OmniXterm.UI.Controls.Layout;

public sealed partial class WorkspaceHostView
{
    private readonly MenuFlyout _shellPickerFlyout = new()
    {
        Placement = PlacementMode.BottomEdgeAlignedLeft,
    };

    public ILocalShellDetector ShellDetector
    {
        get => _sessionManager.ShellDetector;
        set => _sessionManager.ShellDetector = value;
    }

    public IPtySessionFactory PtySessionFactory
    {
        get => _sessionManager.PtySessionFactory;
        set => _sessionManager.PtySessionFactory = value;
    }

    public bool AutoStartPaneSessions
    {
        get => _sessionManager.AutoStartSessions;
        set => _sessionManager.AutoStartSessions = value;
    }

    public bool HasPendingSessionStarts => _sessionManager.HasPendingStarts;

    public IReadOnlyList<LocalShellInfo> DetectedShells => _sessionManager.DetectedShells;

    public LocalShellInfo? SelectedDefaultShell
    {
        get => _sessionManager.SelectedDefaultShell;
        set => _sessionManager.SelectedDefaultShell = value;
    }

    public MenuFlyout ShellPickerFlyout => _shellPickerFlyout;

    public Button ShellPickerDropdownButton => ShellPickerButton;

    public event Action<IReadOnlyList<LocalShellInfo>>? DetectedShellsChanged;

    public event Action<LocalShellInfo?>? SelectedDefaultShellChanged;

    public Task<IReadOnlyList<LocalShellInfo>> RefreshDetectedShellsAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        return _sessionManager.RefreshShellsAsync(ct);
    }

    public Task EnsureAllPanesStartedAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        return _sessionManager.EnsureTabsStartedAsync(_tabs, ct);
    }

    public void ApplyShellSnapshot(IReadOnlyList<LocalShellInfo> shells, LocalShellInfo? selectedDefault)
    {
        ThrowIfDisposed();
        _sessionManager.ApplyShellSnapshot(shells, selectedDefault);
    }

    public WorkspaceTab OpenShellTab(LocalShellInfo shell, bool select = true)
    {
        ArgumentNullException.ThrowIfNull(shell);
        return CreateNewTab(title: shell.DisplayName, select: select, shell: shell);
    }

    public WorkspaceTab CreateRemoteTab(string title, bool select = true)
    {
        ThrowIfDisposed();

        int number = Interlocked.Increment(ref _tabCounter);
        string resolvedTitle = !string.IsNullOrWhiteSpace(title) ? title : $"SSH {number}";
        var tab = new WorkspaceTab(
            title: resolvedTitle,
            treeService: _treeService,
            terminalHostFactory: TerminalHostFactory,
            paneInitialized: OnRemotePaneInitialized,
            initialShell: null);

        AddExistingTab(tab, select);
        return tab;
    }

    public string SplitActivePaneWithShell(
        SplitOrientation orientation,
        LocalShellInfo shell,
        double ratio = SplitLayoutTreeService.DefaultSplitRatio)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(shell);
        if (_activeTab is null)
        {
            throw new InvalidOperationException("No active tab is available to split.");
        }

        return _activeTab.SplitFocusedPane(orientation, ratio, shell);
    }

    private void InitializeShellPicker()
    {
        ShellPickerButton.Flyout = _shellPickerFlyout;
        _sessionManager.DetectedShellsChanged += OnDetectedShellsChanged;
        _sessionManager.SelectedDefaultShellChanged += OnSelectedDefaultShellChanged;
        RebuildShellPickerMenu();
    }

    private void UnsubscribeShellPicker()
    {
        _sessionManager.DetectedShellsChanged -= OnDetectedShellsChanged;
        _sessionManager.SelectedDefaultShellChanged -= OnSelectedDefaultShellChanged;
    }

    private void OnPaneInitialized(TerminalHostView host, LocalShellInfo? explicitShell)
    {
        if (IsDisposed)
        {
            return;
        }

        _sessionManager.ConfigurePaneHost(host, explicitShell);
        _ = _sessionManager.BeginStartPaneSession(host, explicitShell);
    }

    private void OnRemotePaneInitialized(TerminalHostView host, LocalShellInfo? _)
    {
        if (IsDisposed)
        {
            return;
        }

        _sessionManager.ConfigurePaneHost(host, explicitShell: null);
        _sessionManager.MarkHostExternallyManaged(host);
    }

    private void OnDetectedShellsChanged(IReadOnlyList<LocalShellInfo> shells)
    {
        RebuildShellPickerMenu();
        DetectedShellsChanged?.Invoke(shells);
    }

    private void OnSelectedDefaultShellChanged(LocalShellInfo? shell)
    {
        RebuildShellPickerMenu();
        SelectedDefaultShellChanged?.Invoke(shell);
    }

    private void RebuildShellPickerMenu()
    {
        _shellPickerFlyout.Items.Clear();
        IReadOnlyList<LocalShellInfo> shells = _sessionManager.DetectedShells;
        if (shells.Count == 0)
        {
            _shellPickerFlyout.Items.Add(new MenuItem
            {
                Header = "No local shells detected",
                IsEnabled = false,
            });
            return;
        }

        LocalShellInfo? defaultShell = _sessionManager.SelectedDefaultShell;
        foreach (LocalShellInfo shell in shells)
        {
            bool isSelectedDefault = defaultShell is not null &&
                string.Equals(defaultShell.Id, shell.Id, StringComparison.Ordinal);
            var item = new MenuItem
            {
                Header = isSelectedDefault ? $"{shell.DisplayName} (Default)" : shell.DisplayName,
                Tag = shell,
            };
            AutomationProperties.SetAutomationId(item, $"ShellMenuItem_{shell.Id}");
            item.Click += (_, _) => OpenShellTab(shell);
            _shellPickerFlyout.Items.Add(item);
        }

        _shellPickerFlyout.Items.Add(new Separator());
        _shellPickerFlyout.Items.Add(BuildSplitSubMenu(
            "Split Horizontally With",
            "ShellPickerSplitHMenu",
            "ShellSplitHMenuItem_",
            SplitOrientation.Horizontal,
            shells));
        _shellPickerFlyout.Items.Add(BuildSplitSubMenu(
            "Split Vertically With",
            "ShellPickerSplitVMenu",
            "ShellSplitVMenuItem_",
            SplitOrientation.Vertical,
            shells));
        _shellPickerFlyout.Items.Add(BuildDefaultShellSubMenu(shells, defaultShell));
    }

    private MenuItem BuildSplitSubMenu(
        string header,
        string automationId,
        string itemAutomationPrefix,
        SplitOrientation orientation,
        IReadOnlyList<LocalShellInfo> shells)
    {
        var parent = new MenuItem { Header = header };
        AutomationProperties.SetAutomationId(parent, automationId);

        foreach (LocalShellInfo shell in shells)
        {
            var item = new MenuItem
            {
                Header = shell.DisplayName,
                Tag = shell,
            };
            AutomationProperties.SetAutomationId(item, $"{itemAutomationPrefix}{shell.Id}");
            item.Click += (_, _) =>
            {
                if (_activeTab is not null)
                {
                    SplitActivePaneWithShell(orientation, shell);
                }
                else
                {
                    OpenShellTab(shell);
                }
            };
            parent.Items.Add(item);
        }

        return parent;
    }

    private MenuItem BuildDefaultShellSubMenu(
        IReadOnlyList<LocalShellInfo> shells,
        LocalShellInfo? currentDefault)
    {
        var parent = new MenuItem { Header = "Set Default Shell" };
        AutomationProperties.SetAutomationId(parent, "ShellPickerDefaultMenu");

        foreach (LocalShellInfo shell in shells)
        {
            bool isCurrent = currentDefault is not null &&
                string.Equals(currentDefault.Id, shell.Id, StringComparison.Ordinal);
            var item = new MenuItem
            {
                Header = isCurrent ? $"● {shell.DisplayName}" : shell.DisplayName,
                Tag = shell,
            };
            AutomationProperties.SetAutomationId(item, $"ShellDefaultMenuItem_{shell.Id}");
            item.Click += (_, _) => SelectedDefaultShell = shell;
            parent.Items.Add(item);
        }

        return parent;
    }
}
