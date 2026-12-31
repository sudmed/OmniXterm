using System.Diagnostics;
using System.Text;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Buffer;
using OmniXterm.Terminal.Core.Parsing;
using OmniXterm.Terminal.Core.Search;
using Xunit;

namespace OmniXterm.UnitTests.Search;

public sealed class TerminalSearchQaTests
{
    [Fact]
    public void PlainAndRegexSearch_SpanDiskSpilledHotAndViewportWithExactCoordinates()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"omnixterm-qa-search-{Guid.NewGuid():N}");

        try
        {
            using var buffer = CreateTieredSearchBuffer(tempDir);
            Assert.True(buffer.SpilledBlockCount >= 4);

            IReadOnlyList<SearchMatch> insensitive = buffer.Search("needle", isRegex: false, caseSensitive: false);
            Assert.Equal(4, insensitive.Count);
            Assert.Equal(new SearchMatch(10, 12, 6), insensitive[0]);
            Assert.Equal(new SearchMatch(10, 27, 6), insensitive[1]);
            Assert.Equal(new SearchMatch(185, 11, 6), insensitive[2]);
            Assert.Equal(new SearchMatch(217, 9, 6), insensitive[3]);

            IReadOnlyList<SearchMatch> sensitive = buffer.Search("NEEDLE", isRegex: false, caseSensitive: true);
            Assert.Equal(2, sensitive.Count);
            Assert.Equal(new SearchMatch(10, 12, 6), sensitive[0]);
            Assert.Equal(new SearchMatch(185, 11, 6), sensitive[1]);

            IReadOnlyList<SearchMatch> regexMatches = buffer.Search(@"NEEDLE-\d{3}", isRegex: true, caseSensitive: true);
            Assert.Equal(2, regexMatches.Count);
            Assert.Equal(new SearchMatch(10, 12, 10), regexMatches[0]);
            Assert.Equal(new SearchMatch(185, 11, 10), regexMatches[1]);

            IReadOnlyList<SearchMatch> regexInsensitive = buffer.Search(@"needle-\d{3}", isRegex: true, caseSensitive: false);
            Assert.Equal(4, regexInsensitive.Count);
            Assert.Equal(new SearchMatch(217, 9, 10), regexInsensitive[3]);
        }
        finally
        {
            DeleteDirectorySafe(tempDir);
        }
    }

    [Fact]
    public void IncrementalSearchSession_AcrossDiskSpill_RefinesBroadensNavigatesAndRefreshes()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"omnixterm-qa-inc-{Guid.NewGuid():N}");

        try
        {
            var options = new ScrollbackOptions(HotRingCapacityLines: 40, MaxTotalLines: 2_000, SpillBlockLines: 20);
            using var buffer = new TerminalScreenBuffer(48, 4, options, tempDir);
            var parser = new VtTerminalParser(buffer);
            FeedTaggedLines(parser, 120, i => i is 5 or 60 or 115 ? $"ERR_CODE_{i:D3}" : $"ok_{i:D3}");

            Assert.True(buffer.SpilledBlockCount > 0);
            var session = new IncrementalSearchSession(buffer);

            IReadOnlyList<SearchMatch> broad = session.UpdateQuery(new TerminalSearchOptions("ERR_CODE", IsRegex: false));
            Assert.Equal(3, broad.Count);
            Assert.Equal(new SearchMatch(60, 0, 8), session.NextMatch());
            Assert.Equal(new SearchMatch(115, 0, 8), session.NextMatch());
            Assert.Equal(new SearchMatch(5, 0, 8), session.NextMatch());
            Assert.Equal(new SearchMatch(115, 0, 8), session.PreviousMatch());

            Assert.Single(session.UpdateQuery(new TerminalSearchOptions("ERR_CODE_005")));
            Assert.Empty(session.UpdateQuery(new TerminalSearchOptions(string.Empty)));
            Assert.Null(session.NextMatch());
            Assert.Null(session.PreviousMatch());

            session.UpdateQuery(new TerminalSearchOptions(@"ERR_CODE_\d{3}", IsRegex: true));
            FeedTaggedLines(parser, 50, i => i == 45 ? "ERR_CODE_999" : $"more_{i}");

            IReadOnlyList<SearchMatch> refreshed = session.Refresh();
            Assert.Equal(4, refreshed.Count);
            Assert.Equal(165, refreshed[3].AbsoluteLine);
        }
        finally
        {
            DeleteDirectorySafe(tempDir);
        }
    }

    private static TerminalScreenBuffer CreateTieredSearchBuffer(string tempDir)
    {
        var options = new ScrollbackOptions(HotRingCapacityLines: 64, MaxTotalLines: 5_000, SpillBlockLines: 32);
        var buffer = new TerminalScreenBuffer(64, 6, options, tempDir);
        var parser = new VtTerminalParser(buffer);
        FeedTaggedLines(parser, 220, i => i switch
        {
            10 => "中文 prefix NEEDLE-010 and needle-010",
            185 => "hot memory NEEDLE-185",
            217 => "viewport needle-217",
            _ => $"filler-line-{i:D4}",
        });
        return buffer;
    }

    private static void FeedTaggedLines(ITerminalParser parser, int count, Func<int, string> selector)
    {
        for (int i = 0; i < count; i++)
        {
            parser.Feed(Encoding.UTF8.GetBytes(selector(i) + "\r\n"));
        }
    }

    [Theory]
    [InlineData("[unclosed(")]
    [InlineData("(?P<bad")]
    [InlineData("*invalid")]
    [InlineData("\\")]
    public void InvalidRegexPatterns_ReturnEmptyWithoutThrowing(string invalidPattern)
    {
        using var buffer = new TerminalScreenBuffer(columns: 40, rows: 3);
        var parser = new VtTerminalParser(buffer);
        parser.Feed("sample error log line\r\n"u8);

        IReadOnlyList<SearchMatch> matches = buffer.Search(invalidPattern, isRegex: true, caseSensitive: false);
        Assert.Empty(matches);
    }

    [Theory]
    [InlineData(@"(a+)+b\1")]
    [InlineData(@"([a-z]+)*\1!")]
    [InlineData(@"(a|aa)+b")]
    public void CatastrophicReDoSPatterns_AbortWithinTimeoutBudget(string evilPattern)
    {
        var engine = new TerminalSearchEngine(TimeSpan.FromMilliseconds(20));
        using var buffer = new TerminalScreenBuffer(columns: 80, rows: 2, searchEngine: engine);
        var parser = new VtTerminalParser(buffer);
        parser.Feed(Encoding.ASCII.GetBytes(new string('a', 50) + "X\r\n"));

        var sw = Stopwatch.StartNew();
        IReadOnlyList<SearchMatch> matches = buffer.Search(evilPattern, isRegex: true, caseSensitive: true);
        sw.Stop();

        Assert.Empty(matches);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"ReDoS pattern '{evilPattern}' took {sw.Elapsed.TotalMilliseconds:F0} ms.");
    }

    [Fact]
    public void IncrementalSearchSession_ClearQueryThenPlainQuery_ReturnsAllMatches()
    {
        using var buffer = new TerminalScreenBuffer(columns: 40, rows: 6);
        var parser = new VtTerminalParser(buffer);
        FeedTaggedLines(parser, 5, i => i switch
        {
            0 => "ERROR alpha",
            1 => "INFO beta",
            2 => "ERROR gamma",
            3 => "WARN delta",
            _ => "ERROR epsilon",
        });

        var session = new IncrementalSearchSession(buffer);
        Assert.Equal(3, session.UpdateQuery(new TerminalSearchOptions("ERROR")).Count);

        Assert.Empty(session.UpdateQuery(new TerminalSearchOptions(string.Empty)));
        Assert.Null(session.NextMatch());

        IReadOnlyList<SearchMatch> restored = session.UpdateQuery(new TerminalSearchOptions("ERROR"));
        Assert.Equal(3, restored.Count);
        Assert.Equal(new SearchMatch(0, 0, 5), restored[0]);
        Assert.Equal(new SearchMatch(2, 0, 5), restored[1]);
        Assert.Equal(new SearchMatch(4, 0, 5), restored[2]);
        Assert.Equal(new SearchMatch(2, 0, 5), session.NextMatch());

        Assert.Empty(session.UpdateQuery(new TerminalSearchOptions(string.Empty)));
        IReadOnlyList<SearchMatch> otherPlain = session.UpdateQuery(new TerminalSearchOptions("WARN"));
        Assert.Single(otherPlain);
        Assert.Equal(new SearchMatch(3, 0, 4), otherPlain[0]);
    }

    [Fact]
    public void CatastrophicReDoS_AcrossThousandsOfLines_AbortsPromptlyInsteadOfLoopingEveryLine()
    {
        var engine = new TerminalSearchEngine(TimeSpan.FromMilliseconds(25));
        var scrollback = new ScrollbackOptions(
            HotRingCapacityLines: 4_096,
            MaxTotalLines: 10_000,
            SpillBlockLines: 256,
            EnableDiskSpill: false);

        using var buffer = new TerminalScreenBuffer(columns: 80, rows: 24, scrollback, searchEngine: engine);
        var parser = new VtTerminalParser(buffer);
        byte[] evilLine = Encoding.ASCII.GetBytes(new string('a', 45) + "X\r\n");
        for (int i = 0; i < 3_000; i++)
        {
            parser.Feed(evilLine);
        }

        var sw = Stopwatch.StartNew();
        IReadOnlyList<SearchMatch> matches = buffer.Search(@"(a+)+b\1", isRegex: true, caseSensitive: true);
        sw.Stop();

        Assert.Empty(matches);
        Assert.True(
            sw.Elapsed < TimeSpan.FromSeconds(1.5),
            $"Multi-line ReDoS search took {sw.Elapsed.TotalMilliseconds:F0} ms; expected early abort after timeout.");
    }

    [Fact]
    public void Search_InAltScreen_IsolatesFromPrimaryScrollbackAndRespectsMaxMatches()
    {
        using var buffer = new TerminalScreenBuffer(columns: 32, rows: 3);
        var parser = new VtTerminalParser(buffer);

        for (int i = 0; i < 10; i++)
        {
            parser.Feed(Encoding.ASCII.GetBytes($"TOKEN primary-{i}\r\n"));
        }

        IReadOnlyList<SearchMatch> capped = buffer.Search("TOKEN", isRegex: false, caseSensitive: true, maxMatches: 3);
        Assert.Equal(3, capped.Count);

        parser.Feed("\x1b[?1049h\x1b[1;1HTOKEN alt-only"u8);
        IReadOnlyList<SearchMatch> altMatches = buffer.Search("TOKEN", isRegex: false, caseSensitive: true);
        Assert.Single(altMatches);
        Assert.Equal(new SearchMatch(0, 0, 5), altMatches[0]);

        parser.Feed("\x1b[?1049l"u8);
        IReadOnlyList<SearchMatch> primaryAgain = buffer.Search("TOKEN", isRegex: false, caseSensitive: true);
        Assert.Equal(10, primaryAgain.Count);
    }

    private static void DeleteDirectorySafe(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
