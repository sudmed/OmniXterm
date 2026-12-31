using System.Text.RegularExpressions;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Terminal.Core.Search;

public sealed class TerminalSearchEngine
{
    public static readonly TimeSpan DefaultRegexTimeout = TimeSpan.FromMilliseconds(50);

    private readonly TimeSpan _regexTimeout;

    public TerminalSearchEngine(TimeSpan? regexTimeout = null)
    {
        TimeSpan timeout = regexTimeout ?? DefaultRegexTimeout;
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(regexTimeout), "Regex timeout must be positive.");
        }

        _regexTimeout = timeout;
    }

    public IReadOnlyList<SearchMatch> Search(IScreenBuffer buffer, TerminalSearchOptions options)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(options);
        return SearchLineRange(buffer, options, 0, buffer.TotalLines);
    }

    public IReadOnlyList<SearchMatch> SearchLineRange(
        IScreenBuffer buffer,
        TerminalSearchOptions options,
        long startLine,
        long endLineExclusive)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(options);

        if (string.IsNullOrEmpty(options.Query) || options.MaxMatches <= 0)
        {
            return [];
        }

        long clampedStart = Math.Max(0, startLine);
        long clampedEnd = Math.Min(buffer.TotalLines, endLineExclusive);
        if (clampedStart >= clampedEnd)
        {
            return [];
        }

        Regex? compiledRegex = null;
        if (options.IsRegex && !TryCreateSafeRegex(options.Query, options.CaseSensitive, _regexTimeout, out compiledRegex))
        {
            return [];
        }

        var results = new List<SearchMatch>();
        var mapper = new TerminalLineTextMapper();

        for (long line = clampedStart; line < clampedEnd && results.Count < options.MaxMatches; line++)
        {
            mapper.Populate(buffer.GetLineSpan(line));
            if (mapper.Length == 0)
            {
                continue;
            }

            if (!ScanLine(line, mapper, options, compiledRegex, results))
            {
                break;
            }
        }

        return results;
    }

    internal IReadOnlyList<SearchMatch> SearchCandidateLines(
        IScreenBuffer buffer,
        TerminalSearchOptions options,
        IReadOnlyList<long> candidateLines)
    {
        if (string.IsNullOrEmpty(options.Query) || options.MaxMatches <= 0 || candidateLines.Count == 0)
        {
            return [];
        }

        Regex? compiledRegex = null;
        if (options.IsRegex && !TryCreateSafeRegex(options.Query, options.CaseSensitive, _regexTimeout, out compiledRegex))
        {
            return [];
        }

        var results = new List<SearchMatch>();
        var mapper = new TerminalLineTextMapper();
        long totalLines = buffer.TotalLines;

        for (int i = 0; i < candidateLines.Count && results.Count < options.MaxMatches; i++)
        {
            long line = candidateLines[i];
            if (line < 0 || line >= totalLines)
            {
                continue;
            }

            mapper.Populate(buffer.GetLineSpan(line));
            if (mapper.Length == 0)
            {
                continue;
            }

            if (!ScanLine(line, mapper, options, compiledRegex, results))
            {
                break;
            }
        }

        return results;
    }

    internal static bool TryCreateSafeRegex(
        string pattern,
        bool caseSensitive,
        TimeSpan timeout,
        out Regex? regex)
    {
        RegexOptions baseOptions = RegexOptions.CultureInvariant;
        if (!caseSensitive)
        {
            baseOptions |= RegexOptions.IgnoreCase;
        }

        try
        {
            regex = new Regex(pattern, baseOptions | RegexOptions.NonBacktracking, timeout);
            return true;
        }
        catch (NotSupportedException)
        {
            return TryCreateFallbackRegex(pattern, baseOptions, timeout, out regex);
        }
        catch (ArgumentException)
        {
            regex = null;
            return false;
        }
    }

    private static bool TryCreateFallbackRegex(
        string pattern,
        RegexOptions baseOptions,
        TimeSpan timeout,
        out Regex? regex)
    {
        try
        {
            regex = new Regex(pattern, baseOptions | RegexOptions.Compiled, timeout);
            return true;
        }
        catch (ArgumentException)
        {
            regex = null;
            return false;
        }
    }

    private static bool ScanLine(
        long absoluteLine,
        TerminalLineTextMapper mapper,
        TerminalSearchOptions options,
        Regex? compiledRegex,
        List<SearchMatch> results)
    {
        if (compiledRegex is not null)
        {
            return ScanLineRegex(absoluteLine, mapper, options, compiledRegex, results);
        }

        ScanLinePlain(absoluteLine, mapper, options, results);
        return true;
    }

    private static void ScanLinePlain(
        long absoluteLine,
        TerminalLineTextMapper mapper,
        TerminalSearchOptions options,
        List<SearchMatch> results)
    {
        ReadOnlySpan<char> text = mapper.Text;
        ReadOnlySpan<char> query = options.Query.AsSpan();
        StringComparison comparison = options.CaseSensitive
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;

        int searchOffset = 0;
        while (searchOffset <= text.Length - query.Length && results.Count < options.MaxMatches)
        {
            int found = text[searchOffset..].IndexOf(query, comparison);
            if (found < 0)
            {
                break;
            }

            int matchStart = searchOffset + found;
            if (!options.WholeWord || IsWholeWordMatch(text, matchStart, query.Length))
            {
                (int startCol, int colLen) = mapper.MapMatchToColumns(matchStart, query.Length);
                if (colLen > 0)
                {
                    results.Add(new SearchMatch(absoluteLine, startCol, colLen));
                }
            }

            searchOffset = matchStart + Math.Max(1, query.Length);
        }
    }

    private static bool ScanLineRegex(
        long absoluteLine,
        TerminalLineTextMapper mapper,
        TerminalSearchOptions options,
        Regex regex,
        List<SearchMatch> results)
    {
        ReadOnlySpan<char> text = mapper.Text;
        try
        {
            foreach (ValueMatch match in regex.EnumerateMatches(text))
            {
                if (results.Count >= options.MaxMatches)
                {
                    break;
                }

                if (match.Length <= 0)
                {
                    continue;
                }

                if (options.WholeWord && !IsWholeWordMatch(text, match.Index, match.Length))
                {
                    continue;
                }

                (int startCol, int colLen) = mapper.MapMatchToColumns(match.Index, match.Length);
                if (colLen > 0)
                {
                    results.Add(new SearchMatch(absoluteLine, startCol, colLen));
                }
            }

            return true;
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static bool IsWholeWordMatch(ReadOnlySpan<char> text, int start, int length)
    {
        bool leftOk = start == 0 || !IsWordChar(text[start - 1]);
        int end = start + length;
        bool rightOk = end >= text.Length || !IsWordChar(text[end]);
        return leftOk && rightOk;
    }

    private static bool IsWordChar(char ch) => char.IsLetterOrDigit(ch) || ch == '_';
}
