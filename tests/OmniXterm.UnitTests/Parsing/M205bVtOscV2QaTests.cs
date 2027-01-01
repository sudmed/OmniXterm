using System.Text;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Buffer;
using OmniXterm.Terminal.Core.Parsing;
using Xunit;

namespace OmniXterm.UnitTests.Parsing;

public sealed class M205bVtOscV2QaTests
{
    [Fact]
    public void Dec2026_SynchronizedOutput_HandlesByteByByteSplitCombinedModesAndReset()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var parser = new VtTerminalParser(buffer);

        byte[] enableBytes = Encoding.ASCII.GetBytes("\x1b[?2026h");
        for (int i = 0; i < enableBytes.Length; i++)
        {
            parser.Feed(enableBytes.AsSpan(i, 1));
        }

        Assert.True(buffer.IsSynchronizedOutput);
        Assert.True((parser.ActiveModes & TerminalModeFlags.SynchronizedOutput) != 0);

        // Combined DEC private mode reset: ?25;2026l
        parser.Feed("\x1b[?25;2026l"u8);
        Assert.False(buffer.IsSynchronizedOutput);
        Assert.False(buffer.CursorVisible);

        // Re-enable and verify Reset() clears SynchronizedOutput cleanly
        parser.Feed("\x1b[?2026h"u8);
        Assert.True(buffer.IsSynchronizedOutput);

        parser.Reset();
        Assert.False(buffer.IsSynchronizedOutput);
        Assert.False((parser.ActiveModes & TerminalModeFlags.SynchronizedOutput) != 0);
    }

    [Fact]
    public void Osc0AndOsc2_StripAllC0C1DelAndBidiOverrideRunes_AndCapLength()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var parser = new VtTerminalParser(buffer);
        var titles = new List<string>();
        parser.TitleChanged += titles.Add;

        // Include C0 (\x01, \t, \r, \n), DEL (\x7F), C1 (\u0080, \u0085, \u009F),
        // and BiDi overrides/isolates/marks (U+202A..U+202E, U+2066..U+2069, U+200E, U+200F, U+061C).
        string hostile =
            "host" +
            "\u0001\u0009\u000D\u000A\u001F\u007F" +
            "\u0080\u0085\u009F" +
            "\u202A\u202B\u202C\u202D\u202E" +
            "\u2066\u2067\u2068\u2069" +
            "\u200E\u200F\u061C" +
            "-192.0.2.10";

        parser.Feed(Encoding.UTF8.GetBytes($"\x1b]0;{hostile}\a"));
        parser.Feed(Encoding.UTF8.GetBytes($"\x1b]2;{hostile}\x1b\\"));

        Assert.Equal(2, titles.Count);
        foreach (string title in titles)
        {
            Assert.Equal("host-192.0.2.10", title);
            foreach (Rune rune in title.EnumerateRunes())
            {
                Assert.False(rune.Value < 0x20 || rune.Value == 0x7F || (rune.Value >= 0x80 && rune.Value <= 0x9F));
            }
        }

        // Overlong payload exceeding 256 chars
        string overlong = new('A', 600);
        parser.Feed(Encoding.UTF8.GetBytes($"\x1b]2;{overlong}\a"));
        Assert.Equal(3, titles.Count);
        Assert.InRange(titles[2].Length, 1, OscPayloadSanitizer.MaxTitleLength);
    }

    [Theory]
    [InlineData("https://192.0.2.10/docs?ref=1#top")]
    [InlineData("http://192.0.2.20:8080/health")]
    [InlineData("mailto:ops@example.com")]
    [InlineData("MAILTO:ADMIN@EXAMPLE.COM")]
    public void Osc8_Hyperlinks_AcceptAllowedSchemesWithBelAndStTerminators(string validUri)
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var parser = new VtTerminalParser(buffer);
        var events = new List<TerminalHyperlink?>();
        parser.HyperlinkChanged += events.Add;

        parser.Feed(Encoding.UTF8.GetBytes($"\x1b]8;id=qa1;{validUri}\aLink1\x1b]8;;\a"));
        parser.Feed(Encoding.UTF8.GetBytes($"\x1b]8;;{validUri}\x1b\\Link2\x1b]8;;\x1b\\"));

        Assert.Equal(4, events.Count);
        Assert.Equal(validUri, events[0]?.Uri);
        Assert.Equal("qa1", events[0]?.Id);
        Assert.Null(events[1]);
        Assert.Equal(validUri, events[2]?.Uri);
        Assert.Null(events[3]);

        ReadOnlySpan<TerminalCell> row = buffer.GetViewportRowSpan(0);
        Assert.True((row[0].Attributes & CellAttributes.Hyperlink) != 0);
        Assert.True((row[5].Attributes & CellAttributes.Hyperlink) != 0);
    }

    [Fact]
    public void Osc8_Hyperlinks_RejectDisallowedSchemesUncAndOverlongUris()
    {
        string overlongUri = "https://192.0.2.10/" + new string('a', 5_000);
        string[] dangerous =
        [
            "file:///C:/Windows/System32/cmd.exe",
            "javascript:alert(1)",
            "cmd:/c whoami",
            "ms-msdt:/id PCWDiagnostic",
            "ms-word:ofe|u|https://192.0.2.10/doc",
            "smb://192.0.2.5/share",
            "data:text/html,<script>alert(1)</script>",
            @"\\192.0.2.5\share\payload.exe",
            "ftp://192.0.2.5/file",
            overlongUri,
        ];

        using var buffer = new TerminalScreenBuffer(80, 24);
        var parser = new VtTerminalParser(buffer);
        var observedUris = new List<string>();
        parser.HyperlinkChanged += link =>
        {
            if (link is not null)
            {
                observedUris.Add(link.Uri);
            }
        };

        foreach (string uri in dangerous)
        {
            parser.Feed(Encoding.UTF8.GetBytes($"\x1b]8;;{uri}\aX\x1b]8;;\a"));
            Assert.Null(parser.ActiveHyperlink);
        }

        Assert.Empty(observedUris);
        ReadOnlySpan<TerminalCell> row = buffer.GetViewportRowSpan(0);
        for (int i = 0; i < dangerous.Length; i++)
        {
            Assert.Equal('X', row[i].Rune);
            Assert.False((row[i].Attributes & CellAttributes.Hyperlink) != 0);
        }
    }

    [Fact]
    public void Osc133AndOsc633_EdgeCases_ZeroNegativeOverflowIncompleteEmptyAndResize()
    {
        var scrollOptions = new ScrollbackOptions(MaxTotalLines: 50, HotRingCapacityLines: 50, EnableDiskSpill: false);
        using var buffer = new TerminalScreenBuffer(80, 6, scrollOptions);
        var parser = new VtTerminalParser(buffer);

        // Empty before any commands and guard on count <= 0
        Assert.Throws<ArgumentOutOfRangeException>(() => buffer.GetLastCommandOutputs(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => buffer.GetLastCommandOutputs(-5));
        Assert.Empty(buffer.GetLastCommandOutputs(3));

        // Command 1: OSC 133 with output and exit code 0
        parser.Feed(Encoding.UTF8.GetBytes(
            "\x1b]133;A\a$ \x1b]133;B\aecho first\r\n" +
            "\x1b]133;C\afirst-line-1\r\nfirst-line-2\r\n" +
            "\x1b]133;D;0\a"));

        // Command 2: OSC 633 with empty output and exit code 2
        parser.Feed(Encoding.UTF8.GetBytes(
            "\x1b]633;A\a$ \x1b]633;B\atrue\r\n" +
            "\x1b]633;C\a\x1b]633;D;2\a"));

        // Command 3: OSC 633 with non-zero exit code 42 and output
        parser.Feed(Encoding.UTF8.GetBytes(
            "\x1b]633;A\a$ \x1b]633;B\acheck-status\r\n" +
            "\x1b]633;C\astatus-failed-42\r\n" +
            "\x1b]633;D;42\a"));

        // Command 4: Incomplete/still running command (no D marker yet)
        parser.Feed(Encoding.UTF8.GetBytes(
            "\x1b]133;A\a$ \x1b]133;B\along-task\r\n" +
            "\x1b]133;C\arunning-partial"));

        // Edge cases: N <= 0 must reject invalid count cleanly
        Assert.Throws<ArgumentOutOfRangeException>(() => buffer.GetLastCommandOutputs(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => buffer.GetLastCommandOutputs(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => buffer.GetLastCommandOutputs(int.MinValue));

        // N > available count must not throw and must include completed outputs in chronological order
        IReadOnlyList<string> allOutputs = buffer.GetLastCommandOutputs(99);
        Assert.Contains("first-line-1\nfirst-line-2", allOutputs);
        Assert.Contains("status-failed-42", allOutputs);

        // Resize terminal while commands exist and verify retrieval stays safe and accurate
        buffer.Resize(60, 10);
        IReadOnlyList<string> afterResize = buffer.GetLastCommandOutputs(99);
        Assert.Contains("first-line-1\nfirst-line-2", afterResize);
        Assert.Contains("status-failed-42", afterResize);

        // Verify exit codes tracked accurately
        Assert.Contains(buffer.SemanticCommands, c => c.IsCompleted && c.ExitCode == 0);
        Assert.Contains(buffer.SemanticCommands, c => c.IsCompleted && c.ExitCode == 2);
        Assert.Contains(buffer.SemanticCommands, c => c.IsCompleted && c.ExitCode == 42);
        Assert.Contains(buffer.SemanticCommands, c => !c.IsCompleted);
    }

    [Fact]
    public void Osc133_HeavyEvictionAndResize_NeverThrowsAndPreservesRecentCommandOutputs()
    {
        var scrollOptions = new ScrollbackOptions(MaxTotalLines: 12, HotRingCapacityLines: 12, EnableDiskSpill: false);
        using var buffer = new TerminalScreenBuffer(80, 4, scrollOptions);
        var parser = new VtTerminalParser(buffer);

        for (int i = 1; i <= 30; i++)
        {
            string osc = i % 2 == 0 ? "633" : "133";
            parser.Feed(Encoding.UTF8.GetBytes(
                $"\x1b]{osc};A\a$ \x1b]{osc};B\acmd{i}\r\n" +
                $"\x1b]{osc};C\aout-{i}\r\n" +
                $"\x1b]{osc};D;{i % 3}\a"));

            if (i == 15)
            {
                buffer.Resize(70, 5);
            }
        }

        IReadOnlyList<string> lastOne = buffer.GetLastCommandOutputs(1);
        Assert.Equal(["out-30"], lastOne);

        IReadOnlyList<string> lastThree = buffer.GetLastCommandOutputs(3);
        Assert.Equal(["out-28", "out-29", "out-30"], lastThree);
    }
}
