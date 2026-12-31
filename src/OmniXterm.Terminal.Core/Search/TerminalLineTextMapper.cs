using System.Text;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Scrollback;

namespace OmniXterm.Terminal.Core.Search;

internal sealed class TerminalLineTextMapper
{
    private char[] _chars = new char[256];
    private int[] _charToColumn = new int[256];
    private byte[] _charToCellWidth = new byte[256];
    private int _length;

    public ReadOnlySpan<char> Text => _chars.AsSpan(0, _length);

    public int Length => _length;

    public void Populate(ReadOnlySpan<TerminalCell> cells)
    {
        int trimmed = ScrollbackLine.GetTrimmedLength(cells);
        EnsureCapacity(trimmed * 2);

        int charPos = 0;
        Span<char> runeChars = stackalloc char[2];

        for (int col = 0; col < trimmed; col++)
        {
            TerminalCell cell = cells[col];
            if ((cell.Attributes & CellAttributes.WideContinuation) != 0 || cell.Width == 0)
            {
                continue;
            }

            byte cellWidth = cell.Width == 0 ? (byte)1 : cell.Width;
            int rune = cell.Rune;

            if (rune <= 0)
            {
                WriteMappedChar(ref charPos, ' ', col, cellWidth);
            }
            else if (rune <= 0xFFFF && !char.IsSurrogate((char)rune))
            {
                WriteMappedChar(ref charPos, (char)rune, col, cellWidth);
            }
            else if (Rune.TryCreate(rune, out Rune scalar))
            {
                int written = scalar.EncodeToUtf16(runeChars);
                for (int j = 0; j < written; j++)
                {
                    WriteMappedChar(ref charPos, runeChars[j], col, cellWidth);
                }
            }
            else
            {
                WriteMappedChar(ref charPos, '\uFFFD', col, cellWidth);
            }
        }

        _length = charPos;
    }

    public (int StartColumn, int ColumnLength) MapMatchToColumns(int charStart, int charLength)
    {
        if (charLength <= 0 || charStart < 0 || charStart >= _length)
        {
            return (0, 0);
        }

        int lastCharIdx = Math.Min(_length - 1, charStart + charLength - 1);
        int startCol = _charToColumn[charStart];
        int endCol = _charToColumn[lastCharIdx] + _charToCellWidth[lastCharIdx];
        return (startCol, Math.Max(1, endCol - startCol));
    }

    private void WriteMappedChar(ref int charPos, char ch, int column, byte cellWidth)
    {
        if (charPos >= _chars.Length)
        {
            EnsureCapacity(_chars.Length * 2);
        }

        _chars[charPos] = ch;
        _charToColumn[charPos] = column;
        _charToCellWidth[charPos] = cellWidth;
        charPos++;
    }

    private void EnsureCapacity(int required)
    {
        if (required <= _chars.Length)
        {
            return;
        }

        int nextSize = Math.Max(required, _chars.Length * 2);
        Array.Resize(ref _chars, nextSize);
        Array.Resize(ref _charToColumn, nextSize);
        Array.Resize(ref _charToCellWidth, nextSize);
    }
}
