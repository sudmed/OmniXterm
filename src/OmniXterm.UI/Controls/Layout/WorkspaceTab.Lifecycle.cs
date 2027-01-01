using OmniXterm.Contracts.Layout;
using OmniXterm.Contracts.Protocols;
using OmniXterm.UI.Controls.Terminal;

namespace OmniXterm.UI.Controls.Layout;

public sealed partial class WorkspaceTab
{
    public void DisposeSyncResources()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        List<TerminalHostView> hosts = DetachAllHosts();
        LayoutDisposal.DisposeAllSync(hosts, static host => host.DisposeSyncResources());
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        List<TerminalHostView> hosts = DetachAllHosts();
        await LayoutDisposal.DisposeAllAsync(hosts, static host => host.DisposeAsync()).ConfigureAwait(true);
    }

    private TerminalHostView CreateHost(string paneId, LocalShellInfo? shell)
    {
        TerminalHostView host = _hostFactory(paneId);
        ArgumentNullException.ThrowIfNull(host);
        _paneInitialized?.Invoke(host, shell);
        return host;
    }

    private void RegisterHost(string paneId, TerminalHostView host)
    {
        _hosts[paneId] = host;
        Action<string> titleHandler = title => OnPaneTitleChanged(paneId, title);
        _titleHandlers[paneId] = titleHandler;
        host.TitleChanged += titleHandler;

        Action<bool, string?> loggingHandler = (isActive, path) => OnPaneLoggingStateChanged(paneId, isActive, path);
        _loggingHandlers[paneId] = loggingHandler;
        host.LoggingStateChanged += loggingHandler;
    }

    private TerminalHostView? UnregisterHost(string paneId)
    {
        if (!_hosts.Remove(paneId, out TerminalHostView? host))
        {
            return null;
        }

        if (_titleHandlers.Remove(paneId, out Action<string>? titleHandler))
        {
            host.TitleChanged -= titleHandler;
        }

        if (_loggingHandlers.Remove(paneId, out Action<bool, string?>? loggingHandler))
        {
            host.LoggingStateChanged -= loggingHandler;
        }

        return host;
    }

    private List<TerminalHostView> CollectRemovedHosts(HashSet<string> retainedIds)
    {
        var removedIds = _hosts.Keys.Where(id => !retainedIds.Contains(id)).ToList();
        var removedHosts = new List<TerminalHostView>(removedIds.Count);
        foreach (string id in removedIds)
        {
            TerminalHostView? host = UnregisterHost(id);
            if (host is not null)
            {
                removedHosts.Add(host);
            }
        }

        return removedHosts;
    }

    private List<TerminalHostView> DetachAllHosts()
    {
        var hosts = new List<TerminalHostView>(_hosts.Count);
        foreach (KeyValuePair<string, TerminalHostView> pair in _hosts)
        {
            if (_titleHandlers.TryGetValue(pair.Key, out Action<string>? handler))
            {
                pair.Value.TitleChanged -= handler;
            }

            if (_loggingHandlers.TryGetValue(pair.Key, out Action<bool, string?>? loggingHandler))
            {
                pair.Value.LoggingStateChanged -= loggingHandler;
            }

            hosts.Add(pair.Value);
        }

        _hosts.Clear();
        _titleHandlers.Clear();
        _loggingHandlers.Clear();
        return hosts;
    }

    private string? ResolveNextFocusAfterClose(string closedPaneId, ISplitLayoutNode nextRoot)
    {
        if (!string.Equals(FocusedPaneId, closedPaneId, StringComparison.Ordinal))
        {
            return FocusedPaneId;
        }

        string? adjacent = _treeService.GetAdjacentPaneId(RootNode, closedPaneId, FocusDirection.Previous)
            ?? _treeService.GetAdjacentPaneId(RootNode, closedPaneId, FocusDirection.Next);

        IReadOnlyList<SplitLeafNode> remainingLeaves = _treeService.GetLeaves(nextRoot);
        if (adjacent is not null && remainingLeaves.Any(l => string.Equals(l.PaneId, adjacent, StringComparison.Ordinal)))
        {
            return adjacent;
        }

        return remainingLeaves.Count > 0 ? remainingLeaves[0].PaneId : null;
    }

    private void OnPaneTitleChanged(string paneId, string newTitle)
    {
        if (string.Equals(FocusedPaneId, paneId, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(newTitle))
        {
            Title = newTitle;
        }
    }

    private void OnPaneLoggingStateChanged(string paneId, bool isActive, string? filePath)
    {
        if (string.Equals(FocusedPaneId, paneId, StringComparison.Ordinal))
        {
            ActivePaneLoggingStateChanged?.Invoke(isActive, filePath);
        }
    }

    private void NotifyActivePaneLoggingState()
    {
        TerminalHostView? active = ActiveTerminalHost;
        ActivePaneLoggingStateChanged?.Invoke(
            active?.IsSessionLoggingActive ?? false,
            active?.ActiveLogFilePath);
    }

    private string NextPaneId()
    {
        long sequence = Interlocked.Increment(ref _paneSequence);
        return $"{TabId}-pane-{sequence}";
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
    }
}
