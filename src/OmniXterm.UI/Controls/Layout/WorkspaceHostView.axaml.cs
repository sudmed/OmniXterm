using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using OmniXterm.Contracts.Layout;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Core.Layout;
using OmniXterm.UI.Controls.Terminal;

namespace OmniXterm.UI.Controls.Layout;

public sealed partial class WorkspaceHostView : UserControl, IAsyncDisposable
{
    public const double TearOffDragThreshold = 28.0;

    private readonly SplitLayoutTreeService _treeService = new();
    private readonly WorkspacePaneSessionManager _sessionManager = new();
    private readonly List<WorkspaceTab> _tabs = [];
    private readonly Dictionary<string, Action<string>> _tabTitleHandlers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Border> _tabItemBorders = new(StringComparer.Ordinal);

    private WorkspaceTab? _activeTab;
    private int _tabCounter;
    private int _disposed;
    private bool _isFocusMode;

    public WorkspaceHostView()
    {
        InitializeComponent();
        AssignAutomationIds();
        InitializeShellPicker();
        AddHandler(KeyDownEvent, OnWorkspaceKeyDown, RoutingStrategies.Tunnel);
    }

    public IReadOnlyList<WorkspaceTab> Tabs => _tabs;

    public WorkspaceTab? ActiveTab => _activeTab;

    public TerminalHostView? ActiveTerminalHost => _activeTab?.ActiveTerminalHost;

    public SplitPaneContainer SplitContainer => PaneContainer;

    public bool IsFocusMode => _isFocusMode;

    public bool IsTabStripVisible => TabStripChrome.IsVisible;

    public bool HasAttachedSessions => _tabs.Any(t => t.HasAttachedSessions);

    public Func<string, TerminalHostView>? TerminalHostFactory { get; set; }

    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public event Action<WorkspaceTab?>? ActiveTabChanged;

    public event Action<string>? ActiveTabTitleChanged;

    public event Action<bool>? FocusModeChanged;

    public event Action<WorkspaceTab, PixelPoint?>? TabTearOffRequested;

    public event Action? LastTabClosed;

    public WorkspaceTab CreateNewTab(string? title = null, bool select = true, LocalShellInfo? shell = null)
    {
        ThrowIfDisposed();

        int number = Interlocked.Increment(ref _tabCounter);
        string resolvedTitle = !string.IsNullOrWhiteSpace(title)
            ? title
            : shell is not null ? shell.DisplayName : $"Terminal {number}";
        var tab = new WorkspaceTab(
            title: resolvedTitle,
            treeService: _treeService,
            terminalHostFactory: TerminalHostFactory,
            paneInitialized: OnPaneInitialized,
            initialShell: shell);

        AddExistingTab(tab, select);
        return tab;
    }

    public void AddExistingTab(WorkspaceTab tab, bool select = true)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(tab);

        if (_tabs.Any(t => string.Equals(t.TabId, tab.TabId, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException($"Tab '{tab.TabId}' is already owned by this workspace.");
        }

        _tabs.Add(tab);
        tab.PaneInitialized = OnPaneInitialized;
        SubscribeTab(tab);

        if (select || _activeTab is null)
        {
            SetActiveTab(tab);
        }
        else
        {
            RebuildTabStrip();
        }
    }

    public WorkspaceTab? DetachTab(string tabId)
    {
        if (IsDisposed || string.IsNullOrWhiteSpace(tabId))
        {
            return null;
        }

        int index = FindTabIndex(tabId);
        if (index < 0)
        {
            return null;
        }

        WorkspaceTab tab = _tabs[index];
        bool wasActive = ReferenceEquals(_activeTab, tab);
        if (wasActive)
        {
            PaneContainer.DetachCurrentTab();
        }

        UnsubscribeTab(tab);
        tab.PaneInitialized = null;
        _tabs.RemoveAt(index);

        if (wasActive)
        {
            WorkspaceTab? nextTab = _tabs.Count > 0 ? _tabs[Math.Min(index, _tabs.Count - 1)] : null;
            SetActiveTab(nextTab);
        }
        else
        {
            RebuildTabStrip();
        }

        return tab;
    }

    public bool SelectTab(string tabId)
    {
        if (IsDisposed || string.IsNullOrWhiteSpace(tabId))
        {
            return false;
        }

        int index = FindTabIndex(tabId);
        if (index < 0)
        {
            return false;
        }

        WorkspaceTab target = _tabs[index];
        if (!ReferenceEquals(_activeTab, target))
        {
            SetActiveTab(target);
        }

        return true;
    }

    public async Task<bool> CloseTabAsync(string tabId)
    {
        WorkspaceTab? detached = DetachTab(tabId);
        if (detached is null)
        {
            return false;
        }

        await detached.DisposeAsync().ConfigureAwait(true);

        if (_tabs.Count == 0 && !IsDisposed)
        {
            LastTabClosed?.Invoke();
        }

        return true;
    }

    public string SplitActivePane(SplitOrientation orientation, double ratio = SplitLayoutTreeService.DefaultSplitRatio)
    {
        ThrowIfDisposed();
        if (_activeTab is null)
        {
            throw new InvalidOperationException("No active tab is available to split.");
        }

        return _activeTab.SplitFocusedPane(orientation, ratio);
    }

    public Task<bool> CloseActivePaneAsync()
    {
        if (IsDisposed || _activeTab is null)
        {
            return Task.FromResult(false);
        }

        return _activeTab.CloseFocusedPaneAsync();
    }

    public Task ApplyGridPresetAsync(GridLayoutPreset preset)
    {
        ThrowIfDisposed();
        if (_activeTab is null)
        {
            return Task.CompletedTask;
        }

        return _activeTab.ApplyGridPresetAsync(preset);
    }

    public bool MoveFocus(FocusDirection direction)
    {
        return !IsDisposed && _activeTab is not null && _activeTab.MoveFocus(direction);
    }

    public void SetFocusMode(bool enabled)
    {
        if (_isFocusMode == enabled)
        {
            return;
        }

        _isFocusMode = enabled;
        TabStripChrome.IsVisible = !_isFocusMode;
        FocusModeChanged?.Invoke(_isFocusMode);
    }

    public void ToggleFocusMode() => SetFocusMode(!_isFocusMode);

    public bool TriggerTearOff(string tabId, PixelPoint? targetScreenPoint = null)
    {
        int index = FindTabIndex(tabId);
        if (index < 0)
        {
            return false;
        }

        TabTearOffRequested?.Invoke(_tabs[index], targetScreenPoint);
        return true;
    }

    public Border? TryGetTabItemBorder(string tabId) =>
        _tabItemBorders.TryGetValue(tabId, out Border? border) ? border : null;

    public void DisposeSyncResources()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        UnsubscribeShellPicker();
        _sessionManager.CancelSync();
        List<WorkspaceTab> tabs = ReleaseAllTabs();
        LayoutDisposal.DisposeAllSync(tabs, static tab => tab.DisposeSyncResources());
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        UnsubscribeShellPicker();
        await _sessionManager.CancelAndDrainAsync().ConfigureAwait(true);
        List<WorkspaceTab> tabs = ReleaseAllTabs();
        await LayoutDisposal.DisposeAllAsync(tabs, static tab => tab.DisposeAsync()).ConfigureAwait(true);
    }

    private void SetActiveTab(WorkspaceTab? tab)
    {
        _activeTab = tab;
        PaneContainer.AttachTab(tab);
        RebuildTabStrip();

        ActiveTabChanged?.Invoke(tab);
        SyncActiveTabLoggingIndicator();
        if (tab is not null)
        {
            ActiveTabTitleChanged?.Invoke(tab.Title);
            tab.ActiveTerminalHost?.TerminalControl.Focus();
        }
    }

    private List<WorkspaceTab> ReleaseAllTabs()
    {
        ResetTabDragState();
        PaneContainer.DetachCurrentTab();
        var tabs = new List<WorkspaceTab>(_tabs);
        foreach (WorkspaceTab tab in tabs)
        {
            UnsubscribeTab(tab);
        }

        _tabs.Clear();
        _activeTab = null;
        _tabItemBorders.Clear();
        TabItemsPanel.Children.Clear();
        return tabs;
    }

    private void SubscribeTab(WorkspaceTab tab)
    {
        Action<string> handler = title => OnTabTitleChanged(tab, title);
        _tabTitleHandlers[tab.TabId] = handler;
        tab.TitleChanged += handler;
        SubscribeTabLogging(tab);
    }

    private void UnsubscribeTab(WorkspaceTab tab)
    {
        if (_tabTitleHandlers.Remove(tab.TabId, out Action<string>? handler))
        {
            tab.TitleChanged -= handler;
        }

        UnsubscribeTabLogging(tab);
    }

    private void OnTabTitleChanged(WorkspaceTab tab, string newTitle)
    {
        RebuildTabStrip();
        if (ReferenceEquals(tab, _activeTab))
        {
            ActiveTabTitleChanged?.Invoke(newTitle);
        }
    }

    private int FindTabIndex(string tabId)
    {
        for (int i = 0; i < _tabs.Count; i++)
        {
            if (string.Equals(_tabs[i].TabId, tabId, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
    }
}
