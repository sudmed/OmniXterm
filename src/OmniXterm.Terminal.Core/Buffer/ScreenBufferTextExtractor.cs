using System.Text;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Scrollback;

namespace OmniXterm.Terminal.Core.Buffer;

internal static class ScreenBufferTextExtractor
{
    public static string Extract(TerminalScreenBuffer buffer, TerminalSelection selection)
    {
        if (buffer.TotalLines <= 0 || selection.IsEmpty)
        {
            return string.Empty;
        }

        return selection.Mode switch
        {
            SelectionMode.Stream => ExtractStream(buffer, selection),
            SelectionMode.Line => ExtractLines(buffer, selection),
            SelectionMode.Block => ExtractBlock(buffer, selection),
            SelectionMode.Word => ExtractWord(buffer, selection),
            _ => ExtractStream(buffer, selection),
        };
    }

    private static string ExtractStream(TerminalScreenBuffer buffer, TerminalSelection selection)
    {
        (TerminalPoint start, TerminalPoint end) = NormalizePoints(selection.Anchor, selection.Active, buffer.TotalLines);
        var sb = new StringBuilder();

        for (long line = start.AbsoluteLine; line <= end.AbsoluteLine; line++)
        {
            ReadOnlySpan<TerminalCell> cells = buffer.GetLineSpan(line);
            int trimmed = ScrollbackLine.GetTrimmedLength(cells);
            int fromCol = line == start.AbsoluteLine ? Math.Max(0, start.Column) : 0;
            int toCol = line == end.AbsoluteLine ? Math.Min(trimmed, Math.Max(0, end.Column)) : trimmed;

            AppendCells(sb, cells, fromCol, toCol);

            if (line < end.AbsoluteLine && !buffer.IsLineWrapped(line))
            {
                sb.Append('\n');
            }
        }

        return sb.ToString();
    }

    private static string ExtractLines(TerminalScreenBuffer buffer, TerminalSelection selection)
    {
        long minLine = Math.Clamp(Math.Min(selection.Anchor.AbsoluteLine, selection.Active.AbsoluteLine), 0, buffer.TotalLines - 1);
        long maxLine = Math.Clamp(Math.Max(selection.Anchor.AbsoluteLine, selection.Active.AbsoluteLine), 0, buffer.TotalLines - 1);
        var sb = new StringBuilder();

        for (long line = minLine; line <= maxLine; line++)
        {
            ReadOnlySpan<TerminalCell> cells = buffer.GetLineSpan(line);
            int trimmed = ScrollbackLine.GetTrimmedLength(cells);
            AppendCells(sb, cells, 0, trimmed);

            if (line < maxLine && !buffer.IsLineWrapped(line))
            {
                sb.Append('\n');
            }
        }

        return sb.ToString();
    }

    private static string ExtractBlock(TerminalScreenBuffer buffer, TerminalSelection selection)
    {
        long minLine = Math.Clamp(Math.Min(selection.Anchor.AbsoluteLine, selection.Active.AbsoluteLine), 0, buffer.TotalLines - 1);
        long maxLine = Math.Clamp(Math.Max(selection.Anchor.AbsoluteLine, selection.Active.AbsoluteLine), 0, buffer.TotalLines - 1);
        int minCol = Math.Max(0, Math.Min(selection.Anchor.Column, selection.Active.Column));
        int maxCol = Math.Max(0, Math.Max(selection.Anchor.Column, selection.Active.Column));

        var sb = new StringBuilder();
        for (long line = minLine; line <= maxLine; line++)
        {
            ReadOnlySpan<TerminalCell> cells = buffer.GetLineSpan(line);
            int clampedEnd = Math.Min(cells.Length, maxCol);
            int trimmedEnd = clampedEnd;
            while (trimmedEnd > minCol && cells[trimmedEnd - 1].IsEmpty)
            {
                trimmedEnd--;
            }

            AppendCells(sb, cells, minCol, trimmedEnd);

            if (line < maxLine)
            {
                sb.Append('\n');
            }
        }

        return sb.ToString();
    }

    private static string ExtractWord(TerminalScreenBuffer buffer, TerminalSelection selection)
    {
        long line = Math.Clamp(selection.Active.AbsoluteLine, 0, buffer.TotalLines - 1);
        ReadOnlySpan<TerminalCell> cells = buffer.GetLineSpan(line);
        int trimmed = ScrollbackLine.GetTrimmedLength(cells);
        if (trimmed == 0)
        {
            return string.Empty;
        }

        int col = Math.Clamp(selection.Active.Column, 0, trimmed - 1);
        if ((cells[col].Attributes & CellAttributes.WideContinuation) != 0 && col > 0)
        {
            col--;
        }

        bool targetIsWord = IsWordRune(cells[col].Rune);
        int start = col;
        while (start > 0 && IsMatchingWordClass(cells, start - 1, targetIsWord))
        {
            start--;
        }

        int end = col + 1;
        while (end < trimmed && IsMatchingWordClass(cells, end, targetIsWord))
        {
            end++;
        }

        var sb = new StringBuilder();
        AppendCells(sb, cells, start, end);
        return sb.ToString();
    }

    private static bool IsMatchingWordClass(ReadOnlySpan<TerminalCell> cells, int col, bool targetIsWord)
    {
        if ((cells[col].Attributes & CellAttributes.WideContinuation) != 0)
        {
            return true;
        }

        return IsWordRune(cells[col].Rune) == targetIsWord;
    }

    private static bool IsWordRune(int rune)
    {
        if (rune <= 0 || rune == ' ')
        {
            return false;
        }

        if (rune <= 0xFFFF && !char.IsSurrogate((char)rune))
        {
            char ch = (char)rune;
            return char.IsLetterOrDigit(ch) || ch == '_';
        }

        return Rune.TryCreate(rune, out Rune scalar) && Rune.IsLetterOrDigit(scalar);
    }

    private static (TerminalPoint Start, TerminalPoint End) NormalizePoints(
        TerminalPoint anchor,
        TerminalPoint active,
        long totalLines)
    {
        TerminalPoint clampedAnchor = new(
            Math.Clamp(anchor.AbsoluteLine, 0, totalLines - 1),
            Math.Max(0, anchor.Column));
        TerminalPoint clampedActive = new(
            Math.Clamp(active.AbsoluteLine, 0, totalLines - 1),
            Math.Max(0, active.Column));

        bool anchorBeforeActive =
            clampedAnchor.AbsoluteLine < clampedActive.AbsoluteLine ||
            (clampedAnchor.AbsoluteLine == clampedActive.AbsoluteLine && clampedAnchor.Column <= clampedActive.Column);

        return anchorBeforeActive ? (clampedAnchor, clampedActive) : (clampedActive, clampedAnchor);
    }

    private static void AppendCells(StringBuilder sb, ReadOnlySpan<TerminalCell> cells, int startCol, int endCol)
    {
        int clampedStart = Math.Clamp(startCol, 0, cells.Length);
        int clampedEnd = Math.Clamp(endCol, clampedStart, cells.Length);

        for (int col = clampedStart; col < clampedEnd; col++)
        {
            TerminalCell cell = cells[col];
            if ((cell.Attributes & CellAttributes.WideContinuation) != 0 || cell.Width == 0)
            {
                continue;
            }

            if (cell.Rune <= 0)
            {
                sb.Append(' ');
            }
            else if (cell.Rune <= 0xFFFF && !char.IsSurrogate((char)cell.Rune))
            {
                sb.Append((char)cell.Rune);
            }
            else if (Rune.TryCreate(cell.Rune, out Rune scalar))
            {
                sb.Append(scalar.ToString());
            }
            else
            {
                sb.Append('\uFFFD');
            }
        }
    }
}
