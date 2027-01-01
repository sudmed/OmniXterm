using System.Text;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Buffer;
using OmniXterm.Terminal.Core.Parsing;
using Xunit;

namespace OmniXterm.UnitTests.Parsing;

public sealed class VtOscV2InvariantsTests
{
    [Fact]
    public void DecMode2026_SynchronizedOutput_TogglesModeFlagAndRaisesEvent()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var parser = new VtTerminalParser(buffer);
        var transitions = new List<(TerminalModeFlags Flag, bool Enabled)>();
        parser.ModeChanged += (flag, enabled) => transitions.Add((flag, enabled));

        parser.Feed("\x1b[?2026h"u8);
        Assert.True(buffer.IsSynchronizedOutput);
        Assert.True((parser.ActiveModes & TerminalModeFlags.SynchronizedOutput) != 0);

        parser.Feed("\x1b[?2026l"u8);
        Assert.False(buffer.IsSynchronizedOutput);
        Assert.False((parser.ActiveModes & TerminalModeFlags.SynchronizedOutput) != 0);

        Assert.Equal(
            [
                (TerminalModeFlags.SynchronizedOutput, true),
                (TerminalModeFlags.SynchronizedOutput, false),
            ],
            transitions);
    }

    [Fact]
    public void Osc0AndOsc2_WindowTitles_StripControlAndBidiCharsAndEnforceMaxLength()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var parser = new VtTerminalParser(buffer);
        var observedTitles = new List<string>();
        parser.TitleChanged += observedTitles.Add;

        // Embed C0, C1, DEL, and BiDi RLO/LRI override characters.
        string hostileTitle = "Safe\u202Egpj.exe\u2066\r\n\u0085\u009BTitle\u007F";
        parser.Feed(Encoding.UTF8.GetBytes($"\x1b]0;{hostileTitle}\a"));

        Assert.Single(observedTitles);
        Assert.Equal("Safegpj.exeTitle", observedTitles[0]);
        Assert.Equal("Safegpj.exeTitle", buffer.CurrentTitle);

        // Exceed 256-char cap with trailing surrogate pair at boundary.
        string overlong = new string('X', 255) + "\U0001F680" + "TAIL";
        parser.Feed(Encoding.UTF8.GetBytes($"\x1b]2;{overlong}\x1b\\"));

        Assert.Equal(2, observedTitles.Count);
        Assert.True(observedTitles[1].Length <= OscPayloadSanitizer.MaxTitleLength);
        Assert.Equal(new string('X', 255), observedTitles[1]);
        Assert.Equal(observedTitles[1], buffer.CurrentTitle);
    }

    [Theory]
    [InlineData("https://example.com/docs?q=1")]
    [InlineData("HTTPS://EXAMPLE.COM/path")]
    [InlineData("http://localhost:8080/status")]
    [InlineData("mailto:admin@example.com")]
    public void Osc8_Hyperlink_AllowsPermittedSchemes(string uri)
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var parser = new VtTerminalParser(buffer);

        parser.Feed(Encoding.UTF8.GetBytes($"\x1b]8;id=link1;{uri}\x1b\\Click\x1b]8;;\x1b\\"));

        ReadOnlySpan<TerminalCell> row = buffer.GetViewportRowSpan(0);
        Assert.Equal('C', row[0].Rune);
        Assert.True((row[0].Attributes & CellAttributes.Hyperlink) != 0);
        Assert.Null(parser.ActiveHyperlink);
    }

    [Theory]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("javascript:alert(1)")]
    [InlineData("cmd:/c calc.exe")]
    [InlineData("ms-msdt:/id PCWDiagnostic")]
    [InlineData("smb://attacker/share")]
    [InlineData(@"\\attacker\share\payload.exe")]
    [InlineData("data:text/html,<script>alert(1)</script>")]
    [InlineData("vbscript:msgbox(1)")]
    [InlineData("https://bad host")]
    [InlineData("https://bad\u202Ehost")]
    public void Osc8_Hyperlink_RejectsDisallowedSchemesAndNeverSetsHyperlinkAttribute(string dangerousUri)
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var parser = new VtTerminalParser(buffer);
        var observed = new List<TerminalHyperlink?>();
        parser.HyperlinkChanged += observed.Add;

        parser.Feed(Encoding.UTF8.GetBytes($"\x1b]8;;{dangerousUri}\aClick\x1b]8;;\a"));

        Assert.Empty(observed);
        Assert.Null(parser.ActiveHyperlink);
        ReadOnlySpan<TerminalCell> row = buffer.GetViewportRowSpan(0);
        Assert.Equal('C', row[0].Rune);
        Assert.False((row[0].Attributes & CellAttributes.Hyperlink) != 0);
        Assert.False(OscPayloadSanitizer.TrySanitizeHyperlinkUri("https://bad\r\nhost", out _));
    }

    [Fact]
    public void Osc133AndOsc633_SemanticMarkers_TrackExitCodesAndExtractLastCommandOutputsAcrossScrollback()
    {
        var scrollOptions = new ScrollbackOptions(MaxTotalLines: 100, HotRingCapacityLines: 100, EnableDiskSpill: false);
        using var buffer = new TerminalScreenBuffer(80, 4, scrollOptions);
        var parser = new VtTerminalParser(buffer);

        // Command 1 via OSC 133 (C emitted after newline)
        parser.Feed(Encoding.UTF8.GetBytes(
            "\x1b]133;A\a$ \x1b]133;B\aecho one\r\n" +
            "\x1b]133;C\aline-1a\r\nline-1b\r\n" +
            "\x1b]133;D;0\a"));

        // Command 2 via OSC 633 (C emitted before newline on command line)
        parser.Feed(Encoding.UTF8.GetBytes(
            "\x1b]633;A\a$ \x1b]633;B\afailing-cmd\x1b]633;C\a\r\n" +
            "err-output-2\r\n" +
            "\x1b]633;D;127\a"));

        // Command 3 via OSC 133 pushing Command 1 into scrollback
        parser.Feed(Encoding.UTF8.GetBytes(
            "\x1b]133;A\a$ \x1b]133;B\aseq 3\r\n" +
            "\x1b]133;C\aout-3a\r\nout-3b\r\nout-3c\r\n" +
            "\x1b]133;D;0\a\x1b]133;A\a$ "));

        Assert.True(buffer.ScrollbackLines > 0);
        Assert.Equal(4, buffer.SemanticCommands.Count);
        Assert.Equal(0, buffer.SemanticCommands[0].ExitCode);
        Assert.Equal(127, buffer.SemanticCommands[1].ExitCode);
        Assert.Equal(0, buffer.SemanticCommands[2].ExitCode);

        IReadOnlyList<string> lastOne = buffer.GetLastCommandOutputs(1);
        Assert.Single(lastOne);
        Assert.Equal("out-3a\nout-3b\nout-3c", lastOne[0]);

        IReadOnlyList<string> lastThree = buffer.GetLastCommandOutputs(3);
        Assert.Equal(3, lastThree.Count);
        Assert.Equal("line-1a\nline-1b", lastThree[0]);
        Assert.Equal("err-output-2", lastThree[1]);
        Assert.Equal("out-3a\nout-3b\nout-3c", lastThree[2]);
    }

    [Fact]
    public void Osc133_SemanticMarkers_RemainAccurateAfterScrollbackEviction()
    {
        var scrollOptions = new ScrollbackOptions(MaxTotalLines: 10, HotRingCapacityLines: 10, EnableDiskSpill: false);
        using var buffer = new TerminalScreenBuffer(80, 4, scrollOptions);
        var parser = new VtTerminalParser(buffer);

        for (int i = 1; i <= 25; i++)
        {
            parser.Feed(Encoding.UTF8.GetBytes(
                $"\x1b]133;A\a$ \x1b]133;B\acmd{i}\r\n" +
                $"\x1b]133;C\aresult-{i}\r\n" +
                $"\x1b]133;D;0\a"));
        }

        IReadOnlyList<string> lastTwo = buffer.GetLastCommandOutputs(2);
        Assert.Equal(["result-24", "result-25"], lastTwo);
    }

    [Fact]
    public void Osc133_SemanticMarkers_AreIgnoredInAlternateScreen()
    {
        using var buffer = new TerminalScreenBuffer(80, 6);
        var parser = new VtTerminalParser(buffer);

        parser.Feed(Encoding.UTF8.GetBytes(
            "\x1b]133;A\a$ \x1b]133;B\aecho ok\r\n\x1b]133;C\aprimary-out\r\n\x1b]133;D;0\a"));
        parser.Feed(Encoding.UTF8.GetBytes(
            "\x1b[?1049h\x1b]133;A\a\x1b]133;C\aalt-noise\r\n\x1b]133;D;1\a\x1b[?1049l"));

        IReadOnlyList<string> outputs = buffer.GetLastCommandOutputs(2);
        Assert.Equal(["primary-out"], outputs);
    }
}
