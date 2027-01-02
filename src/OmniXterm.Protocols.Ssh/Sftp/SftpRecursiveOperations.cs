namespace OmniXterm.Protocols.Ssh.Sftp;

internal readonly record struct SftpNodeInfo(bool IsDirectory, bool IsSymlink);

internal readonly record struct SftpChildEntry(string Name, bool IsDirectory, bool IsSymlink);

internal static class SftpRecursiveOperations
{
    public static async Task DeleteAsync(
        string remotePath,
        bool recursive,
        Func<string, CancellationToken, Task<SftpNodeInfo>> lstatAsync,
        Func<string, CancellationToken, Task<IReadOnlyList<SftpChildEntry>>> listChildrenAsync,
        Func<string, CancellationToken, Task> deleteFileAsync,
        Func<string, CancellationToken, Task> deleteDirectoryAsync,
        CancellationToken ct)
    {
        string normalized = RemotePathHelper.NormalizeRemotePath(remotePath);
        SftpNodeInfo info = await lstatAsync(normalized, ct).ConfigureAwait(false);

        if (!info.IsDirectory || info.IsSymlink)
        {
            await deleteFileAsync(normalized, ct).ConfigureAwait(false);
            return;
        }

        if (recursive)
        {
            IReadOnlyList<SftpChildEntry> children = await listChildrenAsync(normalized, ct).ConfigureAwait(false);
            foreach (SftpChildEntry child in children)
            {
                ct.ThrowIfCancellationRequested();
                RemotePathHelper.ValidateRemoteEntryName(child.Name);
                string childPath = RemotePathHelper.CombineRemotePath(normalized, child.Name);
                await DeleteAsync(
                    childPath,
                    recursive: true,
                    lstatAsync,
                    listChildrenAsync,
                    deleteFileAsync,
                    deleteDirectoryAsync,
                    ct).ConfigureAwait(false);
            }
        }

        await deleteDirectoryAsync(normalized, ct).ConfigureAwait(false);
    }

    public static async Task ChangePermissionsAsync(
        string remotePath,
        bool recursive,
        Func<string, CancellationToken, Task<SftpNodeInfo>> lstatAsync,
        Func<string, CancellationToken, Task<IReadOnlyList<SftpChildEntry>>> listChildrenAsync,
        Func<string, CancellationToken, Task> applyPermissionsAsync,
        CancellationToken ct)
    {
        string normalized = RemotePathHelper.NormalizeRemotePath(remotePath);
        SftpNodeInfo info = await lstatAsync(normalized, ct).ConfigureAwait(false);
        if (info.IsSymlink)
        {
            return;
        }

        await applyPermissionsAsync(normalized, ct).ConfigureAwait(false);
        if (!recursive || !info.IsDirectory)
        {
            return;
        }

        IReadOnlyList<SftpChildEntry> children = await listChildrenAsync(normalized, ct).ConfigureAwait(false);
        foreach (SftpChildEntry child in children)
        {
            ct.ThrowIfCancellationRequested();
            RemotePathHelper.ValidateRemoteEntryName(child.Name);
            if (child.IsSymlink)
            {
                continue;
            }

            string childPath = RemotePathHelper.CombineRemotePath(normalized, child.Name);
            await ChangePermissionsAsync(
                childPath,
                recursive: true,
                lstatAsync,
                listChildrenAsync,
                applyPermissionsAsync,
                ct).ConfigureAwait(false);
        }
    }

    public static async Task ChangeOwnerAsync(
        string remotePath,
        bool recursive,
        Func<string, CancellationToken, Task<SftpNodeInfo>> lstatAsync,
        Func<string, CancellationToken, Task<IReadOnlyList<SftpChildEntry>>> listChildrenAsync,
        Func<string, CancellationToken, Task> applyOwnerAsync,
        CancellationToken ct)
    {
        string normalized = RemotePathHelper.NormalizeRemotePath(remotePath);
        SftpNodeInfo info = await lstatAsync(normalized, ct).ConfigureAwait(false);
        if (info.IsSymlink)
        {
            return;
        }

        await applyOwnerAsync(normalized, ct).ConfigureAwait(false);
        if (!recursive || !info.IsDirectory)
        {
            return;
        }

        IReadOnlyList<SftpChildEntry> children = await listChildrenAsync(normalized, ct).ConfigureAwait(false);
        foreach (SftpChildEntry child in children)
        {
            ct.ThrowIfCancellationRequested();
            RemotePathHelper.ValidateRemoteEntryName(child.Name);
            if (child.IsSymlink)
            {
                continue;
            }

            string childPath = RemotePathHelper.CombineRemotePath(normalized, child.Name);
            await ChangeOwnerAsync(
                childPath,
                recursive: true,
                lstatAsync,
                listChildrenAsync,
                applyOwnerAsync,
                ct).ConfigureAwait(false);
        }
    }
}
