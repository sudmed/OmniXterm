using OmniXterm.Contracts.Sessions;
using FolderSearchMeta = OmniXterm.Core.Sessions.SessionSearchFolderCache.FolderSearchMeta;

namespace OmniXterm.Core.Sessions;

internal static class SessionSearchScoring
{
    private static readonly string[] ProtocolNames = CreateProtocolNames();

    public static SearchToken[] BuildTokens(ReadOnlySpan<char> query, ReadOnlySpan<Range> tokenRanges)
    {
        var tokens = new SearchToken[tokenRanges.Length];
        for (int i = 0; i < tokenRanges.Length; i++)
        {
            ReadOnlySpan<char> span = query[tokenRanges[i]];
            tokens[i] = SearchToken.Create(span.ToString());
        }

        return tokens;
    }

    public static int[,] BuildProtocolScores(SearchToken[] tokens)
    {
        var scores = new int[ProtocolNames.Length, tokens.Length];
        for (int p = 0; p < ProtocolNames.Length; p++)
        {
            string? name = ProtocolNames[p];
            if (name is null)
            {
                continue;
            }

            for (int t = 0; t < tokens.Length; t++)
            {
                scores[p, t] = ScoreField(tokens[t], name, weight: 2);
            }
        }

        return scores;
    }

    public static int ScoreSession(
        SessionDefinition session,
        FolderSearchMeta? folderMeta,
        SearchToken[] tokens,
        int[,] protocolScores,
        Dictionary<string, int[]> tagCache)
    {
        int totalScore = 0;
        int protocolIndex = (int)session.Protocol;
        bool validProtocol = (uint)protocolIndex < (uint)ProtocolNames.Length;

        for (int i = 0; i < tokens.Length; i++)
        {
            int protoScore = validProtocol ? protocolScores[protocolIndex, i] : 0;
            int best = ScoreSingleToken(session, folderMeta, tokens[i], i, tokens.Length, protoScore, tagCache);
            if (best <= 0)
            {
                return 0;
            }

            totalScore += best;
        }

        return totalScore;
    }

    private static int ScoreSingleToken(
        SessionDefinition session,
        FolderSearchMeta? folderMeta,
        SearchToken token,
        int tokenIndex,
        int tokenCount,
        int protocolScore,
        Dictionary<string, int[]> tagCache)
    {
        int best = protocolScore;
        if (folderMeta is not null)
        {
            best = Math.Max(best, folderMeta.GetPathScore(tokenIndex));
            best = Math.Max(best, folderMeta.GetTagScore(tokenIndex));
        }

        string? directUsername = session.Overrides?.Username;
        if (directUsername is not null)
        {
            best = Math.Max(best, ScoreField(token, directUsername, weight: 2));
        }
        else if (folderMeta is not null)
        {
            best = Math.Max(best, folderMeta.GetUsernameScore(tokenIndex));
        }

        best = Math.Max(best, ScoreField(token, session.Name, weight: 4));
        best = Math.Max(best, ScoreField(token, session.Host, weight: 3));

        IReadOnlyList<string>? tags = session.Overrides?.Tags;
        if (tags is { Count: > 0 })
        {
            best = Math.Max(best, ScoreTags(token, tokenIndex, tokenCount, tags, tagCache));
        }

        if (session.Notes is not null)
        {
            best = Math.Max(best, ScoreField(token, session.Notes, weight: 1));
        }

        return best;
    }

    private static int ScoreTags(
        SearchToken token,
        int tokenIndex,
        int tokenCount,
        IReadOnlyList<string> tags,
        Dictionary<string, int[]> tagCache)
    {
        int best = 0;
        for (int i = 0; i < tags.Count; i++)
        {
            string tag = tags[i];
            if (!tagCache.TryGetValue(tag, out int[]? cached))
            {
                int score = ScoreField(token, tag, weight: 3);
                if (tagCache.Count < 512)
                {
                    cached = new int[tokenCount];
                    Array.Fill(cached, -1);
                    cached[tokenIndex] = score;
                    tagCache[tag] = cached;
                }

                if (score > best) best = score;
                continue;
            }

            int cachedScore = cached[tokenIndex];
            if (cachedScore < 0)
            {
                cachedScore = ScoreField(token, tag, weight: 3);
                cached[tokenIndex] = cachedScore;
            }

            if (cachedScore > best) best = cachedScore;
        }

        return best;
    }

    public static int ScoreField(SearchToken token, string candidate, int weight)
    {
        int len = candidate.Length;
        int termLen = token.Text.Length;
        if (len < termLen)
        {
            return 0;
        }

        int firstIdx = FindFirstChar(candidate, token.FirstLo, len - termLen);
        if (firstIdx < 0)
        {
            return 0;
        }

        if (termLen == 1)
        {
            return ScoreSingleCharMatch(candidate, firstIdx, weight);
        }

        if (FindFirstChar(candidate, token.SecondLo, len - 1, firstIdx + 1) < 0)
        {
            return 0;
        }

        if (firstIdx == 0)
        {
            if (len == termLen && candidate.Equals(token.Text, StringComparison.OrdinalIgnoreCase))
            {
                return 200 * weight;
            }

            if (candidate.StartsWith(token.Text, StringComparison.OrdinalIgnoreCase))
            {
                return (140 + Math.Min(termLen * 2, 20)) * weight;
            }
        }

        int relIdx = candidate.AsSpan(firstIdx).IndexOf(token.Text, StringComparison.OrdinalIgnoreCase);
        if (relIdx >= 0)
        {
            int absIdx = firstIdx + relIdx;
            int boundary = absIdx == 0 || IsBoundary(candidate[absIdx - 1]) ? 15 : 0;
            int early = Math.Max(0, 10 - absIdx);
            return (90 + boundary + early) * weight;
        }

        return ScoreSubsequenceFromFirst(token.LowerText, candidate, firstIdx, weight);
    }

    private static int FindFirstChar(string candidate, char lowerTarget, int maxStartIndex, int startIndex = 0)
    {
        if (lowerTarget < 128)
        {
            for (int i = startIndex; i <= maxStartIndex; i++)
            {
                char c = candidate[i];
                if ((uint)(c - 'A') <= ('Z' - 'A')) c = (char)(c + 32);
                if (c == lowerTarget)
                {
                    return i;
                }
            }

            return -1;
        }

        for (int i = startIndex; i <= maxStartIndex; i++)
        {
            if (char.ToLowerInvariant(candidate[i]) == lowerTarget)
            {
                return i;
            }
        }

        return -1;
    }

    private static int ScoreSingleCharMatch(string candidate, int firstIdx, int weight)
    {
        if (candidate.Length == 1)
        {
            return 200 * weight;
        }

        if (firstIdx == 0)
        {
            return 142 * weight;
        }

        int boundary = IsBoundary(candidate[firstIdx - 1]) ? 15 : 0;
        int early = Math.Max(0, 10 - firstIdx);
        return (90 + boundary + early) * weight;
    }

    private static int ScoreSubsequenceFromFirst(
        string lowerTerm,
        string candidate,
        int firstIdx,
        int weight)
    {
        int termIdx = 1;
        int consecutive = 0;
        int prevMatchIdx = firstIdx;
        int score = 40 + (firstIdx == 0 || IsBoundary(candidate[firstIdx - 1]) ? 12 : 0);

        for (int i = firstIdx + 1; i < candidate.Length; i++)
        {
            char c = candidate[i];
            if ((uint)(c - 'A') <= ('Z' - 'A')) c = (char)(c + 32);
            else if (c >= 128) c = char.ToLowerInvariant(c);

            if (c == lowerTerm[termIdx])
            {
                score += 10;
                if (prevMatchIdx == i - 1)
                {
                    consecutive++;
                    score += 12 * Math.Min(consecutive, 5);
                }
                else
                {
                    consecutive = 0;
                }

                if (IsBoundary(candidate[i - 1]))
                {
                    score += 12;
                }

                prevMatchIdx = i;
                termIdx++;
                if (termIdx == lowerTerm.Length)
                {
                    return Math.Max(10, score) * weight;
                }
            }
            else
            {
                score--;
            }
        }

        return 0;
    }

    private static bool IsBoundary(char c) =>
        c is '/' or '\\' or '-' or '_' or '.' or ' ' or ':';

    private static string[] CreateProtocolNames()
    {
        ProtocolType[] values = Enum.GetValues<ProtocolType>();
        int max = 0;
        for (int i = 0; i < values.Length; i++)
        {
            if ((int)values[i] > max) max = (int)values[i];
        }

        var names = new string[max + 1];
        for (int i = 0; i < values.Length; i++)
        {
            names[(int)values[i]] = values[i].ToString();
        }

        return names;
    }

    internal readonly record struct SearchToken(string Text, string LowerText, char FirstLo, char SecondLo)
    {
        public static SearchToken Create(string text)
        {
            string lower = text.ToLowerInvariant();
            char firstLo = lower[0];
            char secondLo = lower.Length > 1 ? lower[1] : '\0';
            return new SearchToken(text, lower, firstLo, secondLo);
        }
    }
}
