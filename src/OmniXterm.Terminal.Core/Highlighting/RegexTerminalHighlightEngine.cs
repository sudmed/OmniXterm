using System.Text;
using System.Text.RegularExpressions;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Terminal.Core.Highlighting;

public sealed class RegexTerminalHighlightEngine : ITerminalHighlightEngine
{
    public static readonly TimeSpan DefaultMatchTimeout = TimeSpan.FromMilliseconds(50);

    private readonly TimeSpan _matchTimeout;
    private readonly Lock _syncRoot = new();

    private HighlightRule[] _configuredRules = [];
    private CompiledHighlightRule[] _compiledRules = [];
    private string[] _invalidRuleNames = [];

    public RegexTerminalHighlightEngine(
        HighlightProfile initialProfiles = HighlightProfile.None,
        TimeSpan? matchTimeout = null)
    {
        TimeSpan timeout = matchTimeout ?? DefaultMatchTimeout;
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(matchTimeout), "Match timeout must be positive.");
        }

        _matchTimeout = timeout;

        if (initialProfiles != HighlightProfile.None)
        {
            SetRules(BuiltInHighlightRules.GetRules(initialProfiles));
        }
    }

    public IReadOnlyList<HighlightRule> Rules
    {
        get
        {
            lock (_syncRoot)
            {
                return _configuredRules;
            }
        }
    }

    public IReadOnlyList<string> InvalidRuleNames
    {
        get
        {
            lock (_syncRoot)
            {
                return _invalidRuleNames;
            }
        }
    }

    public void SetRules(IReadOnlyList<HighlightRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        var configured = new HighlightRule[rules.Count];
        var compiled = new List<CompiledHighlightRule>(rules.Count);
        var invalid = new List<string>();

        for (int i = 0; i < rules.Count; i++)
        {
            HighlightRule rule = rules[i];
            configured[i] = rule;

            if (!rule.IsEnabled)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(rule.Pattern))
            {
                invalid.Add(rule.Name);
                continue;
            }

            if (CompiledHighlightRule.TryCompile(rule, _matchTimeout, out CompiledHighlightRule? compiledRule) &&
                compiledRule is not null)
            {
                compiled.Add(compiledRule);
            }
            else
            {
                invalid.Add(rule.Name);
            }
        }

        compiled.Sort(static (left, right) => left.Rule.Priority.CompareTo(right.Rule.Priority));

        lock (_syncRoot)
        {
            _configuredRules = configured;
            _compiledRules = compiled.ToArray();
            _invalidRuleNames = invalid.ToArray();
        }
    }

    public IReadOnlyList<HighlightRule> GetBuiltInRules(HighlightProfile profiles)
    {
        return BuiltInHighlightRules.GetRules(profiles);
    }

    public int MatchSpans(ReadOnlySpan<char> lineText, Span<TerminalHighlightSpan> destination)
    {
        if (lineText.IsEmpty || destination.IsEmpty)
        {
            return 0;
        }

        CompiledHighlightRule[] snapshot = GetCompiledSnapshot();
        int count = 0;

        for (int i = snapshot.Length - 1; i >= 0 && count < destination.Length; i--)
        {
            count = CollectRuleSpans(snapshot[i], lineText, destination, count);
        }

        if (count > 1)
        {
            destination[..count].Sort(CompareHighlightSpans);
        }

        return count;
    }

    public void ApplyHighlights(ReadOnlySpan<char> lineText, Span<TerminalCell> targetCells)
    {
        if (lineText.IsEmpty || targetCells.IsEmpty)
        {
            return;
        }

        CompiledHighlightRule[] snapshot = GetCompiledSnapshot();
        if (snapshot.Length == 0)
        {
            return;
        }

        int[] charToCell = BuildCharToCellMap(lineText.Length, targetCells);

        for (int i = 0; i < snapshot.Length; i++)
        {
            _ = ApplySingleRule(snapshot[i], lineText, targetCells, charToCell);
        }
    }

    private CompiledHighlightRule[] GetCompiledSnapshot()
    {
        lock (_syncRoot)
        {
            return _compiledRules;
        }
    }

    private static int CollectRuleSpans(
        CompiledHighlightRule compiled,
        ReadOnlySpan<char> lineText,
        Span<TerminalHighlightSpan> destination,
        int currentCount)
    {
        HighlightRule rule = compiled.Rule;
        try
        {
            foreach (ValueMatch match in compiled.Regex.EnumerateMatches(lineText))
            {
                if (currentCount >= destination.Length)
                {
                    break;
                }

                if (match.Length <= 0)
                {
                    continue;
                }

                destination[currentCount++] = new TerminalHighlightSpan(
                    match.Index,
                    match.Length,
                    rule.ForegroundRgba,
                    rule.BackgroundRgba,
                    rule.ExtraAttributes,
                    rule.Priority);
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return currentCount;
        }

        return currentCount;
    }

    private static bool ApplySingleRule(
        CompiledHighlightRule compiled,
        ReadOnlySpan<char> lineText,
        Span<TerminalCell> targetCells,
        int[] charToCell)
    {
        HighlightRule rule = compiled.Rule;
        try
        {
            foreach (ValueMatch match in compiled.Regex.EnumerateMatches(lineText))
            {
                if (match.Length <= 0)
                {
                    continue;
                }

                ApplySpanToCells(match.Index, match.Length, rule, targetCells, charToCell);
            }

            return true;
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static void ApplySpanToCells(
        int charStart,
        int charLength,
        HighlightRule rule,
        Span<TerminalCell> targetCells,
        int[] charToCell)
    {
        int charEnd = Math.Min(charStart + charLength, charToCell.Length);
        int lastPaintedCell = -1;

        for (int ci = charStart; ci < charEnd; ci++)
        {
            int cellIdx = charToCell[ci];
            if (cellIdx < 0 || cellIdx >= targetCells.Length || cellIdx == lastPaintedCell)
            {
                continue;
            }

            PaintCell(ref targetCells[cellIdx], rule);
            lastPaintedCell = cellIdx;

            if (targetCells[cellIdx].Width == 2 && cellIdx + 1 < targetCells.Length &&
                (targetCells[cellIdx + 1].Attributes & CellAttributes.WideContinuation) != 0)
            {
                PaintCell(ref targetCells[cellIdx + 1], rule);
                lastPaintedCell = cellIdx + 1;
            }
        }
    }

    private static void PaintCell(ref TerminalCell cell, HighlightRule rule)
    {
        uint fg = rule.ForegroundRgba ?? cell.ForegroundRgba;
        uint bg = rule.BackgroundRgba ?? cell.BackgroundRgba;
        CellAttributes attrs = cell.Attributes | rule.ExtraAttributes;
        cell = cell with
        {
            ForegroundRgba = fg,
            BackgroundRgba = bg,
            Attributes = attrs,
        };
    }

    private static int[] BuildCharToCellMap(int textLength, ReadOnlySpan<TerminalCell> targetCells)
    {
        var map = new int[textLength];
        Array.Fill(map, -1);

        int charPos = 0;
        for (int col = 0; col < targetCells.Length && charPos < textLength; col++)
        {
            TerminalCell cell = targetCells[col];
            if ((cell.Attributes & CellAttributes.WideContinuation) != 0 || cell.Width == 0)
            {
                continue;
            }

            int utf16Len = cell.Rune > 0xFFFF && Rune.TryCreate(cell.Rune, out Rune scalar)
                ? scalar.Utf16SequenceLength
                : 1;

            for (int k = 0; k < utf16Len && charPos < textLength; k++)
            {
                map[charPos++] = col;
            }
        }

        return map;
    }

    private static int CompareHighlightSpans(TerminalHighlightSpan left, TerminalHighlightSpan right)
    {
        int startCmp = left.StartColumn.CompareTo(right.StartColumn);
        if (startCmp != 0)
        {
            return startCmp;
        }

        return right.Priority.CompareTo(left.Priority);
    }
}
