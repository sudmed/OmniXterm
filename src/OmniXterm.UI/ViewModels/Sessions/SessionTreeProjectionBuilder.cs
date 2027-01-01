using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Sessions;

namespace OmniXterm.UI.ViewModels.Sessions;

internal static class SessionTreeProjectionBuilder
{
    public const string UserSessionsRootId = "__root_user_sessions";
    public const string LocalShellsFolderId = "__root_local_shells";

    private const int MaxFuzzySearchNodes = 250;

    public static SessionTreeSnapshot MergeWithOpenSsh(
        SessionTreeSnapshot persisted,
        OpenSshConfigSnapshot? openSsh)
    {
        if (openSsh is null || openSsh.Sessions.Count == 0)
        {
            return persisted;
        }

        var folders = new List<SessionFolder>(persisted.Folders.Count + 1);
        folders.AddRange(persisted.Folders);
        if (!folders.Any(f => string.Equals(f.Id, openSsh.VirtualFolder.Id, StringComparison.Ordinal)))
        {
            folders.Add(openSsh.VirtualFolder);
        }

        var existingSessionIds = new HashSet<string>(
            persisted.Sessions.Select(static s => s.Id),
            StringComparer.Ordinal);
        var sessions = new List<SessionDefinition>(persisted.Sessions.Count + openSsh.Sessions.Count);
        sessions.AddRange(persisted.Sessions);
        foreach (SessionDefinition sshSession in openSsh.Sessions)
        {
            if (existingSessionIds.Add(sshSession.Id))
            {
                sessions.Add(sshSession);
            }
        }

        return persisted with { Folders = folders, Sessions = sessions };
    }

    public static IReadOnlyList<SessionTreeNodeViewModel> Build(
        SessionTreeSnapshot snapshot,
        ISessionSearchService searchService,
        SessionTreeFilterMode filterMode,
        string? searchQuery,
        IReadOnlySet<string> expandedFolderIds,
        IReadOnlyList<LocalShellInfo>? localShells = null,
        LocalShellInfo? defaultLocalShell = null)
    {
        Dictionary<string, FolderMeta> folderMeta = BuildFolderMetadata(snapshot.Folders);

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            return BuildSearchResults(snapshot, searchService, searchQuery, folderMeta, localShells, defaultLocalShell);
        }

        return filterMode switch
        {
            SessionTreeFilterMode.Favorites => BuildFlatList(
                SessionTreeOperations.GetFavorites(snapshot), folderMeta),
            SessionTreeFilterMode.Recent => BuildFlatList(
                SessionTreeOperations.GetRecentSessions(snapshot), folderMeta),
            _ => BuildHierarchy(snapshot, folderMeta, expandedFolderIds, localShells, defaultLocalShell),
        };
    }

    public static IReadOnlyList<SessionTreeNodeViewModel> BuildRecentNodes(
        SessionTreeSnapshot snapshot,
        string? filterQuery = null,
        int maxItems = 12)
    {
        Dictionary<string, FolderMeta> folderMeta = BuildFolderMetadata(snapshot.Folders);
        IReadOnlyList<SessionDefinition> source = SessionTreeOperations.GetRecentSessions(snapshot);
        if (source.Count == 0)
        {
            source = snapshot.Sessions;
        }

        string trimmed = filterQuery?.Trim() ?? string.Empty;
        var result = new List<SessionTreeNodeViewModel>(Math.Min(maxItems, source.Count));
        for (int i = 0; i < source.Count && result.Count < maxItems; i++)
        {
            SessionDefinition session = source[i];
            if (!string.IsNullOrEmpty(trimmed) &&
                !session.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase) &&
                !session.Host.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            FolderMeta? meta = session.FolderId is not null &&
                folderMeta.TryGetValue(session.FolderId, out FolderMeta? found)
                ? found
                : null;
            string badge = ResolveEnvironmentBadge(session.Overrides?.Tags, meta?.EnvironmentBadge);
            result.Add(SessionTreeNodeViewModel.CreateSessionNode(
                session,
                depth: 0,
                inheritedColorHex: ResolveSessionColor(session, meta?.EffectiveColorHex),
                environmentBadge: badge,
                folderPath: meta?.Path ?? string.Empty,
                showFolderPathInSubtitle: true));
        }

        return result;
    }

    public static string ResolveEnvironmentBadge(IReadOnlyList<string>? tags, string? inheritedBadge = null)
    {
        bool isCritical = string.Equals(inheritedBadge, "CRITICAL", StringComparison.Ordinal);
        bool isProd = isCritical || string.Equals(inheritedBadge, "PROD", StringComparison.Ordinal);

        if (tags is not null)
        {
            for (int i = 0; i < tags.Count; i++)
            {
                string tag = tags[i];
                if (string.Equals(tag, "critical", StringComparison.OrdinalIgnoreCase))
                {
                    return "CRITICAL";
                }

                if (string.Equals(tag, "prod", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(tag, "production", StringComparison.OrdinalIgnoreCase))
                {
                    isProd = true;
                }
            }
        }

        if (isCritical)
        {
            return "CRITICAL";
        }

        return isProd ? "PROD" : string.Empty;
    }

    private static IReadOnlyList<SessionTreeNodeViewModel> BuildSearchResults(
        SessionTreeSnapshot snapshot,
        ISessionSearchService searchService,
        string query,
        Dictionary<string, FolderMeta> folderMeta,
        IReadOnlyList<LocalShellInfo>? localShells,
        LocalShellInfo? defaultLocalShell)
    {
        IReadOnlyList<SessionSearchHit> hits = searchService.FuzzySearch(snapshot, query, MaxFuzzySearchNodes);
        var result = new List<SessionTreeNodeViewModel>(hits.Count + (localShells?.Count ?? 0));
        for (int i = 0; i < hits.Count; i++)
        {
            SessionSearchHit hit = hits[i];
            FolderMeta? meta = hit.Session.FolderId is not null &&
                folderMeta.TryGetValue(hit.Session.FolderId, out FolderMeta? found)
                ? found
                : null;
            string badge = ResolveEnvironmentBadge(hit.Session.Overrides?.Tags, meta?.EnvironmentBadge);
            result.Add(SessionTreeNodeViewModel.CreateSessionNode(
                hit.Session,
                depth: 0,
                inheritedColorHex: ResolveSessionColor(hit.Session, meta?.EffectiveColorHex),
                environmentBadge: badge,
                folderPath: hit.FolderPath,
                showFolderPathInSubtitle: true));
        }

        if (localShells is { Count: > 0 })
        {
            string trimmed = query.Trim();
            for (int i = 0; i < localShells.Count; i++)
            {
                LocalShellInfo shell = localShells[i];
                if (shell.DisplayName.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                    shell.Id.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    bool isDefault = defaultLocalShell is not null &&
                        string.Equals(defaultLocalShell.Id, shell.Id, StringComparison.Ordinal);
                    result.Add(SessionTreeNodeViewModel.CreateLocalShellNode(shell, depth: 0, isDefault));
                }
            }
        }

        return result;
    }

    private static IReadOnlyList<SessionTreeNodeViewModel> BuildFlatList(
        IReadOnlyList<SessionDefinition> sessions,
        Dictionary<string, FolderMeta> folderMeta)
    {
        var result = new List<SessionTreeNodeViewModel>(sessions.Count);
        for (int i = 0; i < sessions.Count; i++)
        {
            SessionDefinition session = sessions[i];
            FolderMeta? meta = session.FolderId is not null &&
                folderMeta.TryGetValue(session.FolderId, out FolderMeta? found)
                ? found
                : null;
            string badge = ResolveEnvironmentBadge(session.Overrides?.Tags, meta?.EnvironmentBadge);
            result.Add(SessionTreeNodeViewModel.CreateSessionNode(
                session,
                depth: 0,
                inheritedColorHex: ResolveSessionColor(session, meta?.EffectiveColorHex),
                environmentBadge: badge,
                folderPath: meta?.Path ?? string.Empty,
                showFolderPathInSubtitle: true));
        }

        return result;
    }

    private static IReadOnlyList<SessionTreeNodeViewModel> BuildHierarchy(
        SessionTreeSnapshot snapshot,
        Dictionary<string, FolderMeta> folderMeta,
        IReadOnlySet<string> expandedFolderIds,
        IReadOnlyList<LocalShellInfo>? localShells,
        LocalShellInfo? defaultLocalShell)
    {
        var folderSet = new HashSet<string>(snapshot.Folders.Select(static f => f.Id), StringComparer.Ordinal);
        (List<SessionFolder> rootFolders, Dictionary<string, List<SessionFolder>> childFolders) =
            IndexByParent(snapshot.Folders, folderSet, static f => f.ParentId);
        (List<SessionDefinition> rootSessions, Dictionary<string, List<SessionDefinition>> folderSessions) =
            IndexByParent(snapshot.Sessions, folderSet, static s => s.FolderId);

        var userRootFolders = new List<SessionFolder>(rootFolders.Count);
        var readOnlyRootFolders = new List<SessionFolder>();
        for (int i = 0; i < rootFolders.Count; i++)
        {
            if (rootFolders[i].IsReadOnly)
            {
                readOnlyRootFolders.Add(rootFolders[i]);
            }
            else
            {
                userRootFolders.Add(rootFolders[i]);
            }
        }

        var output = new List<SessionTreeNodeViewModel>(
            snapshot.Folders.Count + snapshot.Sessions.Count + (localShells?.Count ?? 0) + 2);
        var ctx = new HierarchyContext(
            childFolders,
            folderSessions,
            folderMeta,
            expandedFolderIds,
            new HashSet<string>(StringComparer.Ordinal),
            output);

        bool userRootExpanded = expandedFolderIds.Contains(UserSessionsRootId);
        output.Add(SessionTreeNodeViewModel.CreateVirtualRootFolder(
            UserSessionsRootId,
            "User sessions",
            SessionTreeNodeKind.UserSessionsRoot,
            userRootExpanded));

        if (userRootExpanded)
        {
            AppendLevel(userRootFolders, rootSessions, depth: 1, ctx);
        }

        if (localShells is { Count: > 0 })
        {
            bool localExpanded = expandedFolderIds.Contains(LocalShellsFolderId);
            output.Add(SessionTreeNodeViewModel.CreateVirtualRootFolder(
                LocalShellsFolderId,
                "Local shells",
                SessionTreeNodeKind.LocalShellsRoot,
                localExpanded));

            if (localExpanded)
            {
                for (int i = 0; i < localShells.Count; i++)
                {
                    LocalShellInfo shell = localShells[i];
                    bool isDefault = defaultLocalShell is not null &&
                        string.Equals(defaultLocalShell.Id, shell.Id, StringComparison.Ordinal);
                    output.Add(SessionTreeNodeViewModel.CreateLocalShellNode(shell, depth: 1, isDefault));
                }
            }
        }

        if (readOnlyRootFolders.Count > 0)
        {
            AppendLevel(readOnlyRootFolders, EmptySessions, depth: 0, ctx);
        }

        return output;
    }

    private static (List<T> Roots, Dictionary<string, List<T>> ByParent) IndexByParent<T>(
        IReadOnlyList<T> items,
        HashSet<string> folderSet,
        Func<T, string?> getParentId)
    {
        var byParent = new Dictionary<string, List<T>>(StringComparer.Ordinal);
        var roots = new List<T>();
        for (int i = 0; i < items.Count; i++)
        {
            T item = items[i];
            string? parentId = getParentId(item);
            if (string.IsNullOrWhiteSpace(parentId) || !folderSet.Contains(parentId))
            {
                roots.Add(item);
                continue;
            }

            if (!byParent.TryGetValue(parentId, out List<T>? list))
            {
                list = [];
                byParent[parentId] = list;
            }

            list.Add(item);
        }

        return (roots, byParent);
    }

    private static void AppendLevel(
        List<SessionFolder> folders,
        List<SessionDefinition> sessions,
        int depth,
        HierarchyContext ctx)
    {
        for (int i = 0; i < folders.Count; i++)
        {
            SessionFolder folder = folders[i];
            if (!ctx.Visited.Add(folder.Id))
            {
                continue;
            }

            bool hasSubFolders = ctx.ChildFolders.TryGetValue(folder.Id, out List<SessionFolder>? subFolders);
            bool hasSessions = ctx.FolderSessions.TryGetValue(folder.Id, out List<SessionDefinition>? subSessions);
            bool isExpanded = ctx.ExpandedFolderIds.Contains(folder.Id);
            FolderMeta meta = ctx.FolderMeta[folder.Id];

            ctx.Output.Add(SessionTreeNodeViewModel.CreateFolderNode(
                folder, depth, isExpanded, meta.EnvironmentBadge, meta.Path));

            if (isExpanded)
            {
                AppendLevel(
                    hasSubFolders ? subFolders! : EmptyFolders,
                    hasSessions ? subSessions! : EmptySessions,
                    depth + 1,
                    ctx);
            }
        }

        AppendSessionNodes(sessions, depth, ctx);
    }

    private static void AppendSessionNodes(
        List<SessionDefinition> sessions,
        int depth,
        HierarchyContext ctx)
    {
        for (int i = 0; i < sessions.Count; i++)
        {
            SessionDefinition session = sessions[i];
            FolderMeta? meta = session.FolderId is not null &&
                ctx.FolderMeta.TryGetValue(session.FolderId, out FolderMeta? found)
                ? found
                : null;
            string badge = ResolveEnvironmentBadge(session.Overrides?.Tags, meta?.EnvironmentBadge);
            ctx.Output.Add(SessionTreeNodeViewModel.CreateSessionNode(
                session, depth, ResolveSessionColor(session, meta?.EffectiveColorHex), badge, meta?.Path ?? string.Empty));
        }
    }

    private static string? ResolveSessionColor(SessionDefinition session, string? folderColorHex)
    {
        if (session.ProtocolOptions is not null &&
            session.ProtocolOptions.TryGetValue("badge_color", out string? badgeColor) &&
            !string.IsNullOrWhiteSpace(badgeColor))
        {
            return badgeColor;
        }

        return folderColorHex;
    }

    private static Dictionary<string, FolderMeta> BuildFolderMetadata(IReadOnlyList<SessionFolder> folders)
    {
        var byId = new Dictionary<string, SessionFolder>(folders.Count, StringComparer.Ordinal);
        for (int i = 0; i < folders.Count; i++)
        {
            byId.TryAdd(folders[i].Id, folders[i]);
        }

        var result = new Dictionary<string, FolderMeta>(folders.Count, StringComparer.Ordinal);
        var resolving = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < folders.Count; i++)
        {
            ResolveFolderMeta(folders[i].Id, byId, result, resolving);
        }

        return result;
    }

    private static FolderMeta ResolveFolderMeta(
        string folderId,
        Dictionary<string, SessionFolder> byId,
        Dictionary<string, FolderMeta> cache,
        HashSet<string> resolving)
    {
        if (cache.TryGetValue(folderId, out FolderMeta? cached))
        {
            return cached;
        }

        SessionFolder folder = byId[folderId];
        FolderMeta? parentMeta = null;
        if (!string.IsNullOrWhiteSpace(folder.ParentId) &&
            byId.ContainsKey(folder.ParentId) &&
            resolving.Add(folderId))
        {
            try
            {
                parentMeta = ResolveFolderMeta(folder.ParentId, byId, cache, resolving);
            }
            finally
            {
                resolving.Remove(folderId);
            }
        }

        string path = parentMeta is null ? folder.Name : $"{parentMeta.Path}/{folder.Name}";
        string? color = !string.IsNullOrWhiteSpace(folder.ColorHex) ? folder.ColorHex : parentMeta?.EffectiveColorHex;
        string badge = ResolveEnvironmentBadge(folder.Overrides?.Tags, parentMeta?.EnvironmentBadge);
        var meta = new FolderMeta(path, color, badge);
        cache[folderId] = meta;
        return meta;
    }

    private static readonly List<SessionFolder> EmptyFolders = [];
    private static readonly List<SessionDefinition> EmptySessions = [];

    private sealed record FolderMeta(string Path, string? EffectiveColorHex, string EnvironmentBadge);

    private sealed record HierarchyContext(
        Dictionary<string, List<SessionFolder>> ChildFolders,
        Dictionary<string, List<SessionDefinition>> FolderSessions,
        Dictionary<string, FolderMeta> FolderMeta,
        IReadOnlySet<string> ExpandedFolderIds,
        HashSet<string> Visited,
        List<SessionTreeNodeViewModel> Output);
}
