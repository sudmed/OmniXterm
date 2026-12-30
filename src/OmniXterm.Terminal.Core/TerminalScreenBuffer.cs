using OmniXterm.Contracts;

namespace OmniXterm.Terminal.Core;

public sealed class TerminalScreenBuffer : ITerminalBuffer
{
    private char[][] _rows;

    public TerminalScreenBuffer(TerminalSize initialSize)
    {
        ValidateSize(initialSize);
        Size = initialSize;
        _rows = AllocateGrid(initialSize);
    }

    public TerminalSize Size { get; private set; }

    public int CursorColumn { get; private set; }

    public int CursorRow { get; private set; }

    public void Resize(TerminalSize newSize)
    {
        ValidateSize(newSize);
        char[][] nextGrid = AllocateGrid(newSize);
        int rowsToCopy = Math.Min(Size.Rows, newSize.Rows);
        int colsToCopy = Math.Min(Size.Columns, newSize.Columns);

        for (int row = 0; row < rowsToCopy; row++)
        {
            Array.Copy(_rows[row], nextGrid[row], colsToCopy);
        }

        _rows = nextGrid;
        Size = newSize;
        CursorColumn = Math.Clamp(CursorColumn, 0, newSize.Columns - 1);
        CursorRow = Math.Clamp(CursorRow, 0, newSize.Rows - 1);
    }

    public void Write(ReadOnlySpan<char> text)
    {
        foreach (char ch in text)
        {
            WriteChar(ch);
        }
    }

    public string GetRowText(int row)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(row);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(row, Size.Rows);
        return new string(_rows[row]).TrimEnd();
    }

    private void WriteChar(char ch)
    {
        if (ch == '\r')
        {
            CursorColumn = 0;
            return;
        }

        if (ch == '\n')
        {
            AdvanceLine();
            return;
        }

        _rows[CursorRow][CursorColumn] = ch;
        CursorColumn++;
        if (CursorColumn >= Size.Columns)
        {
            CursorColumn = 0;
            AdvanceLine();
        }
    }

    private void AdvanceLine()
    {
        if (CursorRow + 1 < Size.Rows)
        {
            CursorRow++;
            return;
        }

        for (int row = 1; row < Size.Rows; row++)
        {
            _rows[row - 1] = _rows[row];
        }

        _rows[Size.Rows - 1] = CreateBlankRow(Size.Columns);
    }

    private static void ValidateSize(TerminalSize size)
    {
        if (!size.IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(size), "Terminal size must have positive columns and rows.");
        }
    }

    private static char[][] AllocateGrid(TerminalSize size)
    {
        char[][] grid = new char[size.Rows][];
        for (int row = 0; row < size.Rows; row++)
        {
            grid[row] = CreateBlankRow(size.Columns);
        }

        return grid;
    }

    private static char[] CreateBlankRow(int columns)
    {
        char[] row = new char[columns];
        Array.Fill(row, ' ');
        return row;
    }
}
