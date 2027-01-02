using OmniXterm.Contracts.Protocols;

namespace OmniXterm.Protocols.Ssh.Sftp;

internal static class SftpDirectoryOperations
{
    public static async Task UploadDirectoryAsync(
        ISftpClient client,
        string localDirectory,
        string remoteDirectory,
        IProgress<long>? progress,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(localDirectory);
        string normalizedRemoteRoot = RemotePathHelper.NormalizeRemotePath(remoteDirectory);

        string fullLocalRoot = Path.GetFullPath(localDirectory);
        if (!Directory.Exists(fullLocalRoot))
        {
            throw new DirectoryNotFoundException($"Local directory not found: '{fullLocalRoot}'.");
        }

        await EnsureRemoteDirectoryExistsAsync(client, normalizedRemoteRoot, ct).ConfigureAwait(false);

        long cumulativeBytes = 0;
        var queue = new Queue<(string LocalDir, string RemoteDir)>();
        queue.Enqueue((fullLocalRoot, normalizedRemoteRoot));

        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            (string currentLocal, string currentRemote) = queue.Dequeue();
            await EnqueueLocalSubdirectoriesAsync(client, currentLocal, currentRemote, queue, ct).ConfigureAwait(false);
            cumulativeBytes = await UploadLocalFilesAsync(client, currentLocal, currentRemote, cumulativeBytes, progress, ct)
                .ConfigureAwait(false);
        }
    }

    public static async Task DownloadDirectoryAsync(
        ISftpClient client,
        string remoteDirectory,
        string localDirectory,
        IProgress<long>? progress,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        string normalizedRemoteRoot = RemotePathHelper.NormalizeRemotePath(remoteDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(localDirectory);

        string fullLocalRoot = Path.GetFullPath(localDirectory);
        Directory.CreateDirectory(fullLocalRoot);

        long cumulativeBytes = 0;
        var queue = new Queue<(string RemoteDir, string RelativePrefix)>();
        queue.Enqueue((normalizedRemoteRoot, string.Empty));

        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            (string currentRemote, string relativePrefix) = queue.Dequeue();
            IReadOnlyList<RemoteFileEntry> entries = await client.ListDirectoryAsync(currentRemote, ct).ConfigureAwait(false);
            cumulativeBytes = await DownloadEntriesAsync(
                client, entries, currentRemote, relativePrefix, fullLocalRoot, cumulativeBytes, progress, queue, ct)
                .ConfigureAwait(false);
        }
    }

    public static async Task<IReadOnlyList<RemoteFileEntry>> SearchAsync(
        ISftpClient client,
        string rootRemotePath,
        RemoteFileSearchOptions options,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        string normalizedRoot = RemotePathHelper.NormalizeRemotePath(rootRemotePath);

        var state = new SearchState(
            Math.Max(0, options.MaxDepth),
            Math.Max(1, options.MaxResults),
            Math.Max(1, options.MaxVisitedEntries),
            normalizedRoot);

        while (state.CanContinue)
        {
            ct.ThrowIfCancellationRequested();
            (string currentDir, int depth) = state.Queue.Dequeue();
            IReadOnlyList<RemoteFileEntry> entries = await client.ListDirectoryAsync(currentDir, ct).ConfigureAwait(false);
            ProcessSearchEntries(entries, depth, options, state, ct);
        }

        return state.Matches;
    }

    private static async Task EnqueueLocalSubdirectoriesAsync(
        ISftpClient client,
        string currentLocal,
        string currentRemote,
        Queue<(string LocalDir, string RemoteDir)> queue,
        CancellationToken ct)
    {
        foreach (string subDir in Directory.EnumerateDirectories(currentLocal))
        {
            ct.ThrowIfCancellationRequested();
            if (IsReparsePoint(subDir))
            {
                continue;
            }

            string dirName = Path.GetFileName(subDir);
            string childRemote = RemotePathHelper.CombineRemotePath(currentRemote, dirName);
            await EnsureRemoteDirectoryExistsAsync(client, childRemote, ct).ConfigureAwait(false);
            queue.Enqueue((subDir, childRemote));
        }
    }

    private static async Task<long> UploadLocalFilesAsync(
        ISftpClient client,
        string currentLocal,
        string currentRemote,
        long cumulativeBytes,
        IProgress<long>? progress,
        CancellationToken ct)
    {
        foreach (string filePath in Directory.EnumerateFiles(currentLocal))
        {
            ct.ThrowIfCancellationRequested();
            if (IsReparsePoint(filePath))
            {
                continue;
            }

            string fileName = Path.GetFileName(filePath);
            string childRemote = RemotePathHelper.CombineRemotePath(currentRemote, fileName);
            long baseOffset = cumulativeBytes;
            long fileBytes = new FileInfo(filePath).Length;
            IProgress<long>? fileProgress = progress is null
                ? null
                : new Progress<long>(written => progress.Report(baseOffset + written));

            await client.UploadFileAsync(filePath, childRemote, 0, fileProgress, ct).ConfigureAwait(false);
            cumulativeBytes += fileBytes;
            progress?.Report(cumulativeBytes);
        }

        return cumulativeBytes;
    }

    private static async Task<long> DownloadEntriesAsync(
        ISftpClient client,
        IReadOnlyList<RemoteFileEntry> entries,
        string currentRemote,
        string relativePrefix,
        string fullLocalRoot,
        long cumulativeBytes,
        IProgress<long>? progress,
        Queue<(string RemoteDir, string RelativePrefix)> queue,
        CancellationToken ct)
    {
        foreach (RemoteFileEntry entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            RemotePathHelper.ValidateRemoteEntryName(entry.Name);

            string nextRelative = string.IsNullOrEmpty(relativePrefix)
                ? entry.Name
                : relativePrefix + "/" + entry.Name;
            string safeLocalTarget = RemotePathHelper.ResolveSafeLocalPath(fullLocalRoot, nextRelative);
            string entryRemotePath = RemotePathHelper.CombineRemotePath(currentRemote, entry.Name);

            if (entry.IsSymlink)
            {
                continue;
            }

            if (entry.IsDirectory)
            {
                Directory.CreateDirectory(safeLocalTarget);
                queue.Enqueue((entryRemotePath, nextRelative));
                continue;
            }

            long baseOffset = cumulativeBytes;
            IProgress<long>? fileProgress = progress is null
                ? null
                : new Progress<long>(downloaded => progress.Report(baseOffset + downloaded));

            await client.DownloadFileAsync(entryRemotePath, safeLocalTarget, 0, fileProgress, ct).ConfigureAwait(false);
            cumulativeBytes += entry.SizeBytes > 0 ? entry.SizeBytes : new FileInfo(safeLocalTarget).Length;
            progress?.Report(cumulativeBytes);
        }

        return cumulativeBytes;
    }

    private static void ProcessSearchEntries(
        IReadOnlyList<RemoteFileEntry> entries,
        int depth,
        RemoteFileSearchOptions options,
        SearchState state,
        CancellationToken ct)
    {
        foreach (RemoteFileEntry entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (++state.VisitedCount > state.MaxVisited || state.Matches.Count >= state.MaxResults)
            {
                break;
            }

            bool matchesFilter = (!entry.IsDirectory || options.IncludeDirectories)
                && RemotePathHelper.MatchesPattern(entry.Name, options.Pattern, options.UseGlob, options.IgnoreCase);
            if (matchesFilter)
            {
                state.Matches.Add(entry);
            }

            if (entry.IsDirectory && depth < state.MaxDepth && (!entry.IsSymlink || options.FollowSymlinks))
            {
                string childPath = RemotePathHelper.NormalizeRemotePath(entry.FullPath);
                string dedupKey = entry.IsSymlink && !string.IsNullOrWhiteSpace(entry.SymlinkTarget)
                    ? RemotePathHelper.NormalizeRemotePath(entry.SymlinkTarget)
                    : childPath;

                if (state.VisitedDirs.Add(dedupKey))
                {
                    state.Queue.Enqueue((childPath, depth + 1));
                }
            }
        }
    }

    private static async Task EnsureRemoteDirectoryExistsAsync(ISftpClient client, string remotePath, CancellationToken ct)
    {
        if (!await client.ExistsAsync(remotePath, ct).ConfigureAwait(false))
        {
            await client.CreateDirectoryAsync(remotePath, recursive: true, ct).ConfigureAwait(false);
        }
    }

    private static bool IsReparsePoint(string path) =>
        File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    private sealed class SearchState
    {
        public SearchState(int maxDepth, int maxResults, int maxVisited, string root)
        {
            MaxDepth = maxDepth;
            MaxResults = maxResults;
            MaxVisited = maxVisited;
            VisitedDirs.Add(root);
            Queue.Enqueue((root, 0));
        }

        public int MaxDepth { get; }
        public int MaxResults { get; }
        public int MaxVisited { get; }
        public int VisitedCount { get; set; }
        public List<RemoteFileEntry> Matches { get; } = [];
        public HashSet<string> VisitedDirs { get; } = new(StringComparer.Ordinal);
        public Queue<(string DirPath, int Depth)> Queue { get; } = new();
        public bool CanContinue => Queue.Count > 0 && Matches.Count < MaxResults && VisitedCount < MaxVisited;
    }
}
