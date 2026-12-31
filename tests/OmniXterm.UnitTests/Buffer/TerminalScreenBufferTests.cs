using System.Text;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Buffer;
using OmniXterm.Terminal.Core.Parsing;
using Xunit;

namespace OmniXterm.UnitTests.Buffer;

public sealed class TerminalScreenBufferTests
{
    [Fact]
    public void PutAsciiRunAndDeferredAutoWrap_WrapOnlyOnNextPrintable()
    {
        using var buffer = new TerminalScreenBuffer(columns: 5, rows: 3);
        buffer.ClearDirtyFlags();

        buffer.PutAsciiRun("HELLO"u8);

        Assert.Equal(4, buffer.CursorX);
        Assert.Equal(0, buffer.CursorY);
        Assert.False(buffer.IsLineWrapped(0));
        Assert.True(buffer.IsRowDirty(0));
        Assert.False(buffer.IsRowDirty(1));

        buffer.PutAsciiRun("!"u8);

        Assert.Equal(1, buffer.CursorX);
        Assert.Equal(1, buffer.CursorY);
        Assert.True(buffer.IsLineWrapped(0));
        Assert.True(buffer.IsRowDirty(1));
        Assert.Equal("HELLO!", buffer.ExtractText(new TerminalSelection(new(0, 0), new(1, 1))));
    }

    [Fact]
    public void WideRunes_PlaceContinuationWrapAtEdgeAndCleanSplitOverwrites()
    {
        using var buffer = new TerminalScreenBuffer(columns: 5, rows: 3);
        int cjk = '中';

        buffer.PutAsciiRun("ABCD"u8);
        buffer.PutRune(cjk, 2);

        Assert.Equal(2, buffer.CursorX);
        Assert.Equal(1, buffer.CursorY);
        Assert.True(buffer.IsLineWrapped(0));

        ReadOnlySpan<TerminalCell> row1 = buffer.GetViewportRowSpan(1);
        Assert.Equal(cjk, row1[0].Rune);
        Assert.Equal(2, row1[0].Width);
        Assert.True(row1[1].Attributes.HasFlag(CellAttributes.WideContinuation));

        buffer.SetCursorPosition(1, 1);
        buffer.PutRune('X', 1);

        row1 = buffer.GetViewportRowSpan(1);
        Assert.Equal(' ', row1[0].Rune);
        Assert.Equal('X', row1[1].Rune);
        Assert.False(row1[1].Attributes.HasFlag(CellAttributes.WideContinuation));
    }

    [Fact]
    public void VtParserConventions_SentinelsAndEcma48C1ControlsWork()
    {
        using var buffer = new TerminalScreenBuffer(columns: 10, rows: 5);
        buffer.SetCursorPosition(3, 2);
        Assert.Equal(3, buffer.CursorX);
        Assert.Equal(2, buffer.CursorY);

        buffer.SetCursorPosition(-1, 4);
        Assert.Equal(3, buffer.CursorX);
        Assert.Equal(4, buffer.CursorY);

        buffer.SetCursorPosition(7, -1);
        Assert.Equal(7, buffer.CursorX);
        Assert.Equal(4, buffer.CursorY);

        buffer.SetCursorPosition(2, 0);
        buffer.ExecuteControl(VtControlBytes.Hts);
        buffer.SetCursorPosition(0, 0);
        buffer.ExecuteControl(VtControlBytes.Ht);
        Assert.Equal(2, buffer.CursorX);

        buffer.ExecuteControl(VtControlBytes.Ind);
        Assert.Equal(2, buffer.CursorX);
        Assert.Equal(1, buffer.CursorY);

        buffer.ExecuteControl(VtControlBytes.Nel);
        Assert.Equal(0, buffer.CursorX);
        Assert.Equal(2, buffer.CursorY);

        buffer.SetScrollRegion(1, 3);
        Assert.Equal(1, buffer.ScrollTop);
        Assert.Equal(3, buffer.ScrollBottom);
        Assert.Equal(0, buffer.CursorX);
        Assert.Equal(0, buffer.CursorY);

        buffer.SetCursorPosition(0, 1);
        buffer.PutAsciiRun("TOP"u8);
        buffer.SetCursorPosition(0, 1);
        buffer.ExecuteControl(VtControlBytes.Ri);

        Assert.Equal("   ", RowPrefix(buffer, 1, 3));
        Assert.Equal("TOP", RowPrefix(buffer, 2, 3));

        buffer.SetScrollRegion(-1, -1);
        Assert.Equal(0, buffer.ScrollTop);
        Assert.Equal(4, buffer.ScrollBottom);
    }

    [Fact]
    public void AlternateScreen_PreservesPrimaryContentScrollbackAndCursor()
    {
        using var buffer = new TerminalScreenBuffer(columns: 10, rows: 3);
        for (int i = 0; i < 5; i++)
        {
            buffer.PutAsciiRun(Encoding.ASCII.GetBytes($"P{i}"));
            buffer.ExecuteControl(VtControlBytes.Cr);
            buffer.ExecuteControl(VtControlBytes.Lf);
        }

        long primaryScrollback = buffer.ScrollbackLines;
        int primaryCursorY = buffer.CursorY;
        Assert.True(primaryScrollback > 0);

        buffer.SaveCursor();
        buffer.SetMode(TerminalModeFlags.AlternateScreen, true);
        Assert.True(buffer.IsAltScreen);
        Assert.Equal(0, buffer.ScrollbackLines);
        Assert.Equal(3, buffer.TotalLines);

        for (int i = 0; i < 6; i++)
        {
            buffer.PutAsciiRun(Encoding.ASCII.GetBytes($"ALT{i}"));
            buffer.ExecuteControl(VtControlBytes.Cr);
            buffer.ExecuteControl(VtControlBytes.Lf);
        }

        Assert.Equal(0, buffer.ScrollbackLines);

        buffer.SetMode(TerminalModeFlags.AlternateScreen, false);
        buffer.RestoreCursor();

        Assert.False(buffer.IsAltScreen);
        Assert.Equal(primaryScrollback, buffer.ScrollbackLines);
        Assert.Equal(primaryCursorY, buffer.CursorY);
        Assert.Equal("P0", buffer.ExtractText(new TerminalSelection(new(0, 0), new(0, 2))));
    }

    [Fact]
    public void EraseInsertDeleteAndBce_MutateCellsCorrectly()
    {
        using var buffer = new TerminalScreenBuffer(columns: 8, rows: 4);
        uint bg = new TerminalColor(12, 34, 56).ToRgba();
        buffer.PutAsciiRun("ABCDEFGH"u8);

        buffer.SetStyle(new TerminalCellStyle(0u, bg, CellAttributes.None));
        buffer.SetCursorPosition(2, 0);
        buffer.EraseCharacters(2);

        ReadOnlySpan<TerminalCell> row0 = buffer.GetViewportRowSpan(0);
        Assert.Equal("AB  EFGH", RowPrefix(buffer, 0, 8));
        Assert.Equal(bg, row0[2].BackgroundRgba);
        Assert.Equal(bg, row0[3].BackgroundRgba);

        buffer.SetCursorPosition(2, 0);
        buffer.DeleteCharacters(2);
        Assert.Equal("ABEFGH  ", RowPrefix(buffer, 0, 8));

        buffer.SetCursorPosition(2, 0);
        buffer.InsertCharacters(2);
        Assert.Equal("AB  EFGH", RowPrefix(buffer, 0, 8));

        buffer.SetCursorPosition(0, 1);
        buffer.PutAsciiRun("ROW1"u8);
        buffer.SetCursorPosition(0, 0);
        buffer.InsertLines(1);
        Assert.Equal("        ", RowPrefix(buffer, 0, 8));
        Assert.Equal("AB  EFGH", RowPrefix(buffer, 1, 8));
        Assert.Equal("ROW1    ", RowPrefix(buffer, 2, 8));

        buffer.SetCursorPosition(0, 0);
        buffer.DeleteLines(1);
        Assert.Equal("AB  EFGH", RowPrefix(buffer, 0, 8));
    }

    [Fact]
    public void Resize_ReflowsPrimaryWrappedLinesAndPreservesCursor()
    {
        using var buffer = new TerminalScreenBuffer(columns: 10, rows: 4);
        buffer.PutAsciiRun("0123456789ABCD"u8);

        Assert.Equal(4, buffer.CursorX);
        Assert.Equal(1, buffer.CursorY);
        Assert.True(buffer.IsLineWrapped(0));

        buffer.Resize(columns: 5, rows: 4);

        Assert.Equal(5, buffer.Columns);
        Assert.Equal("01234", RowPrefix(buffer, 0, 5));
        Assert.Equal("56789", RowPrefix(buffer, 1, 5));
        Assert.Equal("ABCD ", RowPrefix(buffer, 2, 5));
        Assert.True(buffer.IsLineWrapped(0));
        Assert.True(buffer.IsLineWrapped(1));
        Assert.False(buffer.IsLineWrapped(2));
        Assert.Equal(4, buffer.CursorX);
        Assert.Equal(2, buffer.CursorY);

        buffer.Resize(columns: 20, rows: 4);
        Assert.Equal("0123456789ABCD", RowPrefix(buffer, 0, 14));
        Assert.False(buffer.IsLineWrapped(0));
        Assert.Equal(14, buffer.CursorX);
        Assert.Equal(0, buffer.CursorY);
    }

    [Fact]
    public void ExtractText_SupportsStreamLineBlockAndWordModes()
    {
        using var buffer = new TerminalScreenBuffer(columns: 20, rows: 4);
        buffer.PutAsciiRun("alpha beta gamma"u8);
        buffer.ExecuteControl(VtControlBytes.Cr);
        buffer.ExecuteControl(VtControlBytes.Lf);
        buffer.PutAsciiRun("12345 67890"u8);

        Assert.Equal("beta", buffer.ExtractText(new TerminalSelection(new(0, 6), new(0, 10), SelectionMode.Stream)));
        Assert.Equal("beta", buffer.ExtractText(new TerminalSelection(new(0, 7), new(0, 7), SelectionMode.Word)));
        Assert.Equal("alpha beta gamma\n12345 67890", buffer.ExtractText(new TerminalSelection(new(0, 0), new(1, 0), SelectionMode.Line)));
        Assert.Equal("alpha\n12345", buffer.ExtractText(new TerminalSelection(new(0, 0), new(1, 5), SelectionMode.Block)));
    }

    [Fact]
    public void HyperlinkAttributePersistsAcrossStyleChangesUntilCleared()
    {
        using var buffer = new TerminalScreenBuffer(columns: 20, rows: 2);
        buffer.SetHyperlink(new TerminalHyperlink("id1", "https://example.com"));
        buffer.SetStyle(new TerminalCellStyle(new TerminalColor(1, 2, 3).ToRgba(), 0u, CellAttributes.Underline));
        buffer.PutAsciiRun("link"u8);

        buffer.SetHyperlink(null);
        buffer.PutAsciiRun("plain"u8);

        ReadOnlySpan<TerminalCell> row = buffer.GetViewportRowSpan(0);
        Assert.True(row[0].Attributes.HasFlag(CellAttributes.Hyperlink));
        Assert.True(row[0].Attributes.HasFlag(CellAttributes.Underline));
        Assert.False(row[4].Attributes.HasFlag(CellAttributes.Hyperlink));
    }

    private static string RowPrefix(TerminalScreenBuffer buffer, int row, int length)
    {
        ReadOnlySpan<TerminalCell> cells = buffer.GetViewportRowSpan(row);
        var chars = new char[length];
        for (int i = 0; i < length; i++)
        {
            chars[i] = (char)cells[i].Rune;
        }

        return new string(chars);
    }
}
