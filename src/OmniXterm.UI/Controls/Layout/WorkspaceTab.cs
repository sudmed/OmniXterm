using OmniXterm.Contracts.Layout;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Core.Layout;
using OmniXterm.UI.Controls.Terminal;

namespace OmniXterm.UI.Controls.Layout;

public sealed partial class WorkspaceTab : IAsyncDisposable
{
    private readonly SplitLayoutTreeService _treeService;
    private readonly Func<string, TerminalHostView> _hostFactory;
    private readonly Dictionary<string, TerminalHostView> _hosts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Action<string>> _titleHandlers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Action<bool, string?>> _loggingHandlers = new(StringComparer.Ordinal);

    private Action<TerminalHostView, LocalShellInfo?>? _paneInitialized;
    private long _paneSequence;
    private int _disposed;
    private string _title;

    public WorkspaceTab(
        string? tabId = null,
        string? title = null,
        SplitLayoutTreeService? treeService = null,
        Func<string, TerminalHostView>? terminalHostFactory = null,
        Action<TerminalHostView, LocalShellInfo?>? paneInitialized = null,
        LocalShellInfo? initialShell = null)
    {
        TabId = string.IsNullOrWhiteSpace(tabId) ? $"tab-{Guid.NewGuid():N}" : tabId;
        _title = string.IsNullOrWhiteSpace(title) ? "Terminal" : title;
        _treeService = treeService ?? new SplitLayoutTreeService();
        _hostFactory = terminalHostFactory ?? (_ => new TerminalHostView());
        _paneInitialized = paneInitialized;

        string initialPaneId = NextPaneId();
        RootNode = _treeService.CreateSingle(initialPaneId, TabId);
        FocusedPaneId = initialPaneId;
        RegisterHost(initialPaneId, CreateHost(initialPaneId, initialShell));
    }

    internal Action<TerminalHostView, LocalShellInfo?>? PaneInitialized
    {
        get => _paneInitialized;
        set => _paneInitialized = value;
    }

    public string TabId { get; }

    public string Title
    {
        get => _title;
        set
        {
            if (string.IsNullOrWhiteSpace(value) || string.Equals(_title, value, StringComparison.Ordinal))
            {
                return;
            }

            _title = value;
            TitleChanged?.Invoke(_title);
        }
    }

    public ISplitLayoutNode RootNode { get; private set; }

    public string FocusedPaneId { get; private set; }

    public int PaneCount => _hosts.Count;

    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public IReadOnlyDictionary<string, TerminalHostView> Hosts => _hosts;

    public TerminalHostView? ActiveTerminalHost =>
        _hosts.TryGetValue(FocusedPaneId, out TerminalHostView? host) ? host : null;

    public bool HasAttachedSessions => _hosts.Values.Any(h => h.HasAttachedSession);

    public bool HasActiveSessionLoggers => _hosts.Values.Any(h => h.IsSessionLoggingActive);

    public event Action? LayoutChanged;

    public event Action<string, double>? BranchResized;

    public event Action<string>? FocusChanged;

    public event Action<string>? TitleChanged;

    public event Action<bool, string?>? ActivePaneLoggingStateChanged;

    public TerminalHostView GetHost(string paneId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(paneId);
        return _hosts.TryGetValue(paneId, out TerminalHostView? host)
            ? host
            : throw new KeyNotFoundException($"Pane '{paneId}' is not registered in tab '{TabId}'.");
    }

    public bool TryGetHost(string paneId, out TerminalHostView? host) =>
        _hosts.TryGetValue(paneId, out host);

    public IReadOnlyList<SplitLeafNode> GetLeaves() => _treeService.GetLeaves(RootNode);

    public string SplitFocusedPane(
        SplitOrientation orientation,
        double ratio = SplitLayoutTreeService.DefaultSplitRatio,
        LocalShellInfo? shell = null)
    {
        return SplitPane(FocusedPaneId, orientation, ratio, shell);
    }

    public string SplitPane(
        string targetPaneId,
        SplitOrientation orientation,
        double ratio = SplitLayoutTreeService.DefaultSplitRatio,
        LocalShellInfo? shell = null)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPaneId);

        string newPaneId = NextPaneId();
        RootNode = _treeService.SplitPane(RootNode, targetPaneId, orientation, newPaneId, ratio);
        RegisterHost(newPaneId, CreateHost(newPaneId, shell));
        FocusedPaneId = newPaneId;

        LayoutChanged?.Invoke();
        FocusChanged?.Invoke(FocusedPaneId);
        NotifyActivePaneLoggingState();
        ActiveTerminalHost?.TerminalControl.Focus();
        return newPaneId;
    }

    public Task<bool> CloseFocusedPaneAsync() => ClosePaneAsync(FocusedPaneId);

    public async Task<bool> ClosePaneAsync(string paneId)
    {
        if (IsDisposed || string.IsNullOrWhiteSpace(paneId))
        {
            return false;
        }

        ISplitLayoutNode? nextRoot = _treeService.ClosePane(RootNode, paneId);
        if (nextRoot is null || ReferenceEquals(nextRoot, RootNode))
        {
            return false;
        }

        string? fallbackFocus = ResolveNextFocusAfterClose(paneId, nextRoot);
        TerminalHostView? removedHost = UnregisterHost(paneId);

        RootNode = nextRoot;
        if (!string.IsNullOrWhiteSpace(fallbackFocus))
        {
            FocusedPaneId = fallbackFocus;
        }

        LayoutChanged?.Invoke();
        FocusChanged?.Invoke(FocusedPaneId);
        NotifyActivePaneLoggingState();
        ActiveTerminalHost?.TerminalControl.Focus();

        if (removedHost is not null)
        {
            await removedHost.DisposeAsync().ConfigureAwait(true);
        }

        return true;
    }

    public void ResizeBranch(string branchNodeId, double newRatio)
    {
        if (IsDisposed || string.IsNullOrWhiteSpace(branchNodeId))
        {
            return;
        }

        double sanitized = SplitLayoutTreeService.SanitizeRatio(newRatio);
        ISplitLayoutNode updated = _treeService.ResizeBranch(RootNode, branchNodeId, sanitized);
        if (ReferenceEquals(updated, RootNode))
        {
            return;
        }

        RootNode = updated;
        BranchResized?.Invoke(branchNodeId, sanitized);
    }

    public async Task ApplyGridPresetAsync(GridLayoutPreset preset)
    {
        ThrowIfDisposed();

        IReadOnlyList<SplitLeafNode> existingLeaves = _treeService.GetLeaves(RootNode);
        ISplitLayoutNode presetRoot = _treeService.CreatePreset(
            preset,
            index => index < existingLeaves.Count ? existingLeaves[index].PaneId : NextPaneId());

        IReadOnlyList<SplitLeafNode> newLeaves = _treeService.GetLeaves(presetRoot);
        var retainedIds = new HashSet<string>(newLeaves.Select(l => l.PaneId), StringComparer.Ordinal);
        List<TerminalHostView> removedHosts = CollectRemovedHosts(retainedIds);

        foreach (SplitLeafNode leaf in newLeaves)
        {
            if (!_hosts.ContainsKey(leaf.PaneId))
            {
                RegisterHost(leaf.PaneId, CreateHost(leaf.PaneId, shell: null));
            }
        }

        RootNode = presetRoot;
        if (!retainedIds.Contains(FocusedPaneId) && newLeaves.Count > 0)
        {
            FocusedPaneId = newLeaves[0].PaneId;
        }

        LayoutChanged?.Invoke();
        FocusChanged?.Invoke(FocusedPaneId);
        NotifyActivePaneLoggingState();
        ActiveTerminalHost?.TerminalControl.Focus();

        await LayoutDisposal.DisposeAllAsync(removedHosts, static host => host.DisposeAsync()).ConfigureAwait(true);
    }

    public bool FocusPane(string paneId)
    {
        if (IsDisposed || string.IsNullOrWhiteSpace(paneId) || !_hosts.ContainsKey(paneId))
        {
            return false;
        }

        bool changed = !string.Equals(FocusedPaneId, paneId, StringComparison.Ordinal);
        FocusedPaneId = paneId;
        _hosts[paneId].TerminalControl.Focus();

        if (changed)
        {
            FocusChanged?.Invoke(FocusedPaneId);
            NotifyActivePaneLoggingState();
        }

        return true;
    }

    public bool MoveFocus(FocusDirection direction)
    {
        if (IsDisposed)
        {
            return false;
        }

        string? adjacent = _treeService.GetAdjacentPaneId(RootNode, FocusedPaneId, direction);
        return adjacent is not null && FocusPane(adjacent);
    }

    public WorkspaceTabDescriptor ToDescriptor(string windowId, bool isFocusMode)
    {
        return new WorkspaceTabDescriptor(
            TabId,
            Title,
            windowId,
            RootNode,
            FocusedPaneId,
            isFocusMode);
    }
}
