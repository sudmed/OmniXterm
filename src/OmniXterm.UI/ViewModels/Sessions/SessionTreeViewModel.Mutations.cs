using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Sessions;

namespace OmniXterm.UI.ViewModels.Sessions;

public sealed partial class SessionTreeViewModel
{
    public async Task<SessionFolder> CreateFolderAsync(
        string name,
        string? parentId = null,
        string? colorHex = null,
        SessionOverrides? overrides = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var folder = new SessionFolder(
            Id: $"f-{Guid.NewGuid():N}"[..10],
            ParentId: string.IsNullOrWhiteSpace(parentId) ? null : parentId,
            Name: name.Trim(),
            ColorHex: string.IsNullOrWhiteSpace(colorHex) ? null : colorHex.Trim(),
            Overrides: overrides);

        SessionTreeSnapshot updated = SessionTreeOperations.AddFolder(_persistedSnapshot, folder);
        await PersistAndApplyAsync(updated, ct).ConfigureAwait(true);
        if (folder.ParentId is not null)
        {
            _expandedFolderIds.Add(folder.ParentId);
        }

        _expandedFolderIds.Add(folder.Id);
        RebuildVisibleNodes(selectId: folder.Id);
        StatusMessageChanged?.Invoke($"Created folder '{folder.Name}'.");
        return folder;
    }

    public async Task UpdateFolderAsync(SessionFolder updatedFolder, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(updatedFolder);
        SessionTreeSnapshot updated = SessionTreeOperations.UpdateFolder(_persistedSnapshot, updatedFolder);
        await PersistAndApplyAsync(updated, ct).ConfigureAwait(true);
        RebuildVisibleNodes(selectId: updatedFolder.Id);
        StatusMessageChanged?.Invoke($"Updated folder '{updatedFolder.Name}'.");
    }

    public async Task DeleteFolderAsync(string folderId, bool recursive = true, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderId);
        SessionTreeSnapshot updated = SessionTreeOperations.DeleteFolder(_persistedSnapshot, folderId, recursive);
        _expandedFolderIds.Remove(folderId);
        await PersistAndApplyAsync(updated, ct).ConfigureAwait(true);
        RebuildVisibleNodes();
        StatusMessageChanged?.Invoke("Deleted folder.");
    }

    public async Task SaveSessionAsync(SessionDefinition session, bool isNew, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        SessionTreeSnapshot updated = isNew
            ? SessionTreeOperations.AddSession(_persistedSnapshot, session)
            : SessionTreeOperations.UpdateSession(_persistedSnapshot, session);

        await PersistAndApplyAsync(updated, ct).ConfigureAwait(true);
        if (!string.IsNullOrWhiteSpace(session.FolderId))
        {
            _expandedFolderIds.Add(session.FolderId);
        }

        RebuildVisibleNodes(selectId: session.Id);
        StatusMessageChanged?.Invoke(isNew ? $"Created session '{session.Name}'." : $"Updated session '{session.Name}'.");
    }

    public async Task<SessionDefinition> DuplicateSessionAsync(string sessionId, CancellationToken ct = default)
    {
        SessionDefinition? source = FindSession(EffectiveSnapshot, sessionId)
            ?? throw new KeyNotFoundException($"Session '{sessionId}' was not found.");

        string? targetFolderId = source.IsReadOnly ? null : source.FolderId;
        var copy = source with
        {
            Id = $"s-{Guid.NewGuid():N}"[..10],
            FolderId = targetFolderId,
            Name = $"{source.Name} (Copy)",
            IsReadOnly = false,
        };

        await SaveSessionAsync(copy, isNew: true, ct).ConfigureAwait(true);
        return copy;
    }

    public async Task DeleteSessionAsync(string sessionId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        SessionTreeSnapshot updated = SessionTreeOperations.DeleteSession(_persistedSnapshot, sessionId);
        await PersistAndApplyAsync(updated, ct).ConfigureAwait(true);
        RebuildVisibleNodes();
        StatusMessageChanged?.Invoke("Deleted session.");
    }

    public async Task ToggleFavoriteAsync(string sessionId, CancellationToken ct = default)
    {
        SessionDefinition? session = FindSession(_persistedSnapshot, sessionId);
        if (session is null || session.IsReadOnly)
        {
            return;
        }

        SessionTreeSnapshot updated = SessionTreeOperations.SetFavorite(_persistedSnapshot, sessionId, !session.IsFavorite);
        await PersistAndApplyAsync(updated, ct).ConfigureAwait(true);
        RebuildVisibleNodes(selectId: sessionId);
    }

    public async Task RecordRecentAsync(string sessionId, CancellationToken ct = default)
    {
        if (FindSession(_persistedSnapshot, sessionId) is null)
        {
            return;
        }

        SessionTreeSnapshot updated = SessionTreeOperations.RecordRecentSession(_persistedSnapshot, sessionId);
        await PersistAndApplyAsync(updated, ct).ConfigureAwait(true);
        RebuildVisibleNodes(selectId: SelectedNode?.Id);
    }

    public async Task RenameNodeAsync(SessionTreeNodeViewModel node, string newName, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(node);
        string trimmed = newName?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed) || !node.IsEditable)
        {
            return;
        }

        if (node.IsFolder && node.Folder is not null)
        {
            await UpdateFolderAsync(node.Folder with { Name = trimmed }, ct).ConfigureAwait(true);
            return;
        }

        if (node.Session is not null)
        {
            await SaveSessionAsync(node.Session with { Name = trimmed }, isNew: false, ct).ConfigureAwait(true);
        }
    }

    public async Task<int> MergeImportedResultAsync(ImportResult imported, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(imported);
        var priorFolderIds = new HashSet<string>(_persistedSnapshot.Folders.Select(static f => f.Id), StringComparer.Ordinal);
        SessionTreeSnapshot updated = SessionImportMerger.Merge(_persistedSnapshot, imported);
        await PersistAndApplyAsync(updated, ct).ConfigureAwait(true);
        ExpandTopLevelFolders(updated.Folders);
        foreach (SessionFolder folder in updated.Folders)
        {
            if (!priorFolderIds.Contains(folder.Id))
            {
                _expandedFolderIds.Add(folder.Id);
            }
        }

        RebuildVisibleNodes();
        StatusMessageChanged?.Invoke(
            $"Imported {imported.Sessions.Count} session(s) from {imported.SourceName} ({imported.Warnings.Count} warning(s)).");
        return imported.Sessions.Count;
    }
}
