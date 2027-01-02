using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Sftp;

namespace OmniXterm.UI.ViewModels.Sftp;

public sealed partial class SftpCommanderViewModel
{
    public void EnqueueExternalFilesDropIntoPane(SftpCommanderPaneViewModel targetPane, IEnumerable<string> localPaths)
    {
        ArgumentNullException.ThrowIfNull(targetPane);
        ArgumentNullException.ThrowIfNull(localPaths);

        List<(string FullPath, string Name, bool IsDir)> validItems = CollectValidLocalDropItems(localPaths);
        if (validItems.Count == 0)
        {
            return;
        }

        if (targetPane.IsLocal)
        {
            _ = CopyExternalItemsToLocalPaneAsync(targetPane, validItems);
            return;
        }

        if (targetPane.RemoteBinding is not { } remote)
        {
            return;
        }

        foreach ((string fullPath, string name, bool isDir) in validItems)
        {
            string dest = RemotePathHelper.CombineRemotePath(targetPane.CurrentPath, name);
            _transferQueue.Enqueue(new TransferRequest(
                SourceSessionId: remote.SessionId,
                Direction: TransferDirection.Upload,
                SourcePath: fullPath,
                DestinationPath: dest,
                ConflictPolicy: TransferConflictPolicy.Overwrite,
                IsDirectory: isDir));
        }

        StatusMessage = $"Queued {validItems.Count} dropped item(s) into {targetPane.PaneId} pane.";
    }

    private async Task<string?> TransferLocalToLocalAsync(
        SftpCommanderPaneViewModel targetPane,
        SftpFileItemViewModel entry,
        bool isMove,
        CancellationToken ct)
    {
        string dest = RemotePathHelper.ResolveSafeLocalPath(targetPane.CurrentPath, entry.Name);
        if (IsLocalSelfOrDescendant(entry.FullPath, dest, entry.IsDirectory))
        {
            StatusMessage = "Cannot copy or move a local item onto itself or into a descendant.";
            return null;
        }

        await Task.Run(() =>
        {
            if (isMove)
            {
                if (entry.IsDirectory) { Directory.Move(entry.FullPath, dest); }
                else { File.Move(entry.FullPath, dest, overwrite: true); }
            }
            else
            {
                CopyLocalPath(entry.FullPath, dest, entry.IsDirectory);
            }
        }, ct).ConfigureAwait(true);

        await LeftPane.RefreshAsync(ct).ConfigureAwait(true);
        await RightPane.RefreshAsync(ct).ConfigureAwait(true);
        StatusMessage = $"{(isMove ? "Moved" : "Copied")} '{entry.Name}'.";
        return dest;
    }

    private async Task CopyExternalItemsToLocalPaneAsync(
        SftpCommanderPaneViewModel targetPane,
        List<(string FullPath, string Name, bool IsDir)> items)
    {
        string targetDir = targetPane.CurrentPath;
        int copied;
        try
        {
            copied = await Task.Run(() => CopyLocalDropBatch(targetDir, items)).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Local drop copy failed: {ex.Message}";
            return;
        }

        if (copied > 0 && !_disposed)
        {
            StatusMessage = $"Copied {copied} dropped item(s) into {targetPane.PaneId} pane.";
            await targetPane.RefreshAsync().ConfigureAwait(true);
        }
    }

    private static int CopyLocalDropBatch(
        string targetDir,
        List<(string FullPath, string Name, bool IsDir)> items)
    {
        int copied = 0;
        foreach ((string sourcePath, string name, bool isDir) in items)
        {
            string dest = RemotePathHelper.ResolveSafeLocalPath(targetDir, name);
            if (IsLocalSelfOrDescendant(sourcePath, dest, isDir))
            {
                continue;
            }

            CopyLocalPath(sourcePath, dest, isDir);
            copied++;
        }

        return copied;
    }

    private static List<(string FullPath, string Name, bool IsDir)> CollectValidLocalDropItems(
        IEnumerable<string> localPaths)
    {
        var items = new List<(string FullPath, string Name, bool IsDir)>();
        foreach (string rawPath in localPaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            string full = Path.GetFullPath(rawPath);
            bool isDir = Directory.Exists(full);
            bool isFile = !isDir && File.Exists(full);
            if (!isDir && !isFile)
            {
                continue;
            }

            string name = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!string.IsNullOrWhiteSpace(name))
            {
                items.Add((full, name, isDir));
            }
        }

        return items;
    }

    private static bool IsLocalSelfOrDescendant(string sourcePath, string destPath, bool isDirectory)
    {
        StringComparison cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string fullSource = Path.GetFullPath(sourcePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string fullDest = Path.GetFullPath(destPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(fullSource, fullDest, cmp))
        {
            return true;
        }

        return isDirectory && fullDest.StartsWith(fullSource + Path.DirectorySeparatorChar, cmp);
    }

    private static void CopyLocalPath(string source, string dest, bool isDirectory)
    {
        if (!isDirectory)
        {
            File.Copy(source, dest, overwrite: true);
            return;
        }

        Directory.CreateDirectory(dest);
        foreach (string file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(dest, Path.GetFileName(file)), overwrite: true);
        }

        foreach (string subDir in Directory.EnumerateDirectories(source))
        {
            CopyLocalPath(subDir, Path.Combine(dest, Path.GetFileName(subDir)), isDirectory: true);
        }
    }
}
