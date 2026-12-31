namespace OmniXterm.Contracts.Terminal;

public sealed record SearchMatch(long AbsoluteLine, int StartColumn, int Length);

public sealed record TerminalSearchOptions(
    string Query,
    bool IsRegex = false,
    bool CaseSensitive = false,
    bool WholeWord = false,
    int MaxMatches = 10_000);

public enum SelectionMode
{
    Stream = 0,
    Word = 1,
    Line = 2,
    Block = 3,
}

public readonly record struct TerminalPoint(long AbsoluteLine, int Column);

public readonly record struct TerminalSelection(
    TerminalPoint Anchor,
    TerminalPoint Active,
    SelectionMode Mode = SelectionMode.Stream)
{
    public bool IsEmpty => Anchor == Active && Mode == SelectionMode.Stream;
}

public sealed record ScrollbackOptions(
    int HotRingCapacityLines = 10_000,
    int MaxTotalLines = 100_000,
    int SpillBlockLines = 256,
    bool EnableDiskSpill = true)
{
    public const int MinRecommendedLines = 10_000;

    public const int MaxSupportedLines = 1_000_000;
}
