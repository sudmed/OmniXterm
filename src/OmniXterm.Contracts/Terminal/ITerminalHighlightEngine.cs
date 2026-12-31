namespace OmniXterm.Contracts.Terminal;

[Flags]
public enum HighlightProfile
{
    None = 0,
    LinuxSyslog = 1 << 0,
    NetworkAddresses = 1 << 1,
    Uuids = 1 << 2,
    HttpStatus = 1 << 3,
    LogLevels = 1 << 4,
    CiscoCli = 1 << 5,
    AllBuiltIn = LinuxSyslog | NetworkAddresses | Uuids | HttpStatus | LogLevels | CiscoCli,
}

public sealed record HighlightRule(
    string Name,
    string Pattern,
    uint? ForegroundRgba,
    uint? BackgroundRgba,
    CellAttributes ExtraAttributes,
    int Priority,
    bool CaseSensitive = false,
    bool IsEnabled = true);

public readonly record struct TerminalHighlightSpan(
    int StartColumn,
    int Length,
    uint? ForegroundRgba,
    uint? BackgroundRgba,
    CellAttributes ExtraAttributes,
    int Priority);

public interface ITerminalHighlightEngine
{
    IReadOnlyList<HighlightRule> Rules { get; }

    void SetRules(IReadOnlyList<HighlightRule> rules);

    IReadOnlyList<HighlightRule> GetBuiltInRules(HighlightProfile profiles);

    void ApplyHighlights(ReadOnlySpan<char> lineText, Span<TerminalCell> targetCells);

    int MatchSpans(ReadOnlySpan<char> lineText, Span<TerminalHighlightSpan> destination);
}
