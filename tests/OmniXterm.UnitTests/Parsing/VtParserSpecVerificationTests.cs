using System.Text;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Parsing;
using Xunit;

namespace OmniXterm.UnitTests.Parsing;

public sealed class VtParserSpecVerificationTests
{
    [Fact]
    public void Feed_CanAndSubInsideEscCsiOscAndDcs_AbortsWithoutDispatchAndRecovers()
    {
        RecordingTerminalSink sink = new();
        VtTerminalParser parser = new(sink);
        List<string> titles = [];
        List<string> cwds = [];
        parser.TitleChanged += titles.Add;
        parser.WorkingDirectoryChanged += cwds.Add;

        byte[] stream =
        [
            0x1B, (byte)'[', (byte)'3', (byte)'1', VtControlBytes.Can, (byte)'A',
            0x1B, (byte)'[', (byte)'1', VtControlBytes.Sub, (byte)'B',
            0x1B, (byte)']', (byte)'0', (byte)';', (byte)'B', (byte)'a', (byte)'d', VtControlBytes.Can, (byte)'C',
            0x1B, (byte)']', (byte)'7', (byte)';', (byte)'f', (byte)'i', (byte)'l', (byte)'e', VtControlBytes.Sub, (byte)'D',
            0x1B, (byte)'P', (byte)'1', (byte)'$', (byte)'r', VtControlBytes.Can, (byte)'E',
            0x1B, (byte)'P', (byte)'x', (byte)'y', VtControlBytes.Sub, (byte)'F',
            0x1B, VtControlBytes.Can, (byte)'G',
            0x1B, (byte)'(', VtControlBytes.Sub, (byte)'H',
        ];

        parser.Feed(stream);

        Assert.Equal("ABCDEFGH", sink.GetText());
        Assert.Empty(titles);
        Assert.Empty(cwds);
        Assert.Equal(TerminalCellStyle.Default, parser.CurrentStyle);
        Assert.Equal(4, sink.Controls.Count(b => b == VtControlBytes.Can));
        Assert.Equal(4, sink.Controls.Count(b => b == VtControlBytes.Sub));
        Assert.Equal(VtParserState.Ground, parser.State);
    }

    [Fact]
    public void Feed_EscInterruptingCsiOscAndDcs_ProcessesNewSequenceAndRecovers()
    {
        RecordingTerminalSink sink = new();
        VtTerminalParser parser = new(sink);
        List<string> titles = [];
        parser.TitleChanged += titles.Add;

        // ESC interrupts CSI: 31 (red) must be discarded; 32 (green) applies.
        parser.Feed("\x1b[31\x1b[32mX"u8);
        uint fgAfterCsiInterrupt = parser.CurrentStyle.ForegroundRgba;

        // ESC interrupts DCS: bold applies and Y prints.
        parser.Feed("\x1bPignored-dcs\x1b[1mY"u8);
        bool boldAfterDcsInterrupt = parser.CurrentStyle.Attributes.HasFlag(CellAttributes.Bold);

        // ESC transitions out of OSC into Escape (Paul Williams osc_end on exit) and processes CSI 3m.
        parser.Feed("\x1b]0;title-before-esc\x1b[3mZ"u8);

        Assert.Equal(AnsiColorPalette.GetAnsi16Rgba(2), fgAfterCsiInterrupt);
        Assert.True(boldAfterDcsInterrupt);
        Assert.True(parser.CurrentStyle.Attributes.HasFlag(CellAttributes.Italic));
        Assert.Equal(["title-before-esc"], titles);
        Assert.Equal("XYZ", sink.GetText());
        Assert.Equal(VtParserState.Ground, parser.State);
    }

    [Fact]
    public void Feed_C0ControlsInsideCsiAndEsc_ExecutesControlsWithoutBreakingSequence()
    {
        RecordingTerminalSink sink = new();
        VtTerminalParser parser = new(sink);
        int bellCount = 0;
        parser.BellRang += () => bellCount++;

        byte[] data =
        [
            0x1B, (byte)'[', (byte)'3', VtControlBytes.Bel, VtControlBytes.Lf, (byte)'1', (byte)'m',
            0x1B, (byte)'[', (byte)'1', VtControlBytes.Cr, (byte)';', VtControlBytes.Bs, (byte)'4', (byte)'m',
            0x1B, VtControlBytes.Bel, (byte)'(', VtControlBytes.Ht, (byte)'0', (byte)'l',
            0x1B, (byte)'(', (byte)'B', (byte)'A',
        ];

        parser.Feed(data);

        Assert.Equal(2, bellCount);
        Assert.Equal(
            [VtControlBytes.Bel, VtControlBytes.Lf, VtControlBytes.Cr, VtControlBytes.Bs, VtControlBytes.Bel, VtControlBytes.Ht],
            sink.Controls);
        Assert.Equal(AnsiColorPalette.GetAnsi16Rgba(1), parser.CurrentStyle.ForegroundRgba);
        Assert.True(parser.CurrentStyle.Attributes.HasFlag(CellAttributes.Bold));
        Assert.True(parser.CurrentStyle.Attributes.HasFlag(CellAttributes.Underline));
        Assert.Equal("┌A", sink.GetText());
        Assert.Equal(VtParserState.Ground, parser.State);
    }

    [Theory]
    [InlineData(new byte[] { 0xC0, 0x80 })]
    [InlineData(new byte[] { 0xC1, 0xBF })]
    [InlineData(new byte[] { 0xE0, 0x80, 0x80 })]
    [InlineData(new byte[] { 0xE0, 0x9F, 0xBF })]
    [InlineData(new byte[] { 0xF0, 0x80, 0x80, 0x80 })]
    [InlineData(new byte[] { 0xF0, 0x8F, 0xBF, 0xBF })]
    [InlineData(new byte[] { 0xED, 0xA0, 0x80 })]
    [InlineData(new byte[] { 0xED, 0xBF, 0xBF })]
    [InlineData(new byte[] { 0xF4, 0x90, 0x80, 0x80 })]
    [InlineData(new byte[] { 0xF5, 0x80, 0x80, 0x80 })]
    [InlineData(new byte[] { 0xFE })]
    [InlineData(new byte[] { 0xFF })]
    [InlineData(new byte[] { 0xBF })]
    [InlineData(new byte[] { 0xC3 })]
    [InlineData(new byte[] { 0xE2, 0x82 })]
    [InlineData(new byte[] { 0xF0, 0x9F, 0x9A })]
    public void Feed_MalformedOrTruncatedUtf8AcrossSingleByteChunks_EmitsReplacementAndRecovers(byte[] badBytes)
    {
        RecordingTerminalSink sink = new();
        VtTerminalParser parser = new(sink);

        for (int i = 0; i < badBytes.Length; i++)
        {
            parser.Feed(badBytes.AsSpan(i, 1));
        }

        parser.Feed("Z"u8);

        Assert.Contains(sink.Runes, r => r.Rune == 0xFFFD);
        Assert.Equal('Z', sink.Runes[^1].Rune);
        Assert.Equal(VtParserState.Ground, parser.State);
    }

    [Fact]
    public void Feed_SgrOutOfRangeAndTruncatedParams_DoesNotThrowOrCorruptSubsequentSgr()
    {
        VtTerminalParser parser = new();
        parser.Feed("\x1b[1;38;2;10;20;30m"u8);
        TerminalCellStyle baseline = parser.CurrentStyle;

        string[] truncatedSgr =
        [
            "\x1b[38m",
            "\x1b[38;5m",
            "\x1b[48;5m",
            "\x1b[38;2m",
            "\x1b[38;2;7m",
            "\x1b[38;2;7;8m",
            "\x1b[48;2;1;9m",
            "\x1b[38:2m",
            "\x1b[38:5m",
            "\x1b[38;9;7;8m",
        ];

        string[] outOfRangeSgr =
        [
            "\x1b[999m",
            "\x1b[38;5;999m",
            "\x1b[48;5;300m",
            "\x1b[38;2;300;400;500m",
            "\x1b[48;2;999;999;999m",
        ];

        foreach (string seq in truncatedSgr.Concat(outOfRangeSgr))
        {
            parser.Feed(Encoding.ASCII.GetBytes(seq));
            Assert.Equal(VtParserState.Ground, parser.State);
        }

        // Truncated 38;5 / 38;2;7;8 params must NOT leak as SGR 2 (Dim), 5 (Blink), 7 (Inverse), 8 (Hidden), or 9 (Strikethrough).
        Assert.Equal(baseline.Attributes, parser.CurrentStyle.Attributes);

        // Subsequent valid SGR with colon and semicolon forms must decode accurately.
        parser.Feed("\x1b[0;38:2::4:5:6;48;2;7;8;9;4m"u8);
        Assert.Equal(AnsiColorPalette.FromRgb(4, 5, 6), parser.CurrentStyle.ForegroundRgba);
        Assert.Equal(AnsiColorPalette.FromRgb(7, 8, 9), parser.CurrentStyle.BackgroundRgba);
        Assert.Equal(CellAttributes.Underline, parser.CurrentStyle.Attributes);
    }

    [Fact]
    public void Feed_All16ColorsAnd256PaletteBoundaries_ProduceOpaqueRgbaColors()
    {
        VtTerminalParser parser = new();

        for (int i = 0; i < 8; i++)
        {
            parser.Feed(Encoding.ASCII.GetBytes($"\x1b[{30 + i};{40 + i}m"));
            Assert.Equal(0xFFu, parser.CurrentStyle.ForegroundRgba & 0xFFu);
            Assert.Equal(0xFFu, parser.CurrentStyle.BackgroundRgba & 0xFFu);

            parser.Feed(Encoding.ASCII.GetBytes($"\x1b[{90 + i};{100 + i}m"));
            Assert.Equal(0xFFu, parser.CurrentStyle.ForegroundRgba & 0xFFu);
            Assert.Equal(0xFFu, parser.CurrentStyle.BackgroundRgba & 0xFFu);
        }

        int[] paletteBoundaries = [0, 7, 8, 15, 16, 196, 231, 232, 244, 255];
        foreach (int idx in paletteBoundaries)
        {
            parser.Feed(Encoding.ASCII.GetBytes($"\x1b[38;5;{idx};48;5;{idx}m"));
            Assert.Equal(AnsiColorPalette.Get256ColorRgba(idx), parser.CurrentStyle.ForegroundRgba);
            Assert.Equal(AnsiColorPalette.Get256ColorRgba(idx), parser.CurrentStyle.BackgroundRgba);
            Assert.Equal(0xFFu, parser.CurrentStyle.ForegroundRgba & 0xFFu);
        }
    }

    [Fact]
    public void Feed_DecPrivateModesEnableDisableAndReset_TracksEveryRequiredMode()
    {
        RecordingTerminalSink sink = new();
        VtTerminalParser parser = new(sink);

        (int Code, TerminalModeFlags Flag)[] modes =
        [
            (1, TerminalModeFlags.ApplicationCursorKeys),
            (47, TerminalModeFlags.AlternateScreen),
            (1047, TerminalModeFlags.AlternateScreen),
            (1049, TerminalModeFlags.AlternateScreen),
            (1000, TerminalModeFlags.MouseNormal),
            (1002, TerminalModeFlags.MouseButtonEvent),
            (1003, TerminalModeFlags.MouseAnyEvent),
            (1006, TerminalModeFlags.MouseSgrExtended),
            (2004, TerminalModeFlags.BracketedPaste),
        ];

        foreach ((int code, TerminalModeFlags flag) in modes)
        {
            parser.Feed(Encoding.ASCII.GetBytes($"\x1b[?{code}h"));
            Assert.True(parser.ActiveModes.HasFlag(flag), $"Expected mode ?{code}h to set {flag}.");

            parser.Feed(Encoding.ASCII.GetBytes($"\x1b[?{code}l"));
            Assert.False(parser.ActiveModes.HasFlag(flag), $"Expected mode ?{code}l to clear {flag}.");
        }

        // Cursor visibility (?25) defaults to true; verify disable then re-enable.
        Assert.True(parser.ActiveModes.HasFlag(TerminalModeFlags.CursorVisible));
        parser.Feed("\x1b[?25l"u8);
        Assert.False(parser.ActiveModes.HasFlag(TerminalModeFlags.CursorVisible));
        parser.Feed("\x1b[?25h"u8);
        Assert.True(parser.ActiveModes.HasFlag(TerminalModeFlags.CursorVisible));

        // Reset restores defaults even when modes are active.
        parser.Feed("\x1b[?1049;2004;1006h\x1b[?25l\x1b[1m"u8);
        parser.Reset();
        Assert.Equal(TerminalModeFlags.AutoWrap | TerminalModeFlags.CursorVisible, parser.ActiveModes);
        Assert.Equal(TerminalCellStyle.Default, parser.CurrentStyle);
        Assert.Equal(VtParserState.Ground, parser.State);
    }

    [Fact]
    public void Feed_Osc7_8_52_EdgeCasesAndSecurityReadQuery_HandlesSafely()
    {
        RecordingTerminalSink sink = new();
        VtTerminalParser parser = new(sink);
        List<string> titles = [];
        List<string> cwds = [];
        List<string> clipboards = [];
        List<TerminalHyperlink?> links = [];
        List<byte[]> responses = [];

        parser.TitleChanged += titles.Add;
        parser.WorkingDirectoryChanged += cwds.Add;
        parser.ClipboardWriteRequested += clipboards.Add;
        parser.HyperlinkChanged += links.Add;
        parser.ResponseGenerated += mem => responses.Add(mem.ToArray());

        // Empty OSC 0 title + OSC 7 percent-encoded URI
        parser.Feed("\x1b]0;\x07\x1b]7;file://host/home/user/my%20dir\x1b\\"u8);

        // OSC 8 open without id: Hyperlink flag stays set across SGR 0 reset, cleared on close
        parser.Feed("\x1b]8;;https://example.org/a\x07"u8);
        Assert.True(parser.CurrentStyle.Attributes.HasFlag(CellAttributes.Hyperlink));
        parser.Feed("\x1b[0mText"u8);
        Assert.True(parser.CurrentStyle.Attributes.HasFlag(CellAttributes.Hyperlink));
        parser.Feed("\x1b]8;;\x07"u8);
        Assert.False(parser.CurrentStyle.Attributes.HasFlag(CellAttributes.Hyperlink));

        // OSC 52 UTF-8 clipboard write
        string utf8Clipboard = "Привет 🚀";
        string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(utf8Clipboard));
        parser.Feed(Encoding.ASCII.GetBytes($"\x1b]52;c;{b64}\x07"));

        // OSC 52 read queries ('?') must NEVER trigger clipboard write or generate a response
        parser.Feed("\x1b]52;c;?\x07\x1b]52;p;?\x1b\\\x1b]52;;?\x07\x1b]52;malformed\x07"u8);

        Assert.Equal([string.Empty], titles);
        Assert.Equal(["file://host/home/user/my%20dir"], cwds);
        Assert.Equal([utf8Clipboard], clipboards);
        Assert.Equal([new TerminalHyperlink(null, "https://example.org/a"), null], links);
        Assert.Empty(responses);
    }

    [Fact]
    public void Feed_TwoMegabyteOversizedOsc_StaysBoundedInMemoryAndRecovers()
    {
        RecordingTerminalSink sink = new();
        VtTerminalParser parser = new(sink, maxOscPayloadBytes: 4096);
        int titleEvents = 0;
        parser.TitleChanged += _ => titleEvents++;

        byte[] payloadChunk = new byte[8192];
        Array.Fill(payloadChunk, (byte)'X');

        parser.Feed("\x1b]0;"u8);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 256; i++)
        {
            parser.Feed(payloadChunk);
        }

        long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        parser.Feed("\x07OK"u8);

        Assert.Equal(0, titleEvents);
        Assert.True(allocDelta < 64 * 1024, $"Expected bounded OSC memory (< 64 KB), allocated {allocDelta} bytes.");
        Assert.Equal("OK", sink.GetText());
        Assert.Equal(VtParserState.Ground, parser.State);
    }

    [Fact]
    public void Feed_SgrWithMoreThan32Parameters_MatchesBetweenBulkAndSingleByteChunks()
    {
        string prefix = string.Join(';', Enumerable.Repeat("0", 30));
        byte[] stream = Encoding.ASCII.GetBytes($"\x1b[{prefix};1;32;31;44;4mX\x1b[34mY");

        RecordingTerminalSink bulkSink = new();
        VtTerminalParser bulkParser = new(bulkSink);
        bulkParser.Feed(stream);

        RecordingTerminalSink byteSink = new();
        VtTerminalParser byteParser = new(byteSink);
        for (int i = 0; i < stream.Length; i++)
        {
            byteParser.Feed(stream.AsSpan(i, 1));
        }

        Assert.Equal(bulkSink.Styles, byteSink.Styles);
        Assert.Equal(bulkParser.CurrentStyle, byteParser.CurrentStyle);
        Assert.Equal(bulkSink.Runes, byteSink.Runes);
        Assert.Equal("XY", bulkSink.GetText());
        Assert.Equal(VtParserState.Ground, bulkParser.State);
        Assert.Equal(VtParserState.Ground, byteParser.State);
    }
}
