using System.Text;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Parsing;
using Xunit;

namespace OmniXterm.UnitTests.Parsing;

public sealed class VtParserCoreTests
{
    [Fact]
    public void Feed_AsciiAndStreamingUtf8AcrossSingleByteChunks_DecodesRunesAndWidths()
    {
        RecordingTerminalSink sink = new();
        VtTerminalParser parser = new(sink);
        string input = "Hi Привет 漢字 🚀!";
        byte[] bytes = Encoding.UTF8.GetBytes(input);

        for (int i = 0; i < bytes.Length; i++)
        {
            parser.Feed(bytes.AsSpan(i, 1));
        }

        Assert.Equal(input, sink.GetText());
        Assert.Contains(sink.Runes, r => r.Rune == '漢' && r.Width == 2);
        Assert.Contains(sink.Runes, r => r.Rune == 0x1F680 && r.Width == 2);
        Assert.Contains(sink.Runes, r => r.Rune == 'H' && r.Width == 1);
    }

    [Fact]
    public void Feed_InvalidUtf8Sequences_EmitsReplacementCharacterWithoutThrowing()
    {
        RecordingTerminalSink sink = new();
        VtTerminalParser parser = new(sink);
        byte[] malformed =
        [
            0x80,                   // stray continuation
            0xC0, 0xAF,             // overlong 2-byte
            0xE0, 0x80, 0xAF,       // overlong 3-byte
            0xED, 0xA0, 0x80,       // UTF-16 surrogate
            0xF4, 0x90, 0x80, 0x80, // > U+10FFFF
            0xC3, (byte)'A',        // truncated sequence interrupted by ASCII
            0xE2, 0x82, 0x1B, (byte)'[', (byte)'1', (byte)'m', // truncated interrupted by ESC
        ];

        parser.Feed(malformed);

        Assert.Contains(sink.Runes, r => r.Rune == 0xFFFD);
        Assert.Contains(sink.Runes, r => r.Rune == 'A');
        Assert.True(parser.CurrentStyle.Attributes.HasFlag(CellAttributes.Bold));
        Assert.Equal(VtParserState.Ground, parser.State);
    }

    [Fact]
    public void Feed_C0ControlsAndCanSubCancel_ExecutesControlsAndAbortsEscape()
    {
        RecordingTerminalSink sink = new();
        VtTerminalParser parser = new(sink);
        int bells = 0;
        parser.BellRang += () => bells++;

        byte[] data =
        [
            VtControlBytes.Bel,
            VtControlBytes.Bs,
            VtControlBytes.Ht,
            VtControlBytes.Lf,
            VtControlBytes.Vt,
            VtControlBytes.Ff,
            VtControlBytes.Cr,
            VtControlBytes.Esc, (byte)'[', (byte)'1', VtControlBytes.Can,
            (byte)'X',
            VtControlBytes.Esc, (byte)'[', (byte)'3', (byte)'1', VtControlBytes.Sub,
            (byte)'Y',
        ];

        parser.Feed(data);

        Assert.Equal(1, bells);
        Assert.Equal("XY", sink.GetText());
        Assert.Equal(TerminalCellStyle.Default, parser.CurrentStyle);
        Assert.Contains(VtControlBytes.Bel, sink.Controls);
        Assert.Contains(VtControlBytes.Bs, sink.Controls);
        Assert.Contains(VtControlBytes.Ht, sink.Controls);
        Assert.Contains(VtControlBytes.Lf, sink.Controls);
        Assert.Contains(VtControlBytes.Vt, sink.Controls);
        Assert.Contains(VtControlBytes.Ff, sink.Controls);
        Assert.Contains(VtControlBytes.Cr, sink.Controls);
        Assert.Contains(VtControlBytes.Can, sink.Controls);
        Assert.Contains(VtControlBytes.Sub, sink.Controls);
    }

    [Fact]
    public void Feed_EscSequencesAndDecSpecialGraphics_DispatchesAndTranslates()
    {
        RecordingTerminalSink sink = new();
        VtTerminalParser parser = new(sink);

        parser.Feed("\u001b7\u001bD\u001bE\u001bM\u001b8"u8);
        parser.Feed("\u001b(0lqk\u001b(BA"u8);
        parser.Feed("\u001b)0\u000ex\u000fB"u8);
        parser.Feed("\u001bc"u8);

        Assert.Equal(["SaveCursor", "RestoreCursor", "Reset"], sink.Commands);
        Assert.Equal([VtControlBytes.Ind, VtControlBytes.Nel, VtControlBytes.Ri, VtControlBytes.So, VtControlBytes.Si], sink.Controls);
        Assert.Equal("┌─┐A│B", sink.GetText());
    }

    [Fact]
    public void Feed_CsiCursorEraseScrollAndQueries_DispatchesAllCommands()
    {
        RecordingTerminalSink sink = new();
        VtTerminalParser parser = new(sink);
        List<string> responses = [];
        parser.ResponseGenerated += bytes => responses.Add(Encoding.ASCII.GetString(bytes.Span));

        parser.Feed("\x1b[3A\x1b[2B\x1b[4C\x1b[5D"u8);
        parser.Feed("\x1b[10;20H\x1b[;5f\x1b[8G\x1b[4d"u8);
        parser.Feed("\x1b[2J\x1b[3J\x1b[1K\x1b[6X"u8);
        parser.Feed("\x1b[2L\x1b[3M\x1b[4@\x1b[5P"u8);
        parser.Feed("\x1b[2S\x1b[3T\x1b[2;20r\x1b[r"u8);
        parser.Feed("\x1b[s\x1b[u\x1b[5 q\x1b[5n\x1b[c\x1b[>c"u8);

        Assert.Contains("MoveRel(0,-3)", sink.Commands);
        Assert.Contains("MoveRel(0,2)", sink.Commands);
        Assert.Contains("MoveRel(4,0)", sink.Commands);
        Assert.Contains("MoveRel(-5,0)", sink.Commands);
        Assert.Contains("SetPos(19,9)", sink.Commands);
        Assert.Contains("SetPos(4,0)", sink.Commands);
        Assert.Contains("SetPos(7,-1)", sink.Commands);
        Assert.Contains("SetPos(-1,3)", sink.Commands);
        Assert.Contains("ED(Entire)", sink.Commands);
        Assert.Contains("ED(EntireAndScrollback)", sink.Commands);
        Assert.Contains("EL(ToBeginning)", sink.Commands);
        Assert.Contains("ECH(6)", sink.Commands);
        Assert.Contains("IL(2)", sink.Commands);
        Assert.Contains("DL(3)", sink.Commands);
        Assert.Contains("ICH(4)", sink.Commands);
        Assert.Contains("DCH(5)", sink.Commands);
        Assert.Contains("SU(2)", sink.Commands);
        Assert.Contains("SD(3)", sink.Commands);
        Assert.Contains("DECSTBM(1,19)", sink.Commands);
        Assert.Contains("DECSTBM(0,-1)", sink.Commands);
        Assert.Contains("SaveCursor", sink.Commands);
        Assert.Contains("RestoreCursor", sink.Commands);
        Assert.Contains("CursorStyle(BlinkingBar)", sink.Commands);
        Assert.Equal(["\x1b[0n", "\x1b[?62;4c", "\x1b[>0;10;1c"], responses);
    }

    [Fact]
    public void Feed_MalformedAndOverflowingCsiParams_ClampsAndIgnoresSafely()
    {
        RecordingTerminalSink sink = new();
        VtTerminalParser parser = new(sink);

        string hugeParam = "\x1b[9999999999999999999999A";
        string manyParams = "\x1b[" + string.Join(';', Enumerable.Repeat("1", 120)) + "m";
        string badPrivate = "\x1b[1?2m";

        parser.Feed(Encoding.ASCII.GetBytes(hugeParam));
        parser.Feed(Encoding.ASCII.GetBytes(manyParams));
        parser.Feed(Encoding.ASCII.GetBytes(badPrivate));
        parser.Feed("OK"u8);

        Assert.Contains($"MoveRel(0,-{CsiParameterBuffer.MaxParameterValue})", sink.Commands);
        Assert.True(parser.CurrentStyle.Attributes.HasFlag(CellAttributes.Bold));
        Assert.Equal("OK", sink.GetText());
        Assert.Equal(VtParserState.Ground, parser.State);
    }

    [Fact]
    public void Feed_SingleByteChunksVsWholeBuffer_ProduceIdenticalSinkOutput()
    {
        byte[] stream = Encoding.UTF8.GetBytes(
            "Hello \u001b[1;38;2;10;20;30mWorld\u001b[0m\r\n" +
            "\u001b[?1049h\u001b[5;10H\u001b[38:5:196m漢字🚀\u001b[4:2m!\u001b[m\u001b[?1049l" +
            "\u001b]0;Title Москва\u0007\u001b]8;id=a;https://x.test\u001b\\Link\u001b]8;;\u001b\\" +
            "\u001bP1$r0m\u001b\\\u001b_apc\u001b\\Done");

        RecordingTerminalSink bulkSink = new();
        VtTerminalParser bulkParser = new(bulkSink);
        bulkParser.Feed(stream);

        RecordingTerminalSink byteSink = new();
        VtTerminalParser byteParser = new(byteSink);
        for (int i = 0; i < stream.Length; i++)
        {
            byteParser.Feed(stream.AsSpan(i, 1));
        }

        Assert.Equal(bulkSink.Runes, byteSink.Runes);
        Assert.Equal(bulkSink.Controls, byteSink.Controls);
        Assert.Equal(bulkSink.Styles, byteSink.Styles);
        Assert.Equal(bulkSink.Commands, byteSink.Commands);
        Assert.Equal(bulkSink.ModeChanges, byteSink.ModeChanges);
        Assert.Equal(bulkSink.Hyperlinks, byteSink.Hyperlinks);
        Assert.Equal(bulkParser.ActiveModes, byteParser.ActiveModes);
        Assert.Equal(bulkParser.CurrentStyle, byteParser.CurrentStyle);
    }
}
