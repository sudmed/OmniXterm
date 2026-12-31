using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Terminal.Core.Scrollback;

internal readonly record struct ScrollbackLine(TerminalCell[] Cells, bool IsWrapped)
{
    public static ScrollbackLine Empty => new([], false);

    public static ScrollbackLine FromSpan(ReadOnlySpan<TerminalCell> cells, bool isWrapped)
    {
        int trimmedLength = GetTrimmedLength(cells);
        if (trimmedLength == 0)
        {
            return new ScrollbackLine([], isWrapped);
        }

        var copy = new TerminalCell[trimmedLength];
        cells[..trimmedLength].CopyTo(copy);
        return new ScrollbackLine(copy, isWrapped);
    }

    public static int GetTrimmedLength(ReadOnlySpan<TerminalCell> cells)
    {
        int end = cells.Length;
        while (end > 0 && cells[end - 1].IsEmpty)
        {
            end--;
        }

        return end;
    }
}
