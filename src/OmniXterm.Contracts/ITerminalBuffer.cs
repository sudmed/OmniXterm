namespace OmniXterm.Contracts;

public interface ITerminalBuffer
{
    TerminalSize Size { get; }

    int CursorColumn { get; }

    int CursorRow { get; }

    void Resize(TerminalSize newSize);

    void Write(ReadOnlySpan<char> text);

    string GetRowText(int row);
}
