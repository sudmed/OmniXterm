using OmniXterm.Contracts.Sessions;
using SearchToken = OmniXterm.Core.Sessions.SessionSearchScoring.SearchToken;

namespace OmniXterm.Core.Sessions;

internal static class SessionSearchFolderCache
{
    public static Dictionary<string, FolderSearchMeta> Build(
        IReadOnlyList<SessionFolder> folders,
        SearchToken[] tokens)
    {
        var result = new Dictionary<string, FolderSearchMeta>(folders.Count, StringComparer.Ordinal);
        if (folders.Count == 0)
        {
            return result;
        }

        var folderById = new Dictionary<string, SessionFolder>(folders.Count, StringComparer.Ordinal);
        for (int i = 0; i < folders.Count; i++)
        {
            folderById.TryAdd(folders[i].Id, folders[i]);
        }

        var chain = new List<SessionFolder>(8);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var inheritedTags = new List<string>();
        var seenTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < folders.Count; i++)
        {
            if (!result.ContainsKey(folders[i].Id))
            {
                PopulateFolderChain(folders[i], folderById, chain, visited, inheritedTags, seenTags, result, tokens);
            }
        }

        return result;
    }

    private static void PopulateFolderChain(
        SessionFolder start,
        Dictionary<string, SessionFolder> folderById,
        List<SessionFolder> chain,
        HashSet<string> visited,
        List<string> inheritedTags,
        HashSet<string> seenTags,
        Dictionary<string, FolderSearchMeta> result,
        SearchToken[] tokens)
    {
        CollectChainToRoot(start, folderById, chain, visited);
        inheritedTags.Clear();
        seenTags.Clear();

        string path = string.Empty;
        string? username = null;
        for (int j = chain.Count - 1; j >= 0; j--)
        {
            SessionFolder node = chain[j];
            path = path.Length == 0 ? node.Name : $"{path} / {node.Name}";
            if (node.Overrides?.Username is not null)
            {
                username = node.Overrides.Username;
            }

            AppendTags(node.Overrides?.Tags, inheritedTags, seenTags);
            if (!result.ContainsKey(node.Id))
            {
                int[]? pathScores = ScoreSingleFieldTokens(path, tokens, weight: 2);
                int[]? usernameScores = ScoreSingleFieldTokens(username, tokens, weight: 2);
                int[]? tagScores = ScoreTagListTokens(inheritedTags, tokens);
                result.TryAdd(node.Id, new FolderSearchMeta(path, pathScores, usernameScores, tagScores));
            }
        }
    }

    private static void CollectChainToRoot(
        SessionFolder start,
        Dictionary<string, SessionFolder> folderById,
        List<SessionFolder> chain,
        HashSet<string> visited)
    {
        chain.Clear();
        visited.Clear();
        SessionFolder? cursor = start;
        while (cursor is not null && visited.Add(cursor.Id))
        {
            chain.Add(cursor);
            cursor = cursor.ParentId is not null && folderById.TryGetValue(cursor.ParentId, out SessionFolder? parent)
                ? parent
                : null;
        }
    }

    private static void AppendTags(
        IReadOnlyList<string>? tags,
        List<string> inheritedTags,
        HashSet<string> seenTags)
    {
        if (tags is null)
        {
            return;
        }

        for (int i = 0; i < tags.Count; i++)
        {
            string tag = tags[i];
            if (!string.IsNullOrWhiteSpace(tag) && seenTags.Add(tag))
            {
                inheritedTags.Add(tag);
            }
        }
    }

    private static int[]? ScoreSingleFieldTokens(string? value, SearchToken[] tokens, int weight)
    {
        if (string.IsNullOrEmpty(value) || tokens.Length == 0)
        {
            return null;
        }

        var scores = new int[tokens.Length];
        for (int i = 0; i < tokens.Length; i++)
        {
            scores[i] = SessionSearchScoring.ScoreField(tokens[i], value, weight);
        }

        return scores;
    }

    private static int[]? ScoreTagListTokens(List<string> tags, SearchToken[] tokens)
    {
        if (tags.Count == 0 || tokens.Length == 0)
        {
            return null;
        }

        var scores = new int[tokens.Length];
        for (int t = 0; t < tokens.Length; t++)
        {
            int best = 0;
            for (int i = 0; i < tags.Count; i++)
            {
                int score = SessionSearchScoring.ScoreField(tokens[t], tags[i], weight: 3);
                if (score > best)
                {
                    best = score;
                }
            }

            scores[t] = best;
        }

        return scores;
    }

    internal sealed class FolderSearchMeta(
        string path,
        int[]? pathScores,
        int[]? usernameScores,
        int[]? tagScores)
    {
        public string Path { get; } = path;

        public int GetPathScore(int tokenIndex) =>
            pathScores is not null && (uint)tokenIndex < (uint)pathScores.Length ? pathScores[tokenIndex] : 0;

        public int GetUsernameScore(int tokenIndex) =>
            usernameScores is not null && (uint)tokenIndex < (uint)usernameScores.Length ? usernameScores[tokenIndex] : 0;

        public int GetTagScore(int tokenIndex) =>
            tagScores is not null && (uint)tokenIndex < (uint)tagScores.Length ? tagScores[tokenIndex] : 0;
    }
}
