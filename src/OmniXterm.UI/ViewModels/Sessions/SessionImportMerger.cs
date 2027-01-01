using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Sessions;

namespace OmniXterm.UI.ViewModels.Sessions;

internal static class SessionImportMerger
{
    public static SessionTreeSnapshot Merge(SessionTreeSnapshot current, ImportResult imported)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(imported);

        var existingFolderIds = new HashSet<string>(
            current.Folders.Select(static f => f.Id),
            StringComparer.Ordinal);
        var folderIdMap = new Dictionary<string, string>(StringComparer.Ordinal);

        SessionTreeSnapshot withFolders = MergeFolders(current, imported.Folders, existingFolderIds, folderIdMap);
        return MergeSessions(withFolders, imported.Sessions, existingFolderIds, folderIdMap);
    }

    private static SessionTreeSnapshot MergeFolders(
        SessionTreeSnapshot current,
        IReadOnlyList<SessionFolder> folders,
        HashSet<string> existingFolderIds,
        Dictionary<string, string> folderIdMap)
    {
        SessionTreeSnapshot updated = current;
        foreach (SessionFolder folder in folders)
        {
            string targetId = EnsureUniqueId(folder.Id, "imp-f", existingFolderIds);
            folderIdMap[folder.Id] = targetId;
            string? mappedParent = ResolveMappedFolderId(folder.ParentId, existingFolderIds, folderIdMap);
            updated = SessionTreeOperations.AddFolder(
                updated,
                folder with { Id = targetId, ParentId = mappedParent });
        }

        return updated;
    }

    private static SessionTreeSnapshot MergeSessions(
        SessionTreeSnapshot current,
        IReadOnlyList<SessionDefinition> sessions,
        HashSet<string> existingFolderIds,
        Dictionary<string, string> folderIdMap)
    {
        var existingSessionIds = new HashSet<string>(
            current.Sessions.Select(static s => s.Id),
            StringComparer.Ordinal);
        SessionTreeSnapshot updated = current;

        foreach (SessionDefinition session in sessions)
        {
            string targetId = EnsureUniqueId(session.Id, "imp-s", existingSessionIds);
            string? mappedFolder = ResolveMappedFolderId(session.FolderId, existingFolderIds, folderIdMap);
            updated = SessionTreeOperations.AddSession(
                updated,
                session with { Id = targetId, FolderId = mappedFolder });
        }

        return updated;
    }

    private static string? ResolveMappedFolderId(
        string? rawFolderId,
        HashSet<string> existingFolderIds,
        Dictionary<string, string> folderIdMap)
    {
        if (string.IsNullOrWhiteSpace(rawFolderId))
        {
            return null;
        }

        string candidate = folderIdMap.TryGetValue(rawFolderId, out string? mapped) ? mapped : rawFolderId;
        return existingFolderIds.Contains(candidate) ? candidate : null;
    }

    private static string EnsureUniqueId(string candidate, string prefix, HashSet<string> existing)
    {
        if (!string.IsNullOrWhiteSpace(candidate) && existing.Add(candidate))
        {
            return candidate;
        }

        string generated;
        do
        {
            generated = $"{prefix}-{Guid.NewGuid():N}"[..Math.Min(prefix.Length + 9, prefix.Length + 33)];
        }
        while (!existing.Add(generated));

        return generated;
    }
}
