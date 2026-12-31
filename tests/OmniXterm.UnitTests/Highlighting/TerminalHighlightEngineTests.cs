using System.Diagnostics;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Highlighting;
using Xunit;

namespace OmniXterm.UnitTests.Highlighting;

public sealed class TerminalHighlightEngineTests
{
    [Fact]
    public void BuiltInProfiles_HighlightLinuxSyslogIpUuidHttpLogLevelsAndCisco()
    {
        var engine = new RegexTerminalHighlightEngine(HighlightProfile.AllBuiltIn);
        string line =
            "2026-01-15T12:34:56Z sshd[4242]: ERROR 10.20.30.40/24 " +
            "550e8400-e29b-41d4-a716-446655440000 HTTP/1.1 503 %LINK-3-UPDOWN GigabitEthernet0/1";

        Span<TerminalHighlightSpan> spans = stackalloc TerminalHighlightSpan[32];
        int count = engine.MatchSpans(line, spans);

        Assert.True(count >= 7, $"Expected >= 7 highlight spans, got {count}.");
        AssertContainsMatch(line, spans[..count], "2026-01-15T12:34:56Z");
        AssertContainsMatch(line, spans[..count], "sshd[4242]:");
        AssertContainsMatch(line, spans[..count], "ERROR");
        AssertContainsMatch(line, spans[..count], "10.20.30.40/24");
        AssertContainsMatch(line, spans[..count], "550e8400-e29b-41d4-a716-446655440000");
        AssertContainsMatch(line, spans[..count], "HTTP/1.1 503");
        AssertContainsMatch(line, spans[..count], "%LINK-3-UPDOWN");
        AssertContainsMatch(line, spans[..count], "GigabitEthernet0/1");
    }

    [Fact]
    public void CustomRules_RespectPriorityWithoutMutatingTextOrWideLayout()
    {
        uint lowFg = new TerminalColor(10, 20, 30).ToRgba();
        uint highFg = new TerminalColor(250, 10, 10).ToRgba();
        uint highBg = new TerminalColor(40, 0, 0).ToRgba();

        var engine = new RegexTerminalHighlightEngine();
        engine.SetRules([
            new HighlightRule("Low", "WARN_ERROR", lowFg, null, CellAttributes.Underline, Priority: 10),
            new HighlightRule("High", "ERROR", highFg, highBg, CellAttributes.Bold, Priority: 50),
        ]);

        string line = "中WARN_ERROR";
        var cells = new TerminalCell[12];
        cells[0] = new TerminalCell('中', 0u, 0u, CellAttributes.None, 2);
        cells[1] = new TerminalCell(0, 0u, 0u, CellAttributes.WideContinuation, 0);
        for (int i = 1; i < line.Length; i++)
        {
            cells[i + 1] = new TerminalCell(line[i], 0u, 0u, CellAttributes.None, 1);
        }

        engine.ApplyHighlights(line, cells);

        Assert.Equal('中', cells[0].Rune);
        Assert.Equal(2, cells[0].Width);
        Assert.True(cells[1].Attributes.HasFlag(CellAttributes.WideContinuation));

        Assert.Equal('W', cells[2].Rune);
        Assert.Equal(lowFg, cells[2].ForegroundRgba);
        Assert.True(cells[2].Attributes.HasFlag(CellAttributes.Underline));

        Assert.Equal('E', cells[7].Rune);
        Assert.Equal(highFg, cells[7].ForegroundRgba);
        Assert.Equal(highBg, cells[7].BackgroundRgba);
        Assert.True(cells[7].Attributes.HasFlag(CellAttributes.Bold));
        Assert.True(cells[7].Attributes.HasFlag(CellAttributes.Underline));
    }

    [Fact]
    public void InvalidAndDisabledCustomRules_AreHandledGracefully()
    {
        uint greenFg = new TerminalColor(0, 255, 0).ToRgba();
        var engine = new RegexTerminalHighlightEngine();
        engine.SetRules([
            new HighlightRule("Broken", "[unterminated(", greenFg, null, CellAttributes.None, Priority: 10),
            new HighlightRule("Empty", "   ", greenFg, null, CellAttributes.None, Priority: 10),
            new HighlightRule("Disabled", "OK", greenFg, null, CellAttributes.None, Priority: 10, IsEnabled: false),
            new HighlightRule("Valid", "READY", greenFg, null, CellAttributes.Bold, Priority: 20),
        ]);

        Assert.Equal(4, engine.Rules.Count);
        Assert.Contains("Broken", engine.InvalidRuleNames);
        Assert.Contains("Empty", engine.InvalidRuleNames);
        Assert.DoesNotContain("Disabled", engine.InvalidRuleNames);

        Span<TerminalHighlightSpan> spans = stackalloc TerminalHighlightSpan[8];
        int count = engine.MatchSpans("OK READY", spans);
        Assert.Equal(1, count);
        Assert.Equal(3, spans[0].StartColumn);
        Assert.Equal(5, spans[0].Length);
    }

    [Fact]
    public void HighlightEngine_ProtectsAgainstPathologicalRegexTimeout()
    {
        var engine = new RegexTerminalHighlightEngine(matchTimeout: TimeSpan.FromMilliseconds(15));
        engine.SetRules([
            new HighlightRule("Evil", @"(a+)+b\1", new TerminalColor(255, 0, 0).ToRgba(), null, CellAttributes.Bold, Priority: 10),
            new HighlightRule("Good", "DONE", new TerminalColor(0, 255, 0).ToRgba(), null, CellAttributes.None, Priority: 20),
        ]);

        string adversarial = new string('a', 45) + "! DONE";
        Span<TerminalHighlightSpan> spans = stackalloc TerminalHighlightSpan[8];

        var sw = Stopwatch.StartNew();
        int count = engine.MatchSpans(adversarial, spans);
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2));
        Assert.Equal(1, count);
        Assert.Equal("DONE", adversarial.Substring(spans[0].StartColumn, spans[0].Length));
    }

    private static void AssertContainsMatch(
        string line,
        ReadOnlySpan<TerminalHighlightSpan> spans,
        string expectedSubstring)
    {
        for (int i = 0; i < spans.Length; i++)
        {
            string actual = line.Substring(spans[i].StartColumn, spans[i].Length);
            if (actual == expectedSubstring)
            {
                return;
            }
        }

        Assert.Fail($"Expected highlight span matching '{expectedSubstring}' in '{line}'.");
    }
}
