using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Terminal.Core.Search;

public sealed class IncrementalSearchSession
{
    private readonly IScreenBuffer _buffer;
    private readonly TerminalSearchEngine _engine;

    private TerminalSearchOptions? _currentOptions;
    private IReadOnlyList<SearchMatch> _matches = [];
    private int _currentIndex = -1;
    private long _lastBufferVersion = -1;
    private long _lastTotalLines = -1;
    private bool _hitMaxMatches;

    public IncrementalSearchSession(IScreenBuffer buffer, TerminalSearchEngine? engine = null)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        _buffer = buffer;
        _engine = engine ?? new TerminalSearchEngine();
    }

    public TerminalSearchOptions? CurrentOptions => _currentOptions;

    public IReadOnlyList<SearchMatch> Matches => _matches;

    public int CurrentIndex => _currentIndex;

    public SearchMatch? CurrentMatch =>
        _currentIndex >= 0 && _currentIndex < _matches.Count ? _matches[_currentIndex] : null;

    public IReadOnlyList<SearchMatch> UpdateQuery(TerminalSearchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (string.IsNullOrEmpty(options.Query) || options.MaxMatches <= 0)
        {
            ResetMatches();
            return _matches;
        }

        if (CanRefineIncrementally(options))
        {
            List<long> candidateLines = ExtractDistinctLines(_matches);
            _matches = _engine.SearchCandidateLines(_buffer, options, candidateLines);
        }
        else
        {
            _matches = _engine.Search(_buffer, options);
        }

        _currentOptions = options;
        _lastBufferVersion = _buffer.Version;
        _lastTotalLines = _buffer.TotalLines;
        _hitMaxMatches = _matches.Count >= options.MaxMatches;
        _currentIndex = _matches.Count > 0 ? 0 : -1;
        return _matches;
    }

    public IReadOnlyList<SearchMatch> Refresh()
    {
        if (_currentOptions is null)
        {
            return _matches;
        }

        if (_buffer.Version == _lastBufferVersion && _buffer.TotalLines == _lastTotalLines)
        {
            return _matches;
        }

        SearchMatch? previousCurrent = CurrentMatch;
        _matches = _engine.Search(_buffer, _currentOptions);
        _lastBufferVersion = _buffer.Version;
        _lastTotalLines = _buffer.TotalLines;
        _hitMaxMatches = _matches.Count >= _currentOptions.MaxMatches;

        if (_matches.Count == 0)
        {
            _currentIndex = -1;
        }
        else if (previousCurrent is not null)
        {
            _currentIndex = FindNearestIndex(previousCurrent.AbsoluteLine, previousCurrent.StartColumn);
        }
        else
        {
            _currentIndex = 0;
        }

        return _matches;
    }

    public SearchMatch? NextMatch()
    {
        if (_matches.Count == 0)
        {
            _currentIndex = -1;
            return null;
        }

        _currentIndex = (_currentIndex + 1) % _matches.Count;
        return _matches[_currentIndex];
    }

    public SearchMatch? PreviousMatch()
    {
        if (_matches.Count == 0)
        {
            _currentIndex = -1;
            return null;
        }

        _currentIndex = _currentIndex <= 0 ? _matches.Count - 1 : _currentIndex - 1;
        return _matches[_currentIndex];
    }

    public SearchMatch? SelectNearest(long fromAbsoluteLine, int fromColumn = 0)
    {
        if (_matches.Count == 0)
        {
            _currentIndex = -1;
            return null;
        }

        _currentIndex = FindNearestIndex(fromAbsoluteLine, fromColumn);
        return _matches[_currentIndex];
    }

    private bool CanRefineIncrementally(TerminalSearchOptions next)
    {
        if (_currentOptions is null ||
            _hitMaxMatches ||
            string.IsNullOrEmpty(_currentOptions.Query) ||
            _currentOptions.MaxMatches <= 0)
        {
            return false;
        }

        if (_buffer.Version != _lastBufferVersion || _buffer.TotalLines != _lastTotalLines)
        {
            return false;
        }

        if (_currentOptions.IsRegex || next.IsRegex || _currentOptions.WholeWord || next.WholeWord)
        {
            return false;
        }

        if (_currentOptions.CaseSensitive != next.CaseSensitive)
        {
            return false;
        }

        StringComparison comparison = next.CaseSensitive
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;

        return next.Query.Contains(_currentOptions.Query, comparison);
    }

    private static List<long> ExtractDistinctLines(IReadOnlyList<SearchMatch> matches)
    {
        var lines = new List<long>();
        long last = -1;
        for (int i = 0; i < matches.Count; i++)
        {
            long line = matches[i].AbsoluteLine;
            if (line != last)
            {
                lines.Add(line);
                last = line;
            }
        }

        return lines;
    }

    private int FindNearestIndex(long targetLine, int targetColumn)
    {
        int low = 0;
        int high = _matches.Count - 1;
        int best = 0;

        while (low <= high)
        {
            int mid = low + ((high - low) / 2);
            SearchMatch candidate = _matches[mid];
            int cmp = candidate.AbsoluteLine.CompareTo(targetLine);
            if (cmp == 0)
            {
                cmp = candidate.StartColumn.CompareTo(targetColumn);
            }

            if (cmp < 0)
            {
                low = mid + 1;
            }
            else
            {
                best = mid;
                high = mid - 1;
            }
        }

        return best;
    }

    private void ResetMatches()
    {
        _currentOptions = null;
        _matches = [];
        _currentIndex = -1;
        _lastBufferVersion = _buffer.Version;
        _lastTotalLines = _buffer.TotalLines;
        _hitMaxMatches = false;
    }
}
