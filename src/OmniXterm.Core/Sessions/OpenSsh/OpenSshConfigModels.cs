namespace OmniXterm.Core.Sessions.OpenSsh;

internal sealed record OpenSshDirective(
    string Keyword,
    string Value,
    string SourceFile,
    int LineNumber);

internal sealed record OpenSshMatchClause(
    string Criterion,
    bool IsNegated,
    IReadOnlyList<string> Patterns);

internal sealed record OpenSshBlockCondition(
    bool IsUnconditional,
    bool IsDisabled,
    IReadOnlyList<string>? HostPatterns,
    IReadOnlyList<OpenSshMatchClause>? MatchClauses,
    OpenSshBlockCondition? ParentCondition = null)
{
    public static OpenSshBlockCondition Unconditional { get; } = new(true, false, null, null);
}

internal sealed class OpenSshConfigBlock
{
    public OpenSshConfigBlock(OpenSshBlockCondition condition)
    {
        Condition = condition;
    }

    public OpenSshBlockCondition Condition { get; }

    public List<OpenSshDirective> Directives { get; } = [];
}
