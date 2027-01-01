using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Sessions;

internal static class SessionTreeHelpers
{
    public static void ValidateNoFolderCycle(
        IReadOnlyList<SessionFolder> folders,
        string folderId,
        string parentId)
    {
        var map = new Dictionary<string, SessionFolder>(folders.Count, StringComparer.Ordinal);
        for (int i = 0; i < folders.Count; i++)
        {
            map.TryAdd(folders[i].Id, folders[i]);
        }

        if (!map.ContainsKey(parentId))
        {
            throw new KeyNotFoundException($"Parent folder '{parentId}' was not found.");
        }

        var visited = new HashSet<string>(StringComparer.Ordinal) { folderId };
        string? cursor = parentId;
        while (cursor is not null)
        {
            if (!visited.Add(cursor))
            {
                throw new InvalidOperationException(
                    $"Updating folder '{folderId}' to parent '{parentId}' creates a hierarchy cycle.");
            }

            cursor = map.TryGetValue(cursor, out SessionFolder? node) ? node.ParentId : null;
        }
    }

    public static void EnsureFolderEmpty(SessionTreeSnapshot snapshot, string folderId)
    {
        for (int i = 0; i < snapshot.Folders.Count; i++)
        {
            if (string.Equals(snapshot.Folders[i].ParentId, folderId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Folder '{folderId}' contains child folders and cannot be deleted non-recursively.");
            }
        }

        for (int i = 0; i < snapshot.Sessions.Count; i++)
        {
            if (string.Equals(snapshot.Sessions[i].FolderId, folderId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Folder '{folderId}' contains sessions and cannot be deleted non-recursively.");
            }
        }
    }

    public static HashSet<string> CollectSubtreeFolderIds(IReadOnlyList<SessionFolder> folders, string rootId)
    {
        var toDelete = new HashSet<string>(StringComparer.Ordinal) { rootId };
        bool added;
        do
        {
            added = false;
            for (int i = 0; i < folders.Count; i++)
            {
                SessionFolder folder = folders[i];
                if (folder.ParentId is not null &&
                    toDelete.Contains(folder.ParentId) &&
                    toDelete.Add(folder.Id))
                {
                    added = true;
                }
            }
        }
        while (added);

        return toDelete;
    }

    public static IReadOnlyList<RecentSessionEntry> FilterRecent(
        IReadOnlyList<RecentSessionEntry>? recent,
        HashSet<string> removedSessionIds)
    {
        if (recent is null || recent.Count == 0)
        {
            return Array.Empty<RecentSessionEntry>();
        }

        return recent.Where(r => !removedSessionIds.Contains(r.SessionId)).ToArray();
    }

    public static bool ContainsFolder(IReadOnlyList<SessionFolder> folders, string folderId) =>
        IndexOfFolder(folders, folderId) >= 0;

    public static int IndexOfFolder(IReadOnlyList<SessionFolder> folders, string folderId)
    {
        for (int i = 0; i < folders.Count; i++)
        {
            if (string.Equals(folders[i].Id, folderId, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    public static int IndexOfSession(IReadOnlyList<SessionDefinition> sessions, string sessionId)
    {
        for (int i = 0; i < sessions.Count; i++)
        {
            if (string.Equals(sessions[i].Id, sessionId, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    public static void CopyToArray<T>(IReadOnlyList<T> source, T[] destination)
    {
        for (int i = 0; i < source.Count; i++)
        {
            destination[i] = source[i];
        }
    }
}
