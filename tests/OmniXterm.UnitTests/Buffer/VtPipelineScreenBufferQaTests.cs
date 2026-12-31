using System.Text;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Buffer;
using OmniXterm.Terminal.Core.Parsing;
using Xunit;

namespace OmniXterm.UnitTests.Buffer;

public sealed class VtPipelineScreenBufferQaTests
{
    [Fact]
    public void VtPipeline_CsiCursorEraseInsertDelete_MutateViewportAccurately()
    {
        using var buffer = new TerminalScreenBuffer(columns: 10, rows: 4);
        var parser = new VtTerminalParser(buffer);

        FeedUtf8(parser, "0123456789\r\nABCDEFGHIJ\r\nabcdefghij");
        FeedUtf8(parser, "\x1b[2;4H\x1b[2X"); // row 2 col 4 (1-based) -> erase 2 chars ('D','E')
        Assert.Equal("ABC  FGHIJ", ReadRow(buffer, 1));

        FeedUtf8(parser, "\x1b[2;4H\x1b[2P"); // DCH 2 -> shift left
        Assert.Equal("ABCFGHIJ  ", ReadRow(buffer, 1));

        FeedUtf8(parser, "\x1b[2;4H\x1b[2@"); // ICH 2 -> insert 2 blanks
        Assert.Equal("ABC  FGHIJ", ReadRow(buffer, 1));

        FeedUtf8(parser, "\x1b[1;5H\x1b[0K"); // EL to end on row 1 from col 4
        Assert.Equal("0123      ", ReadRow(buffer, 0));

        FeedUtf8(parser, "\x1b[3;5H\x1b[1K"); // EL to beginning on row 3 through col 4
        Assert.Equal("     fghij", ReadRow(buffer, 2));

        FeedUtf8(parser, "\x1b[2;1H\x1b[1L"); // IL 1 at row 2
        Assert.Equal("          ", ReadRow(buffer, 1));
        Assert.Equal("ABC  FGHIJ", ReadRow(buffer, 2));

        FeedUtf8(parser, "\x1b[2;1H\x1b[1M"); // DL 1 at row 2
        Assert.Equal("ABC  FGHIJ", ReadRow(buffer, 1));
    }

    [Fact]
    public void VtPipeline_ScrollRegionDecstbm_IsolatesOutsideRows()
    {
        using var buffer = new TerminalScreenBuffer(columns: 10, rows: 5);
        var parser = new VtTerminalParser(buffer);

        FeedUtf8(parser, "HEADER\r\nLINE1\r\nLINE2\r\nLINE3\r\nFOOTER");
        FeedUtf8(parser, "\x1b[2;4r"); // DECSTBM rows 2..4 (1-based) -> indices 1..3
        FeedUtf8(parser, "\x1b[4;1H\nLINE4"); // newline at bottom of scroll region

        Assert.Equal("HEADER    ", ReadRow(buffer, 0));
        Assert.Equal("LINE2     ", ReadRow(buffer, 1));
        Assert.Equal("LINE3     ", ReadRow(buffer, 2));
        Assert.Equal("LINE4     ", ReadRow(buffer, 3));
        Assert.Equal("FOOTER    ", ReadRow(buffer, 4));

        FeedUtf8(parser, "\x1b[1T"); // SD 1 inside scroll region
        Assert.Equal("HEADER    ", ReadRow(buffer, 0));
        Assert.Equal("          ", ReadRow(buffer, 1));
        Assert.Equal("LINE2     ", ReadRow(buffer, 2));
        Assert.Equal("LINE3     ", ReadRow(buffer, 3));
        Assert.Equal("FOOTER    ", ReadRow(buffer, 4));
    }

    [Fact]
    public void VtPipeline_SgrTrueColor256AndAttributes_ApplyAndReset()
    {
        using var buffer = new TerminalScreenBuffer(columns: 20, rows: 2);
        var parser = new VtTerminalParser(buffer);

        FeedUtf8(parser, "\x1b[1;3;4;9;38;2;12;34;56;48;2;200;150;100mA\x1b[0mB");

        ReadOnlySpan<TerminalCell> row = buffer.GetViewportRowSpan(0);
        uint expectedFg = new TerminalColor(12, 34, 56).ToRgba();
        uint expectedBg = new TerminalColor(200, 150, 100).ToRgba();

        Assert.Equal('A', row[0].Rune);
        Assert.Equal(expectedFg, row[0].ForegroundRgba);
        Assert.Equal(expectedBg, row[0].BackgroundRgba);
        Assert.True(row[0].Attributes.HasFlag(CellAttributes.Bold));
        Assert.True(row[0].Attributes.HasFlag(CellAttributes.Italic));
        Assert.True(row[0].Attributes.HasFlag(CellAttributes.Underline));
        Assert.True(row[0].Attributes.HasFlag(CellAttributes.Strikethrough));

        Assert.Equal('B', row[1].Rune);
        Assert.Equal(0u, row[1].ForegroundRgba);
        Assert.Equal(0u, row[1].BackgroundRgba);
        Assert.Equal(CellAttributes.None, row[1].Attributes);
    }

    [Fact]
    public void VtPipeline_AltScreen1049_SavesAndRestoresPrimaryContentAndCursor()
    {
        using var buffer = new TerminalScreenBuffer(columns: 16, rows: 3);
        var parser = new VtTerminalParser(buffer);

        FeedUtf8(parser, "PRIMARY-0\r\nPRIMARY-1\r\nPRIMARY-2\r\nPRIMARY-3");
        int savedX = buffer.CursorX;
        int savedY = buffer.CursorY;
        long savedScrollback = buffer.ScrollbackLines;
        Assert.True(savedScrollback > 0);

        FeedUtf8(parser, "\x1b[?1049h\x1b[1;1HVIM-ALT-SCREEN");
        Assert.True(buffer.IsAltScreen);
        Assert.Equal(0, buffer.ScrollbackLines);
        Assert.StartsWith("VIM-ALT-SCREEN", ReadRow(buffer, 0));

        FeedUtf8(parser, "\x1b[?1049l");
        Assert.False(buffer.IsAltScreen);
        Assert.Equal(savedScrollback, buffer.ScrollbackLines);
        Assert.Equal(savedX, buffer.CursorX);
        Assert.Equal(savedY, buffer.CursorY);
        Assert.StartsWith("PRIMARY-1", ReadRow(buffer, 0));
        Assert.StartsWith("PRIMARY-3", ReadRow(buffer, 2));
    }

    [Fact]
    public void VtPipeline_SplitUtf8WideCjkAndEmoji_DecodeAcrossChunkBoundaries()
    {
        using var buffer = new TerminalScreenBuffer(columns: 7, rows: 3);
        var parser = new VtTerminalParser(buffer);

        byte[] payload = Encoding.UTF8.GetBytes("AB中文🚀Z");
        for (int i = 0; i < payload.Length; i++)
        {
            parser.Feed(payload.AsSpan(i, 1));
        }

        ReadOnlySpan<TerminalCell> row0 = buffer.GetViewportRowSpan(0);
        Assert.Equal('A', row0[0].Rune);
        Assert.Equal('B', row0[1].Rune);
        Assert.Equal('中', row0[2].Rune);
        Assert.Equal(2, row0[2].Width);
        Assert.True(row0[3].Attributes.HasFlag(CellAttributes.WideContinuation));
        Assert.Equal('文', row0[4].Rune);
        Assert.Equal(2, row0[4].Width);
        Assert.True(row0[5].Attributes.HasFlag(CellAttributes.WideContinuation));

        // Only 1 column left on row 0, so wide emoji wraps to row 1
        ReadOnlySpan<TerminalCell> row1 = buffer.GetViewportRowSpan(1);
        Assert.Equal(0x1F680, row1[0].Rune);
        Assert.Equal(2, row1[0].Width);
        Assert.True(row1[1].Attributes.HasFlag(CellAttributes.WideContinuation));
        Assert.Equal('Z', row1[2].Rune);
    }

    [Fact]
    public void VtPipeline_Osc0_2_7_8_RaiseEventsAndMarkHyperlinkCells()
    {
        using var buffer = new TerminalScreenBuffer(columns: 24, rows: 2);
        var parser = new VtTerminalParser(buffer);

        var titles = new List<string>();
        var cwds = new List<string>();
        var links = new List<TerminalHyperlink?>();
        parser.TitleChanged += t => titles.Add(t);
        parser.WorkingDirectoryChanged += c => cwds.Add(c);
        parser.HyperlinkChanged += l => links.Add(l);

        FeedUtf8(parser, "\x1b]0;WindowTitle\a\x1b]2;TabTitle\x1b\\");
        FeedUtf8(parser, "\x1b]7;file://devbox/home/user\a");
        FeedUtf8(parser, "\x1b]8;id=doc1;https://omnixterm.dev\aDocs\x1b]8;;\a Plain");

        Assert.Equal(["WindowTitle", "TabTitle"], titles);
        Assert.Equal(["file://devbox/home/user"], cwds);
        Assert.Equal(2, links.Count);
        Assert.Equal("https://omnixterm.dev", links[0]?.Uri);
        Assert.Null(links[1]);

        ReadOnlySpan<TerminalCell> row0 = buffer.GetViewportRowSpan(0);
        for (int i = 0; i < 4; i++)
        {
            Assert.True(row0[i].Attributes.HasFlag(CellAttributes.Hyperlink));
        }

        Assert.False(row0[5].Attributes.HasFlag(CellAttributes.Hyperlink));
    }

    [Fact]
    public void VtPipeline_EraseEntireAndScrollbackAndResize_MaintainConsistentState()
    {
        using var buffer = new TerminalScreenBuffer(columns: 8, rows: 3);
        var parser = new VtTerminalParser(buffer);

        long v0 = buffer.Version;
        FeedUtf8(parser, "0123456789AB\r\nCDEF\r\nGHIJ\r\nKLMN");
        Assert.True(buffer.Version > v0);
        Assert.True(buffer.ScrollbackLines > 0);

        FeedUtf8(parser, "\x1b[3J"); // ED 3 clears scrollback
        Assert.Equal(0, buffer.ScrollbackLines);

        buffer.Resize(columns: 4, rows: 4);
        Assert.Equal(4, buffer.Columns);
        Assert.Equal(4, buffer.Rows);
        Assert.Equal(4, buffer.TotalLines);

        // Verify alt screen resize does not throw or corrupt primary on exit
        FeedUtf8(parser, "\x1b[?1049hALT");
        buffer.Resize(columns: 12, rows: 5);
        FeedUtf8(parser, "\x1b[?1049l");
        Assert.Equal(12, buffer.Columns);
        Assert.Equal(5, buffer.Rows);
        Assert.False(buffer.IsAltScreen);
    }

    private static void FeedUtf8(ITerminalParser parser, string text)
    {
        parser.Feed(Encoding.UTF8.GetBytes(text));
    }

    private static string ReadRow(IScreenBuffer buffer, int viewportRow)
    {
        ReadOnlySpan<TerminalCell> cells = buffer.GetViewportRowSpan(viewportRow);
        var chars = new char[cells.Length];
        for (int i = 0; i < cells.Length; i++)
        {
            chars[i] = cells[i].Rune == 0 ? ' ' : (char)cells[i].Rune;
        }

        return new string(chars);
    }
}
