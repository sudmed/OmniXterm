namespace OmniXterm.Contracts;

public readonly record struct TerminalSize(int Columns, int Rows)
{
    public static TerminalSize Default => new(120, 30);

    public bool IsValid => Columns > 0 && Rows > 0;
}
