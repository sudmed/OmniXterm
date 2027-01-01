using OmniXterm.Contracts.Sessions;
using FolderSearchMeta = OmniXterm.Core.Sessions.SessionSearchFolderCache.FolderSearchMeta;
using SearchToken = OmniXterm.Core.Sessions.SessionSearchScoring.SearchToken;

namespace OmniXterm.Core.Sessions;

public sealed class SessionSearchService : ISessionSearchService
{
    public IReadOnlyList<SessionSearchHit> FuzzySearch(
        SessionTreeSnapshot snapshot,
        string query,
        int maxResults = 100)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (maxResults <= 0 || snapshot.Sessions.Count == 0)
        {
            return Array.Empty<SessionSearchHit>();
        }

        ReadOnlySpan<char> trimmedQuery = query is null ? ReadOnlySpan<char>.Empty : query.AsSpan().Trim();
        if (trimmedQuery.IsEmpty)
        {
            Dictionary<string, FolderSearchMeta> emptyMeta = SessionSearchFolderCache.Build(
                snapshot.Folders,
                Array.Empty<SearchToken>());
            return CollectDefaultHits(snapshot.Sessions, emptyMeta, maxResults);
        }

        return RunFuzzySearch(snapshot, trimmedQuery, maxResults);
    }

    private static IReadOnlyList<SessionSearchHit> RunFuzzySearch(
        SessionTreeSnapshot snapshot,
        ReadOnlySpan<char> trimmedQuery,
        int maxResults)
    {
        Span<Range> tokenRanges = stackalloc Range[8];
        int tokenCount = SplitTokens(trimmedQuery, tokenRanges);
        SearchToken[] tokens = SessionSearchScoring.BuildTokens(trimmedQuery, tokenRanges[..tokenCount]);
        int[,] protocolScores = SessionSearchScoring.BuildProtocolScores(tokens);
        Dictionary<string, FolderSearchMeta> folderMeta = SessionSearchFolderCache.Build(snapshot.Folders, tokens);
        var tagCache = new Dictionary<string, int[]>(StringComparer.Ordinal);

        var heap = new PriorityQueue<SessionSearchHit, HitSortKey>(
            Math.Min(maxResults + 1, snapshot.Sessions.Count),
            MinHeapComparer.Instance);

        string? lastFolderId = null;
        FolderSearchMeta? lastMeta = null;

        for (int i = 0; i < snapshot.Sessions.Count; i++)
        {
            SessionDefinition session = snapshot.Sessions[i];
            FolderSearchMeta? meta = ResolveMetaCached(session.FolderId, folderMeta, ref lastFolderId, ref lastMeta);
            int score = SessionSearchScoring.ScoreSession(session, meta, tokens, protocolScores, tagCache);
            if (score <= 0)
            {
                continue;
            }

            if (session.IsFavorite)
            {
                score += 20;
            }

            string folderPath = meta?.Path ?? string.Empty;
            EnqueueBounded(heap, new SessionSearchHit(session, folderPath, score), maxResults);
        }

        return DrainSortedDescending(heap);
    }

    private static IReadOnlyList<SessionSearchHit> CollectDefaultHits(
        IReadOnlyList<SessionDefinition> sessions,
        Dictionary<string, FolderSearchMeta> folderMeta,
        int maxResults)
    {
        var heap = new PriorityQueue<SessionSearchHit, HitSortKey>(
            Math.Min(maxResults + 1, sessions.Count),
            MinHeapComparer.Instance);

        string? lastFolderId = null;
        FolderSearchMeta? lastMeta = null;

        for (int i = 0; i < sessions.Count; i++)
        {
            SessionDefinition session = sessions[i];
            FolderSearchMeta? meta = ResolveMetaCached(session.FolderId, folderMeta, ref lastFolderId, ref lastMeta);
            string folderPath = meta?.Path ?? string.Empty;
            int score = session.IsFavorite ? 100 : 1;
            EnqueueBounded(heap, new SessionSearchHit(session, folderPath, score), maxResults);
        }

        return DrainSortedDescending(heap);
    }

    private static void EnqueueBounded(
        PriorityQueue<SessionSearchHit, HitSortKey> heap,
        SessionSearchHit hit,
        int maxResults)
    {
        var key = new HitSortKey(hit.Score, hit.Session.Name, hit.Session.Id);
        if (heap.Count < maxResults)
        {
            heap.Enqueue(hit, key);
            return;
        }

        if (heap.TryPeek(out _, out HitSortKey worstKey) &&
            MinHeapComparer.Instance.Compare(key, worstKey) > 0)
        {
            heap.DequeueEnqueue(hit, key);
        }
    }

    private static SessionSearchHit[] DrainSortedDescending(PriorityQueue<SessionSearchHit, HitSortKey> heap)
    {
        if (heap.Count == 0)
        {
            return Array.Empty<SessionSearchHit>();
        }

        var results = new SessionSearchHit[heap.Count];
        for (int i = results.Length - 1; i >= 0; i--)
        {
            results[i] = heap.Dequeue();
        }

        return results;
    }

    private static int SplitTokens(ReadOnlySpan<char> query, Span<Range> destination)
    {
        int count = 0;
        int start = 0;
        while (start < query.Length && count < destination.Length)
        {
            while (start < query.Length && char.IsWhiteSpace(query[start]))
            {
                start++;
            }

            if (start >= query.Length)
            {
                break;
            }

            int end = start;
            while (end < query.Length && !char.IsWhiteSpace(query[end]))
            {
                end++;
            }

            destination[count++] = new Range(start, end);
            start = end;
        }

        return count;
    }

    private static FolderSearchMeta? ResolveMetaCached(
        string? folderId,
        Dictionary<string, FolderSearchMeta> folderMeta,
        ref string? lastFolderId,
        ref FolderSearchMeta? lastMeta)
    {
        if (string.IsNullOrWhiteSpace(folderId))
        {
            return null;
        }

        if (ReferenceEquals(folderId, lastFolderId) || string.Equals(folderId, lastFolderId, StringComparison.Ordinal))
        {
            return lastMeta;
        }

        lastFolderId = folderId;
        lastMeta = folderMeta.TryGetValue(folderId, out FolderSearchMeta? meta) ? meta : null;
        return lastMeta;
    }

    private readonly record struct HitSortKey(int Score, string Name, string Id);

    private sealed class MinHeapComparer : IComparer<HitSortKey>
    {
        public static readonly MinHeapComparer Instance = new();

        public int Compare(HitSortKey x, HitSortKey y)
        {
            int scoreCmp = x.Score.CompareTo(y.Score);
            if (scoreCmp != 0)
            {
                return scoreCmp;
            }

            int nameCmp = string.Compare(y.Name, x.Name, StringComparison.OrdinalIgnoreCase);
            if (nameCmp != 0)
            {
                return nameCmp;
            }

            return string.Compare(y.Id, x.Id, StringComparison.Ordinal);
        }
    }
}
