using System.Diagnostics;
using System.Text;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Buffer;
using OmniXterm.Terminal.Core.Parsing;
using OmniXterm.Terminal.Core.Search;
using Xunit;

namespace OmniXterm.UnitTests.Search;

public sealed class TerminalSearchTests
{
    [Fact]
    public void PlainSearch_HandlesCaseSensitivityWholeWordAndMaxMatches()
    {
        using var buffer = new TerminalScreenBuffer(columns: 40, rows: 4);
        WriteLine(buffer, "Error error ERROR error_code");
        WriteLine(buffer, "another error here");

        IReadOnlyList<SearchMatch> insensitive = buffer.Search("error", isRegex: false, caseSensitive: false);
        Assert.Equal(5, insensitive.Count);

        IReadOnlyList<SearchMatch> sensitive = buffer.Search("ERROR", isRegex: false, caseSensitive: true);
        Assert.Single(sensitive);
        Assert.Equal(new SearchMatch(0, 12, 5), sensitive[0]);

        IReadOnlyList<SearchMatch> wholeWord = buffer.Search(
            new TerminalSearchOptions("error", IsRegex: false, CaseSensitive: false, WholeWord: true));
        Assert.Equal(4, wholeWord.Count);

        IReadOnlyList<SearchMatch> capped = buffer.Search("error", isRegex: false, caseSensitive: false, maxMatches: 2);
        Assert.Equal(2, capped.Count);
    }

    [Fact]
    public void RegexSearch_FindsPatternsHandlesBackrefFallbackAndInvalidRegexGracefully()
    {
        using var buffer = new TerminalScreenBuffer(columns: 60, rows: 4);
        WriteLine(buffer, "host=10.0.1.42 status=503 repeat repeat");
        WriteLine(buffer, "host=192.168.1.1 status=200");

        IReadOnlyList<SearchMatch> ipMatches = buffer.Search(@"\b\d+\.\d+\.\d+\.\d+\b", isRegex: true, caseSensitive: false);
        Assert.Equal(2, ipMatches.Count);
        Assert.Equal(new SearchMatch(0, 5, 9), ipMatches[0]);
        Assert.Equal(new SearchMatch(1, 5, 11), ipMatches[1]);

        IReadOnlyList<SearchMatch> backref = buffer.Search(@"\b(\w+)\s+\1\b", isRegex: true, caseSensitive: false);
        Assert.Single(backref);
        Assert.Equal(new SearchMatch(0, 26, 13), backref[0]);

        IReadOnlyList<SearchMatch> invalid = buffer.Search("[unclosed(", isRegex: true, caseSensitive: false);
        Assert.Empty(invalid);

        IReadOnlyList<SearchMatch> zeroWidth = buffer.Search("^", isRegex: true, caseSensitive: false);
        Assert.Empty(zeroWidth);
    }

    [Fact]
    public void RegexSearch_RespectsMatchTimeoutAgainstCatastrophicBacktracking()
    {
        var engine = new TerminalSearchEngine(TimeSpan.FromMilliseconds(15));
        using var buffer = new TerminalScreenBuffer(columns: 80, rows: 2, searchEngine: engine);
        WriteLine(buffer, new string('a', 45) + "!");

        var sw = Stopwatch.StartNew();
        IReadOnlyList<SearchMatch> matches = buffer.Search(@"(a+)+b\1", isRegex: true, caseSensitive: true);
        sw.Stop();

        Assert.Empty(matches);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Regex search took {sw.Elapsed.TotalMilliseconds:F0}ms.");
    }

    [Fact]
    public void Search_MapsWideCharAndSurrogatePairColumnsAccurately()
    {
        using var buffer = new TerminalScreenBuffer(columns: 30, rows: 2);
        buffer.PutRune('中', 2);
        buffer.PutRune('文', 2);
        buffer.PutRune(0x1F680, 2);
        buffer.PutAsciiRun("target"u8);

        IReadOnlyList<SearchMatch> matches = buffer.Search("target", isRegex: false, caseSensitive: true);
        Assert.Single(matches);
        Assert.Equal(new SearchMatch(0, 6, 6), matches[0]);

        IReadOnlyList<SearchMatch> wideMatches = buffer.Search("中文", isRegex: false, caseSensitive: true);
        Assert.Single(wideMatches);
        Assert.Equal(new SearchMatch(0, 0, 4), wideMatches[0]);
    }

    [Fact]
    public void IncrementalSearchSession_RefinesNavigatesAndRefreshes()
    {
        using var buffer = new TerminalScreenBuffer(columns: 40, rows: 4);
        WriteLine(buffer, "warn alpha");
        WriteLine(buffer, "warn beta");
        WriteLine(buffer, "warn alpha again");

        var session = new IncrementalSearchSession(buffer);
        IReadOnlyList<SearchMatch> first = session.UpdateQuery(new TerminalSearchOptions("warn"));
        Assert.Equal(3, first.Count);
        Assert.Equal(0, session.CurrentIndex);

        Assert.Equal(new SearchMatch(1, 0, 4), session.NextMatch());
        Assert.Equal(new SearchMatch(2, 0, 4), session.NextMatch());
        Assert.Equal(new SearchMatch(0, 0, 4), session.NextMatch());
        Assert.Equal(new SearchMatch(2, 0, 4), session.PreviousMatch());

        IReadOnlyList<SearchMatch> refined = session.UpdateQuery(new TerminalSearchOptions("warn alpha"));
        Assert.Equal(2, refined.Count);
        Assert.Equal(0, refined[0].AbsoluteLine);
        Assert.Equal(2, refined[1].AbsoluteLine);

        WriteLine(buffer, "warn alpha third");
        IReadOnlyList<SearchMatch> refreshed = session.Refresh();
        Assert.Equal(3, refreshed.Count);
    }

    private static void WriteLine(TerminalScreenBuffer buffer, string line)
    {
        buffer.PutAsciiRun(Encoding.ASCII.GetBytes(line));
        buffer.ExecuteControl(VtControlBytes.Cr);
        buffer.ExecuteControl(VtControlBytes.Lf);
    }
}
