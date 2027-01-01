using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Sessions.OpenSsh;

internal static class OpenSshConfigRuleMatcher
{
    public static bool IsConcreteHostAlias(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern) || pattern.StartsWith('!'))
        {
            return false;
        }

        return !pattern.Contains('*', StringComparison.Ordinal) &&
               !pattern.Contains('?', StringComparison.Ordinal);
    }

    public static OpenSshBlockCondition ParseMatchCondition(
        string rawCriteria,
        string sourceFile,
        int lineNumber,
        OpenSshBlockCondition? parentCondition,
        List<ImportWarning> warnings)
    {
        List<string> tokens = TokenizeArguments(rawCriteria);
        if (tokens.Count == 0)
        {
            warnings.Add(new ImportWarning(sourceFile, lineNumber, "Empty 'Match' block skipped."));
            return new OpenSshBlockCondition(false, true, null, null, parentCondition);
        }

        var clauses = new List<OpenSshMatchClause>();
        int index = 0;
        while (index < tokens.Count)
        {
            if (!TryConsumeMatchClause(tokens, ref index, sourceFile, lineNumber, clauses, warnings))
            {
                return new OpenSshBlockCondition(false, true, null, null, parentCondition);
            }
        }

        return new OpenSshBlockCondition(false, false, null, clauses, parentCondition);
    }

    private static bool TryConsumeMatchClause(
        List<string> tokens,
        ref int index,
        string sourceFile,
        int lineNumber,
        List<OpenSshMatchClause> clauses,
        List<ImportWarning> warnings)
    {
        string rawToken = tokens[index++];
        bool negated = rawToken.StartsWith('!');
        string criterion = (negated ? rawToken[1..] : rawToken).ToLowerInvariant();

        if (criterion is "exec")
        {
            warnings.Add(new ImportWarning(
                sourceFile, lineNumber, "Skipped 'Match exec' directive; OmniXterm never executes commands from OpenSSH config."));
            return false;
        }

        if (criterion is "all" or "canonical" or "final")
        {
            clauses.Add(new OpenSshMatchClause(criterion, negated, Array.Empty<string>()));
            return true;
        }

        if (criterion is "host" or "originalhost" or "user")
        {
            if (index >= tokens.Count)
            {
                warnings.Add(new ImportWarning(sourceFile, lineNumber, $"Incomplete 'Match {criterion}' directive skipped."));
                return false;
            }

            string[] patterns = tokens[index++].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            clauses.Add(new OpenSshMatchClause(criterion, negated, patterns));
            return true;
        }

        if (index < tokens.Count && !IsKnownCriterionKeyword(tokens[index]))
        {
            index++;
        }

        warnings.Add(new ImportWarning(sourceFile, lineNumber, $"Unsupported 'Match {rawToken}' directive skipped for safety."));
        return false;
    }

    public static bool MatchesCondition(
        OpenSshBlockCondition condition,
        string alias,
        string? resolvedHostName,
        string? resolvedUser)
    {
        if (condition.IsDisabled)
        {
            return false;
        }

        if (condition.ParentCondition is not null &&
            !MatchesCondition(condition.ParentCondition, alias, resolvedHostName, resolvedUser))
        {
            return false;
        }

        if (condition.IsUnconditional)
        {
            return true;
        }

        if (condition.HostPatterns is not null)
        {
            return MatchesPatternList(alias, condition.HostPatterns);
        }

        if (condition.MatchClauses is not null)
        {
            return MatchesClauses(condition.MatchClauses, alias, resolvedHostName, resolvedUser);
        }

        return false;
    }

    public static bool MatchesPatternList(string candidate, IReadOnlyList<string> patterns)
    {
        bool matchedPositive = false;
        for (int i = 0; i < patterns.Count; i++)
        {
            string pattern = patterns[i];
            if (string.IsNullOrEmpty(pattern))
            {
                continue;
            }

            if (pattern[0] == '!')
            {
                if (WildcardMatch(candidate, pattern[1..]))
                {
                    return false;
                }
            }
            else if (WildcardMatch(candidate, pattern))
            {
                matchedPositive = true;
            }
        }

        return matchedPositive;
    }

    public static bool WildcardMatch(string input, string pattern)
    {
        int i = 0;
        int p = 0;
        int starIndex = -1;
        int matchIndex = 0;

        while (i < input.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || pattern[p] == input[i]))
            {
                i++;
                p++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                starIndex = p++;
                matchIndex = i;
            }
            else if (starIndex >= 0)
            {
                p = starIndex + 1;
                i = ++matchIndex;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
        {
            p++;
        }

        return p == pattern.Length;
    }

    public static List<string> TokenizeArguments(string text)
    {
        var tokens = new List<string>();
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i]))
            {
                i++;
            }

            if (i >= text.Length)
            {
                break;
            }

            if (text[i] == '"')
            {
                i++;
                int start = i;
                while (i < text.Length && text[i] != '"')
                {
                    i++;
                }

                tokens.Add(text[start..i]);
                if (i < text.Length)
                {
                    i++;
                }
            }
            else
            {
                int start = i;
                while (i < text.Length && !char.IsWhiteSpace(text[i]))
                {
                    i++;
                }

                tokens.Add(text[start..i]);
            }
        }

        return tokens;
    }

    private static bool MatchesClauses(
        IReadOnlyList<OpenSshMatchClause> clauses,
        string alias,
        string? resolvedHostName,
        string? resolvedUser)
    {
        foreach (OpenSshMatchClause clause in clauses)
        {
            bool matched = clause.Criterion switch
            {
                "all" or "canonical" or "final" => true,
                "originalhost" => MatchesPatternList(alias, clause.Patterns),
                "host" => MatchesPatternList(resolvedHostName ?? alias, clause.Patterns),
                "user" => !string.IsNullOrEmpty(resolvedUser) && MatchesPatternList(resolvedUser, clause.Patterns),
                _ => false,
            };

            if (clause.IsNegated)
            {
                matched = !matched;
            }

            if (!matched)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsKnownCriterionKeyword(string token)
    {
        string normalized = token.TrimStart('!').ToLowerInvariant();
        return normalized is "all" or "canonical" or "final" or "host" or "originalhost" or "user" or "exec"
            or "localuser" or "localnetwork" or "tagged";
    }
}
