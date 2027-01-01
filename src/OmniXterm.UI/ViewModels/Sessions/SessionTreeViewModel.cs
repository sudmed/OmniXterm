using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using OmniXterm.Contracts.Layout;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Sessions;
using OmniXterm.UI.ViewModels.Collections;

namespace OmniXterm.UI.ViewModels.Sessions;

public sealed partial class SessionTreeViewModel : ObservableObject, IDisposable
{
    private readonly ISessionRepository _repository;
    private readonly ISessionInheritanceResolver _inheritanceResolver;
    private readonly ISessionSearchService _searchService;
    private readonly IOpenSshConfigWatcher? _openSshWatcher;
    private readonly IVaultService? _vaultService;
    private readonly HashSet<string> _expandedFolderIds = new(StringComparer.Ordinal)
    {
        SessionTreeProjectionBuilder.UserSessionsRootId,
        SessionTreeProjectionBuilder.LocalShellsFolderId,
    };

    private SessionTreeSnapshot _persistedSnapshot = SessionTreeSnapshot.Empty;
    private OpenSshConfigSnapshot? _openSshSnapshot;
    private IReadOnlyList<LocalShellInfo> _localShells = Array.Empty<LocalShellInfo>();
    private LocalShellInfo? _defaultLocalShell;
    private bool _disposed;

    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _homeFilterQuery = string.Empty;
    [ObservableProperty] private string _quickConnectInput = string.Empty;
    [ObservableProperty] private SessionTreeFilterMode _filterMode = SessionTreeFilterMode.All;
    [ObservableProperty] private SessionTreeNodeViewModel? _selectedNode;
    [ObservableProperty] private bool _isVaultUnlocked;
    [ObservableProperty] private bool _vaultExists;
    [ObservableProperty] private string _vaultStatusLabel = "Vault: Not Created";
    [ObservableProperty] private int _totalSessionCount;
    [ObservableProperty] private int _favoriteCount;
    [ObservableProperty] private int _recentCount;
    [ObservableProperty] private string _emptyStateText = "No sessions yet. Click + Session or Import.";

    public SessionTreeViewModel(
        ISessionRepository repository,
        ISessionInheritanceResolver inheritanceResolver,
        ISessionSearchService searchService,
        IOpenSshConfigWatcher? openSshWatcher = null,
        IVaultService? vaultService = null)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(inheritanceResolver);
        ArgumentNullException.ThrowIfNull(searchService);

        _repository = repository;
        _inheritanceResolver = inheritanceResolver;
        _searchService = searchService;
        _openSshWatcher = openSshWatcher;
        _vaultService = vaultService;

        if (_openSshWatcher is not null)
        {
            _openSshSnapshot = _openSshWatcher.Current;
            _openSshWatcher.ConfigReloaded += OnOpenSshConfigReloaded;
        }

        if (_vaultService is not null)
        {
            _vaultService.LockStateChanged += OnVaultLockStateChanged;
            RefreshVaultStatus();
        }
    }

    public RangeObservableCollection<SessionTreeNodeViewModel> VisibleNodes { get; } = [];

    public RangeObservableCollection<SessionTreeNodeViewModel> HomeRecentSessions { get; } = [];

    public bool HasSearchQuery => !string.IsNullOrWhiteSpace(SearchQuery);

    public bool HasHomeRecentSessions => HomeRecentSessions.Count > 0;

    public IReadOnlyList<LocalShellInfo> LocalShells => _localShells;

    public SessionTreeSnapshot PersistedSnapshot => _persistedSnapshot;

    public SessionTreeSnapshot EffectiveSnapshot =>
        SessionTreeProjectionBuilder.MergeWithOpenSsh(_persistedSnapshot, _openSshSnapshot);

    public bool IsAllMode => FilterMode == SessionTreeFilterMode.All;

    public bool IsFavoritesMode => FilterMode == SessionTreeFilterMode.Favorites;

    public bool IsRecentMode => FilterMode == SessionTreeFilterMode.Recent;

    public bool IsEmpty => VisibleNodes.Count == 0;

    public event Action<SessionDefinition, EffectiveSession>? SessionLaunchRequested;

    public event Action<LocalShellInfo>? LocalShellLaunchRequested;

    public event Action<SplitOrientation, LocalShellInfo>? LocalShellSplitRequested;

    public event Action<LocalShellInfo>? LocalShellSetDefaultRequested;

    public event Action<string>? StatusMessageChanged;

    public void UpdateLocalShells(IReadOnlyList<LocalShellInfo> shells, LocalShellInfo? defaultShell)
    {
        _localShells = shells ?? Array.Empty<LocalShellInfo>();
        _defaultLocalShell = defaultShell;
        RebuildVisibleNodes();
    }

    public void RequestLocalShellSplit(SplitOrientation orientation, LocalShellInfo shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        LocalShellSplitRequested?.Invoke(orientation, shell);
    }

    public void RequestSetDefaultLocalShell(LocalShellInfo shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        LocalShellSetDefaultRequested?.Invoke(shell);
    }

    public void ReportStatus(string message)
    {
        if (!string.IsNullOrWhiteSpace(message))
        {
            StatusMessageChanged?.Invoke(message);
        }
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        SessionTreeSnapshot loaded = await _repository.LoadAsync(ct).ConfigureAwait(true);
        _persistedSnapshot = loaded;
        ExpandTopLevelFolders(loaded.Folders);
        RefreshVaultStatus();
        RebuildVisibleNodes();
    }

    public void RefreshVaultStatus()
    {
        if (_vaultService is null)
        {
            VaultExists = false;
            IsVaultUnlocked = false;
            VaultStatusLabel = "Vault: Unavailable";
            return;
        }

        VaultExists = _vaultService.Exists;
        IsVaultUnlocked = _vaultService.IsUnlocked;
        VaultStatusLabel = !VaultExists
            ? "Vault: Setup"
            : IsVaultUnlocked
                ? "Vault: Unlocked"
                : "Vault: Locked";
    }

    public void SetFilterMode(SessionTreeFilterMode mode)
    {
        if (FilterMode == mode)
        {
            return;
        }

        FilterMode = mode;
    }

    public void ToggleFolderExpanded(string folderId)
    {
        if (string.IsNullOrWhiteSpace(folderId))
        {
            return;
        }

        if (!_expandedFolderIds.Remove(folderId))
        {
            _expandedFolderIds.Add(folderId);
        }

        RebuildVisibleNodes();
    }

    public void ExpandFolder(string folderId)
    {
        if (!string.IsNullOrWhiteSpace(folderId) && _expandedFolderIds.Add(folderId))
        {
            RebuildVisibleNodes();
        }
    }

    public EffectiveSession ResolveEffective(string sessionId) =>
        _inheritanceResolver.ResolveEffective(EffectiveSnapshot, sessionId);

    public async Task ActivateNodeAsync(SessionTreeNodeViewModel? node, CancellationToken ct = default)
    {
        if (node is null)
        {
            return;
        }

        if (node.IsFolder)
        {
            ToggleFolderExpanded(node.Id);
            return;
        }

        if (node.IsLocalShell && node.LocalShell is not null)
        {
            LocalShellLaunchRequested?.Invoke(node.LocalShell);
            return;
        }

        if (node.Session is null)
        {
            return;
        }

        EffectiveSession effective = ResolveEffective(node.Session.Id);
        if (!node.IsReadOnly)
        {
            await RecordRecentAsync(node.Session.Id, ct).ConfigureAwait(true);
        }

        SessionLaunchRequested?.Invoke(node.Session, effective);
    }

    public bool TryLaunchQuickConnect()
    {
        if (!QuickConnectParser.TryParse(QuickConnectInput, out SessionDefinition? quickSession) ||
            quickSession is null)
        {
            StatusMessageChanged?.Invoke("Enter a target such as 'local', 'user@host:22', or 'rdp host'.");
            return false;
        }

        var ephemeralSnapshot = new SessionTreeSnapshot(
            SessionTreeSnapshot.CurrentSchemaVersion,
            Array.Empty<SessionFolder>(),
            [quickSession]);
        EffectiveSession effective = _inheritanceResolver.ResolveEffective(ephemeralSnapshot, quickSession.Id);
        QuickConnectInput = string.Empty;
        SessionLaunchRequested?.Invoke(quickSession, effective);
        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_openSshWatcher is not null)
        {
            _openSshWatcher.ConfigReloaded -= OnOpenSshConfigReloaded;
        }

        if (_vaultService is not null)
        {
            _vaultService.LockStateChanged -= OnVaultLockStateChanged;
        }
    }

    public async Task<bool> ExecuteUnifiedInputEnterAsync(CancellationToken ct = default)
    {
        string input = SearchQuery.Trim();
        if (string.IsNullOrEmpty(input))
        {
            return false;
        }

        bool looksLikeDirectTarget =
            input.Contains('@', StringComparison.Ordinal) ||
            input.Contains("://", StringComparison.Ordinal) ||
            input.Contains(':', StringComparison.Ordinal) ||
            input.Contains(' ', StringComparison.Ordinal) ||
            input.Equals("local", StringComparison.OrdinalIgnoreCase) ||
            input.Equals("pwsh", StringComparison.OrdinalIgnoreCase) ||
            input.Equals("cmd", StringComparison.OrdinalIgnoreCase) ||
            input.Equals("wsl", StringComparison.OrdinalIgnoreCase);

        if (!looksLikeDirectTarget)
        {
            SessionTreeNodeViewModel? firstMatch = VisibleNodes.FirstOrDefault(static n => n.IsSession);
            if (firstMatch is not null)
            {
                await ActivateNodeAsync(firstMatch, ct).ConfigureAwait(true);
                return true;
            }
        }

        QuickConnectInput = input;
        bool launched = TryLaunchQuickConnect();
        if (launched)
        {
            SearchQuery = string.Empty;
        }

        return launched;
    }

    partial void OnSearchQueryChanged(string value)
    {
        OnPropertyChanged(nameof(HasSearchQuery));
        RebuildVisibleNodes();
    }

    partial void OnHomeFilterQueryChanged(string value) => RebuildHomeRecentSessions();

    partial void OnFilterModeChanged(SessionTreeFilterMode value)
    {
        OnPropertyChanged(nameof(IsAllMode));
        OnPropertyChanged(nameof(IsFavoritesMode));
        OnPropertyChanged(nameof(IsRecentMode));
        RebuildVisibleNodes();
    }

    private async Task PersistAndApplyAsync(SessionTreeSnapshot updated, CancellationToken ct)
    {
        await _repository.SaveAsync(updated, ct).ConfigureAwait(true);
        _persistedSnapshot = updated;
    }

    private void RebuildVisibleNodes(string? selectId = null)
    {
        SessionTreeSnapshot merged = EffectiveSnapshot;
        IReadOnlyList<SessionTreeNodeViewModel> nodes = SessionTreeProjectionBuilder.Build(
            merged,
            _searchService,
            FilterMode,
            SearchQuery,
            _expandedFolderIds,
            _localShells,
            _defaultLocalShell);

        string? desiredId = selectId ?? SelectedNode?.Id;
        VisibleNodes.ReplaceAll(nodes);
        RebuildHomeRecentSessions(merged);
        TotalSessionCount = merged.Sessions.Count;
        FavoriteCount = SessionTreeOperations.GetFavorites(merged).Count;
        RecentCount = SessionTreeOperations.GetRecentSessions(merged).Count;
        EmptyStateText = ResolveEmptyStateText();
        OnPropertyChanged(nameof(IsEmpty));

        if (!string.IsNullOrEmpty(desiredId))
        {
            SelectedNode = VisibleNodes.FirstOrDefault(n => string.Equals(n.Id, desiredId, StringComparison.Ordinal));
        }
        else if (SelectedNode is not null && !VisibleNodes.Contains(SelectedNode))
        {
            SelectedNode = null;
        }
    }

    private void RebuildHomeRecentSessions(SessionTreeSnapshot? snapshot = null)
    {
        IReadOnlyList<SessionTreeNodeViewModel> recent = SessionTreeProjectionBuilder.BuildRecentNodes(
            snapshot ?? EffectiveSnapshot,
            HomeFilterQuery);
        HomeRecentSessions.ReplaceAll(recent);
        OnPropertyChanged(nameof(HasHomeRecentSessions));
    }

    private string ResolveEmptyStateText()
    {
        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            return $"No sessions matching '{SearchQuery.Trim()}'.";
        }

        return FilterMode switch
        {
            SessionTreeFilterMode.Favorites => "No favorite sessions yet.",
            SessionTreeFilterMode.Recent => "No recent sessions yet.",
            _ => "No sessions yet. Click + Session or Import.",
        };
    }

    private void ExpandTopLevelFolders(IReadOnlyList<SessionFolder> folders)
    {
        for (int i = 0; i < folders.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(folders[i].ParentId))
            {
                _expandedFolderIds.Add(folders[i].Id);
            }
        }
    }

    private void OnOpenSshConfigReloaded(OpenSshConfigSnapshot snapshot)
    {
        if (_disposed)
        {
            return;
        }

        InvokeOnUiThread(() =>
        {
            if (_disposed)
            {
                return;
            }

            _openSshSnapshot = snapshot;
            if (snapshot.Sessions.Count > 0)
            {
                _expandedFolderIds.Add(snapshot.VirtualFolder.Id);
            }

            RebuildVisibleNodes();
        });
    }

    private void OnVaultLockStateChanged(bool _)
    {
        if (_disposed)
        {
            return;
        }

        InvokeOnUiThread(() =>
        {
            if (!_disposed)
            {
                RefreshVaultStatus();
            }
        });
    }

    private static void InvokeOnUiThread(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
        }
    }

    private static SessionDefinition? FindSession(SessionTreeSnapshot snapshot, string sessionId) =>
        snapshot.Sessions.FirstOrDefault(s => string.Equals(s.Id, sessionId, StringComparison.Ordinal));
}
