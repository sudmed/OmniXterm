using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Sessions;

public static class SessionTreeOperations
{
    public static SessionTreeSnapshot AddFolder(SessionTreeSnapshot snapshot, SessionFolder folder)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        SessionNonSecretGuard.ValidateFolder(folder);

        if (SessionTreeHelpers.ContainsFolder(snapshot.Folders, folder.Id))
        {
            throw new InvalidOperationException($"Folder '{folder.Id}' already exists.");
        }

        if (folder.ParentId is not null)
        {
            if (string.Equals(folder.ParentId, folder.Id, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Folder '{folder.Id}' cannot be its own parent.");
            }

            if (!SessionTreeHelpers.ContainsFolder(snapshot.Folders, folder.ParentId))
            {
                throw new KeyNotFoundException($"Parent folder '{folder.ParentId}' was not found.");
            }
        }

        var folders = new SessionFolder[snapshot.Folders.Count + 1];
        SessionTreeHelpers.CopyToArray(snapshot.Folders, folders);
        folders[^1] = folder;
        return snapshot with { Folders = folders };
    }

    public static SessionTreeSnapshot UpdateFolder(SessionTreeSnapshot snapshot, SessionFolder folder)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        SessionNonSecretGuard.ValidateFolder(folder);

        int index = SessionTreeHelpers.IndexOfFolder(snapshot.Folders, folder.Id);
        if (index < 0)
        {
            throw new KeyNotFoundException($"Folder '{folder.Id}' was not found.");
        }

        if (folder.ParentId is not null)
        {
            SessionTreeHelpers.ValidateNoFolderCycle(snapshot.Folders, folder.Id, folder.ParentId);
        }

        var folders = new SessionFolder[snapshot.Folders.Count];
        SessionTreeHelpers.CopyToArray(snapshot.Folders, folders);
        folders[index] = folder;
        return snapshot with { Folders = folders };
    }

    public static SessionTreeSnapshot DeleteFolder(
        SessionTreeSnapshot snapshot,
        string folderId,
        bool recursive = false)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentException.ThrowIfNullOrWhiteSpace(folderId);

        if (!SessionTreeHelpers.ContainsFolder(snapshot.Folders, folderId))
        {
            throw new KeyNotFoundException($"Folder '{folderId}' was not found.");
        }

        if (!recursive)
        {
            SessionTreeHelpers.EnsureFolderEmpty(snapshot, folderId);
            SessionFolder[] remaining = snapshot.Folders
                .Where(f => !string.Equals(f.Id, folderId, StringComparison.Ordinal))
                .ToArray();
            return snapshot with { Folders = remaining };
        }

        HashSet<string> foldersToDelete = SessionTreeHelpers.CollectSubtreeFolderIds(snapshot.Folders, folderId);
        SessionFolder[] keptFolders = snapshot.Folders
            .Where(f => !foldersToDelete.Contains(f.Id))
            .ToArray();

        var removedSessions = new HashSet<string>(StringComparer.Ordinal);
        var keptSessions = new List<SessionDefinition>(snapshot.Sessions.Count);
        foreach (SessionDefinition session in snapshot.Sessions)
        {
            if (session.FolderId is not null && foldersToDelete.Contains(session.FolderId))
            {
                removedSessions.Add(session.Id);
            }
            else
            {
                keptSessions.Add(session);
            }
        }

        return snapshot with
        {
            Folders = keptFolders,
            Sessions = keptSessions.ToArray(),
            RecentSessions = SessionTreeHelpers.FilterRecent(snapshot.RecentSessions, removedSessions),
        };
    }

    public static SessionTreeSnapshot AddSession(SessionTreeSnapshot snapshot, SessionDefinition session)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        SessionNonSecretGuard.ValidateSession(session);

        if (SessionTreeHelpers.IndexOfSession(snapshot.Sessions, session.Id) >= 0)
        {
            throw new InvalidOperationException($"Session '{session.Id}' already exists.");
        }

        if (session.FolderId is not null && !SessionTreeHelpers.ContainsFolder(snapshot.Folders, session.FolderId))
        {
            throw new KeyNotFoundException($"Folder '{session.FolderId}' was not found.");
        }

        var sessions = new SessionDefinition[snapshot.Sessions.Count + 1];
        SessionTreeHelpers.CopyToArray(snapshot.Sessions, sessions);
        sessions[^1] = session;
        return snapshot with { Sessions = sessions };
    }

    public static SessionTreeSnapshot UpdateSession(SessionTreeSnapshot snapshot, SessionDefinition session)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        SessionNonSecretGuard.ValidateSession(session);

        int index = SessionTreeHelpers.IndexOfSession(snapshot.Sessions, session.Id);
        if (index < 0)
        {
            throw new KeyNotFoundException($"Session '{session.Id}' was not found.");
        }

        if (session.FolderId is not null && !SessionTreeHelpers.ContainsFolder(snapshot.Folders, session.FolderId))
        {
            throw new KeyNotFoundException($"Folder '{session.FolderId}' was not found.");
        }

        var sessions = new SessionDefinition[snapshot.Sessions.Count];
        SessionTreeHelpers.CopyToArray(snapshot.Sessions, sessions);
        sessions[index] = session;
        return snapshot with { Sessions = sessions };
    }

    public static SessionTreeSnapshot DeleteSession(SessionTreeSnapshot snapshot, string sessionId)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        int index = SessionTreeHelpers.IndexOfSession(snapshot.Sessions, sessionId);
        if (index < 0)
        {
            throw new KeyNotFoundException($"Session '{sessionId}' was not found.");
        }

        var sessions = new SessionDefinition[snapshot.Sessions.Count - 1];
        for (int i = 0, dst = 0; i < snapshot.Sessions.Count; i++)
        {
            if (i != index)
            {
                sessions[dst++] = snapshot.Sessions[i];
            }
        }

        var removed = new HashSet<string>(StringComparer.Ordinal) { sessionId };
        return snapshot with
        {
            Sessions = sessions,
            RecentSessions = SessionTreeHelpers.FilterRecent(snapshot.RecentSessions, removed),
        };
    }

    public static SessionTreeSnapshot SetFavorite(
        SessionTreeSnapshot snapshot,
        string sessionId,
        bool isFavorite)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        int index = SessionTreeHelpers.IndexOfSession(snapshot.Sessions, sessionId);
        if (index < 0)
        {
            throw new KeyNotFoundException($"Session '{sessionId}' was not found.");
        }

        SessionDefinition current = snapshot.Sessions[index];
        if (current.IsFavorite == isFavorite)
        {
            return snapshot;
        }

        var sessions = new SessionDefinition[snapshot.Sessions.Count];
        SessionTreeHelpers.CopyToArray(snapshot.Sessions, sessions);
        sessions[index] = current with { IsFavorite = isFavorite };
        return snapshot with { Sessions = sessions };
    }

    public static IReadOnlyList<SessionDefinition> GetFavorites(SessionTreeSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var favorites = new List<SessionDefinition>();
        for (int i = 0; i < snapshot.Sessions.Count; i++)
        {
            if (snapshot.Sessions[i].IsFavorite)
            {
                favorites.Add(snapshot.Sessions[i]);
            }
        }

        return favorites;
    }

    public static SessionTreeSnapshot RecordRecentSession(
        SessionTreeSnapshot snapshot,
        string sessionId,
        DateTimeOffset? usedAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        if (SessionTreeHelpers.IndexOfSession(snapshot.Sessions, sessionId) < 0)
        {
            throw new KeyNotFoundException($"Session '{sessionId}' was not found.");
        }

        var entry = new RecentSessionEntry(
            sessionId,
            (usedAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime());

        var mru = new List<RecentSessionEntry>(SessionTreeSnapshot.MaxRecentSessions) { entry };
        if (snapshot.RecentSessions is not null)
        {
            for (int i = 0; i < snapshot.RecentSessions.Count && mru.Count < SessionTreeSnapshot.MaxRecentSessions; i++)
            {
                RecentSessionEntry existing = snapshot.RecentSessions[i];
                if (!string.Equals(existing.SessionId, sessionId, StringComparison.Ordinal))
                {
                    mru.Add(existing);
                }
            }
        }

        return snapshot with { RecentSessions = mru.ToArray() };
    }

    public static IReadOnlyList<SessionDefinition> GetRecentSessions(SessionTreeSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (snapshot.RecentSessions is null || snapshot.RecentSessions.Count == 0)
        {
            return Array.Empty<SessionDefinition>();
        }

        var byId = new Dictionary<string, SessionDefinition>(snapshot.Sessions.Count, StringComparer.Ordinal);
        for (int i = 0; i < snapshot.Sessions.Count; i++)
        {
            byId.TryAdd(snapshot.Sessions[i].Id, snapshot.Sessions[i]);
        }

        var results = new List<SessionDefinition>(snapshot.RecentSessions.Count);
        for (int i = 0; i < snapshot.RecentSessions.Count; i++)
        {
            if (byId.TryGetValue(snapshot.RecentSessions[i].SessionId, out SessionDefinition? session))
            {
                results.Add(session);
            }
        }

        return results;
    }
}
