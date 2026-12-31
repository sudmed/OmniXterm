using System.Text.RegularExpressions;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Search;

namespace OmniXterm.Terminal.Core.Highlighting;

internal sealed class CompiledHighlightRule
{
    private CompiledHighlightRule(HighlightRule rule, Regex regex)
    {
        Rule = rule;
        Regex = regex;
    }

    public HighlightRule Rule { get; }

    public Regex Regex { get; }

    public static bool TryCompile(
        HighlightRule rule,
        TimeSpan matchTimeout,
        out CompiledHighlightRule? compiled)
    {
        if (!rule.IsEnabled || string.IsNullOrWhiteSpace(rule.Pattern))
        {
            compiled = null;
            return false;
        }

        if (!TerminalSearchEngine.TryCreateSafeRegex(rule.Pattern, rule.CaseSensitive, matchTimeout, out Regex? regex) ||
            regex is null)
        {
            compiled = null;
            return false;
        }

        compiled = new CompiledHighlightRule(rule, regex);
        return true;
    }
}
