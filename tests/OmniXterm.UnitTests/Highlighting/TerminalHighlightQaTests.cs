using System.Diagnostics;
using System.Text;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Buffer;
using OmniXterm.Terminal.Core.Highlighting;
using OmniXterm.Terminal.Core.Parsing;
using Xunit;

namespace OmniXterm.UnitTests.Highlighting;

public sealed class TerminalHighlightQaTests
{
    [Fact]
    public void BuiltInProfiles_ExposeRulesAndMatchSyslogIpv4Ipv6UuidAndLogLevels()
    {
        var engine = new RegexTerminalHighlightEngine();

        Assert.Empty(engine.GetBuiltInRules(HighlightProfile.None));
        Assert.NotEmpty(engine.GetBuiltInRules(HighlightProfile.LinuxSyslog));
        Assert.NotEmpty(engine.GetBuiltInRules(HighlightProfile.NetworkAddresses));
        Assert.NotEmpty(engine.GetBuiltInRules(HighlightProfile.Uuids));
        Assert.NotEmpty(engine.GetBuiltInRules(HighlightProfile.HttpStatus));
        Assert.NotEmpty(engine.GetBuiltInRules(HighlightProfile.LogLevels));
        Assert.NotEmpty(engine.GetBuiltInRules(HighlightProfile.CiscoCli));

        engine.SetRules(engine.GetBuiltInRules(HighlightProfile.AllBuiltIn));
        string line =
            "Jan 15 08:22:10 systemd[1]: WARN peer=192.168.10.5 ipv6=2001:db8:85a3::8a2e:370:7334 " +
            "id=A1B2C3D4-E5F6-4789-ABCD-EF1234567890 ERROR INFO";

        Span<TerminalHighlightSpan> spans = stackalloc TerminalHighlightSpan[32];
        int count = engine.MatchSpans(line, spans);

        Assert.True(count >= 6, $"Expected >= 6 spans, got {count}.");
        AssertContainsMatch(line, spans[..count], "systemd[1]:");
        AssertContainsMatch(line, spans[..count], "WARN");
        AssertContainsMatch(line, spans[..count], "192.168.10.5");
        AssertContainsMatch(line, spans[..count], "2001:db8:85a3::8a2e:370:7334");
        AssertContainsMatch(line, spans[..count], "A1B2C3D4-E5F6-4789-ABCD-EF1234567890");
        AssertContainsMatch(line, spans[..count], "ERROR");
        AssertContainsMatch(line, spans[..count], "INFO");
    }

    [Fact]
    public void NetworkAddressesProfile_MatchesIpv4CidrAndCompressedIpv6WithoutMatchingTime()
    {
        var engine = new RegexTerminalHighlightEngine(HighlightProfile.NetworkAddresses);
        string line = "at 08:22:10 src=192.168.10.5 net=10.0.0.0/8 v6=2001:db8:85a3::8a2e:370:7334 link=fe80::1";

        Span<TerminalHighlightSpan> spans = stackalloc TerminalHighlightSpan[16];
        int count = engine.MatchSpans(line, spans);

        AssertContainsMatch(line, spans[..count], "192.168.10.5");
        AssertContainsMatch(line, spans[..count], "10.0.0.0/8");
        AssertContainsMatch(line, spans[..count], "2001:db8:85a3::8a2e:370:7334");
        AssertContainsMatch(line, spans[..count], "fe80::1");

        for (int i = 0; i < count; i++)
        {
            string matched = line.Substring(spans[i].StartColumn, spans[i].Length);
            Assert.NotEqual("08:22:10", matched);
        }
    }

    [Fact]
    public void CustomRules_ResolvePartialOverlapsCaseSensitivityAndBoundsSafely()
    {
        uint lowFg = new TerminalColor(100, 100, 100).ToRgba();
        uint highFg = new TerminalColor(255, 50, 50).ToRgba();
        uint highBg = new TerminalColor(20, 20, 20).ToRgba();

        var engine = new RegexTerminalHighlightEngine();
        engine.SetRules([
            new HighlightRule("Low", "ALPHA_BETA", lowFg, null, CellAttributes.Italic, Priority: 5, CaseSensitive: true),
            new HighlightRule("High", "BETA_GAMMA", highFg, highBg, CellAttributes.Bold, Priority: 20, CaseSensitive: true),
            new HighlightRule("CaseMiss", "alpha_beta", highFg, null, CellAttributes.Underline, Priority: 30, CaseSensitive: true),
        ]);

        string line = "ALPHA_BETA_GAMMA";
        var cells = MakeCells(line);
        engine.ApplyHighlights(line, cells);

        // Non-overlapping prefix gets Low rule only
        Assert.Equal('A', cells[0].Rune);
        Assert.Equal(lowFg, cells[0].ForegroundRgba);
        Assert.True(cells[0].Attributes.HasFlag(CellAttributes.Italic));
        Assert.False(cells[0].Attributes.HasFlag(CellAttributes.Bold));
        Assert.False(cells[0].Attributes.HasFlag(CellAttributes.Underline));

        // Overlapping "BETA" (indices 6..9) gets High foreground/background + merged attributes
        Assert.Equal('B', cells[6].Rune);
        Assert.Equal(highFg, cells[6].ForegroundRgba);
        Assert.Equal(highBg, cells[6].BackgroundRgba);
        Assert.True(cells[6].Attributes.HasFlag(CellAttributes.Bold));
        Assert.True(cells[6].Attributes.HasFlag(CellAttributes.Italic));

        // Non-overlapping suffix "_GAMMA" gets High rule only
        Assert.Equal('G', cells[11].Rune);
        Assert.Equal(highFg, cells[11].ForegroundRgba);
        Assert.True(cells[11].Attributes.HasFlag(CellAttributes.Bold));
        Assert.False(cells[11].Attributes.HasFlag(CellAttributes.Italic));

        // Destination smaller than matches must truncate without throwing
        Span<TerminalHighlightSpan> tiny = stackalloc TerminalHighlightSpan[1];
        Assert.Equal(1, engine.MatchSpans(line, tiny));

        // Target cell span shorter than lineText must not throw
        var shortCells = MakeCells("ALPHA");
        engine.ApplyHighlights(line, shortCells);
        Assert.Equal(lowFg, shortCells[0].ForegroundRgba);
    }

    [Fact]
    public void InvalidAndCatastrophicCustomRules_DoNotThrowOrBlockValidRules()
    {
        uint okFg = new TerminalColor(0, 200, 100).ToRgba();
        var engine = new RegexTerminalHighlightEngine(matchTimeout: TimeSpan.FromMilliseconds(20));
        engine.SetRules([
            new HighlightRule("BadSyntax", "(?<unclosed", okFg, null, CellAttributes.None, Priority: 1),
            new HighlightRule("ReDoS1", @"(a+)+b\1", okFg, null, CellAttributes.None, Priority: 5),
            new HighlightRule("ReDoS2", @"([a-z]+)*\1!", okFg, null, CellAttributes.None, Priority: 6),
            new HighlightRule("Valid", "RECOVERED", okFg, null, CellAttributes.Bold, Priority: 10),
        ]);

        string input = new string('a', 50) + "X RECOVERED";
        var cells = MakeCells(input);

        var sw = Stopwatch.StartNew();
        engine.ApplyHighlights(input, cells);
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Highlighting took {sw.Elapsed.TotalMilliseconds:F0} ms.");
        int idx = input.IndexOf("RECOVERED", StringComparison.Ordinal);
        Assert.Equal(okFg, cells[idx].ForegroundRgba);
        Assert.True(cells[idx].Attributes.HasFlag(CellAttributes.Bold));
    }

    [Fact]
    public async Task HighlightEngine_NeverBlocksParserFeedOrMutatesUnderlyingScreenBuffer()
    {
        using var buffer = new TerminalScreenBuffer(columns: 80, rows: 10);
        var parser = new VtTerminalParser(buffer);
        var engine = new RegexTerminalHighlightEngine(HighlightProfile.AllBuiltIn, TimeSpan.FromMilliseconds(20));
        var combined = new List<HighlightRule>(engine.Rules)
        {
            new("SlowEvil", @"(a+)+b\1", new TerminalColor(255, 0, 0).ToRgba(), null, CellAttributes.Bold, Priority: 99),
        };
        engine.SetRules(combined);

        string adversarial = new string('a', 50) + "X ERROR 10.0.0.1";
        Task highlightTask = Task.Run(() =>
        {
            Span<TerminalHighlightSpan> spans = stackalloc TerminalHighlightSpan[16];
            for (int i = 0; i < 5; i++)
            {
                engine.MatchSpans(adversarial, spans);
            }
        });

        byte[] burst = Encoding.ASCII.GetBytes("2026-01-15T12:00:00Z ERROR 10.0.0.1 ok\r\n");
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 1_000; i++)
        {
            parser.Feed(burst);
        }

        sw.Stop();
        await highlightTask;

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Parser feed took {sw.Elapsed.TotalMilliseconds:F0} ms.");

        // Highlighting a copied cell row must leave underlying buffer cells completely untouched
        long targetLine = buffer.ScrollbackLines;
        var copy = new TerminalCell[buffer.Columns];
        buffer.CopyLine(targetLine, copy);
        string text = ExtractAscii(copy);
        engine.ApplyHighlights(text, copy);

        ReadOnlySpan<TerminalCell> original = buffer.GetLineSpan(targetLine);
        int errIdx = text.IndexOf("ERROR", StringComparison.Ordinal);
        Assert.True(errIdx >= 0);
        Assert.NotEqual(0u, copy[errIdx].ForegroundRgba);
        Assert.Equal(0u, original[errIdx].ForegroundRgba);
        Assert.Equal(CellAttributes.None, original[errIdx].Attributes);
    }

    [Fact]
    public void MatchSpans_WithTinyDestinationBuffer_PreservesHighestPrioritySpans()
    {
        uint lowFg = new TerminalColor(120, 120, 120).ToRgba();
        uint midFg = new TerminalColor(220, 180, 0).ToRgba();
        uint highFg = new TerminalColor(255, 40, 40).ToRgba();

        var engine = new RegexTerminalHighlightEngine();
        engine.SetRules([
            new HighlightRule("LowInfo", "INFO", lowFg, null, CellAttributes.None, Priority: 10),
            new HighlightRule("MidIp", @"\b\d+\.\d+\.\d+\.\d+\b", midFg, null, CellAttributes.None, Priority: 20),
            new HighlightRule("MidWarn", "WARN", midFg, null, CellAttributes.Italic, Priority: 30),
            new HighlightRule("HighError", "CRITICAL_ERROR", highFg, null, CellAttributes.Bold, Priority: 100),
        ]);

        string line = "INFO 192.168.1.10 WARN CRITICAL_ERROR tail";

        Span<TerminalHighlightSpan> one = stackalloc TerminalHighlightSpan[1];
        Assert.Equal(1, engine.MatchSpans(line, one));
        Assert.Equal(100, one[0].Priority);
        Assert.Equal("CRITICAL_ERROR", line.Substring(one[0].StartColumn, one[0].Length));

        Span<TerminalHighlightSpan> two = stackalloc TerminalHighlightSpan[2];
        Assert.Equal(2, engine.MatchSpans(line, two));
        int[] priorities = [two[0].Priority, two[1].Priority];
        Assert.Contains(100, priorities);
        Assert.Contains(30, priorities);

        var builtIn = new RegexTerminalHighlightEngine(HighlightProfile.AllBuiltIn);
        string syslog = "Jan 15 08:22:10 sshd[1]: INFO 10.0.0.1 10.0.0.2 10.0.0.3 ERROR";
        Span<TerminalHighlightSpan> all = stackalloc TerminalHighlightSpan[32];
        int fullCount = builtIn.MatchSpans(syslog, all);
        Assert.True(fullCount >= 5);

        int maxPriority = int.MinValue;
        for (int i = 0; i < fullCount; i++)
        {
            if (all[i].Priority > maxPriority)
            {
                maxPriority = all[i].Priority;
            }
        }

        Span<TerminalHighlightSpan> topOne = stackalloc TerminalHighlightSpan[1];
        Assert.Equal(1, builtIn.MatchSpans(syslog, topOne));
        Assert.Equal(maxPriority, topOne[0].Priority);
    }

    private static TerminalCell[] MakeCells(string text)
    {
        var cells = new TerminalCell[text.Length];
        for (int i = 0; i < text.Length; i++)
        {
            cells[i] = new TerminalCell(text[i], 0u, 0u, CellAttributes.None, 1);
        }

        return cells;
    }

    private static string ExtractAscii(ReadOnlySpan<TerminalCell> cells)
    {
        var chars = new char[cells.Length];
        for (int i = 0; i < cells.Length; i++)
        {
            chars[i] = cells[i].Rune is > 0 and <= 0xFFFF ? (char)cells[i].Rune : ' ';
        }

        return new string(chars);
    }

    private static void AssertContainsMatch(
        string line,
        ReadOnlySpan<TerminalHighlightSpan> spans,
        string expectedSubstring)
    {
        var found = new List<string>(spans.Length);
        for (int i = 0; i < spans.Length; i++)
        {
            string actual = line.Substring(spans[i].StartColumn, spans[i].Length);
            if (actual == expectedSubstring)
            {
                return;
            }

            found.Add(actual);
        }

        Assert.Fail($"Expected highlight span matching '{expectedSubstring}' in '{line}'. Actual matches: [{string.Join(", ", found)}].");
    }
}
