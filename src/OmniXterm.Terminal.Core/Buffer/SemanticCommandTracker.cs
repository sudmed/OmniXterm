using System.Text;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Scrollback;

namespace OmniXterm.Terminal.Core.Buffer;

internal sealed class SemanticCommandTracker
{
    public const int MaxTrackedCommands = 1000;

    private readonly List<TrackedCommand> _completed = [];
    private TrackedCommand? _active;

    public void Record(SemanticPromptMarker marker, long monotonicLine, int column)
    {
        switch (marker.Kind)
        {
            case SemanticPromptMarkerKind.PromptStart:
                FinalizeActiveIfOutputStarted(monotonicLine, column, exitCode: null, isCompleted: false);
                _active = new TrackedCommand(monotonicLine);
                break;

            case SemanticPromptMarkerKind.CommandStart:
                _active ??= new TrackedCommand(monotonicLine);
                _active.CommandLine = monotonicLine;
                break;

            case SemanticPromptMarkerKind.CommandOutputStart:
                _active ??= new TrackedCommand(monotonicLine);
                _active.OutputStartLine = monotonicLine;
                _active.OutputStartColumn = Math.Max(0, column);
                break;

            case SemanticPromptMarkerKind.CommandFinished:
                FinalizeActiveIfOutputStarted(monotonicLine, column, marker.ExitCode, isCompleted: true);
                break;
        }
    }

    public void Clear()
    {
        _completed.Clear();
        _active = null;
    }

    public IReadOnlyList<SemanticCommandRecord> GetSnapshot(long totalEvicted, long totalLines)
    {
        var result = new List<SemanticCommandRecord>(_completed.Count + 1);
        foreach (TrackedCommand cmd in _completed)
        {
            if (TryProject(cmd, totalEvicted, totalLines, out SemanticCommandRecord? projected))
            {
                result.Add(projected!);
            }
        }

        if (_active is not null && TryProject(_active, totalEvicted, totalLines, out SemanticCommandRecord? activeProjected))
        {
            result.Add(activeProjected!);
        }

        return result;
    }

    public IReadOnlyList<string> GetLastCommandOutputs(
        TerminalScreenBuffer buffer,
        long totalEvicted,
        int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);

        long totalLines = buffer.TotalLines;
        if (totalLines <= 0)
        {
            return [];
        }

        long currentMonotonicLine = totalEvicted + buffer.ScrollbackLines + buffer.CursorY;
        var candidates = CollectOutputCandidates(totalEvicted, currentMonotonicLine, buffer.CursorX);
        if (candidates.Count == 0)
        {
            return [];
        }

        int startIdx = Math.Max(0, candidates.Count - count);
        var outputs = new List<string>(candidates.Count - startIdx);
        for (int i = startIdx; i < candidates.Count; i++)
        {
            outputs.Add(ExtractCommandOutput(buffer, candidates[i], totalEvicted, totalLines));
        }

        return outputs;
    }

    private void FinalizeActiveIfOutputStarted(
        long monotonicLine,
        int column,
        int? exitCode,
        bool isCompleted)
    {
        if (_active is null)
        {
            return;
        }

        TrackedCommand finished = _active;
        _active = null;

        if (!isCompleted && !finished.OutputStartLine.HasValue)
        {
            return;
        }

        finished.OutputEndLine = monotonicLine;
        finished.OutputEndColumn = Math.Max(0, column);
        finished.ExitCode = exitCode;
        finished.IsCompleted = isCompleted;
        _completed.Add(finished);

        if (_completed.Count > MaxTrackedCommands)
        {
            _completed.RemoveRange(0, _completed.Count - MaxTrackedCommands);
        }
    }

    private List<OutputRange> CollectOutputCandidates(
        long totalEvicted,
        long currentMonotonicLine,
        int currentCursorX)
    {
        var candidates = new List<OutputRange>(_completed.Count + 1);
        foreach (TrackedCommand cmd in _completed)
        {
            if (cmd.OutputStartLine.HasValue && cmd.OutputEndLine.HasValue && cmd.OutputEndLine.Value >= totalEvicted)
            {
                candidates.Add(new OutputRange(
                    cmd.OutputStartLine.Value,
                    cmd.OutputStartColumn,
                    cmd.OutputEndLine.Value,
                    cmd.OutputEndColumn));
            }
        }

        if (_active is { OutputStartLine: { } activeStart } &&
            (currentMonotonicLine > activeStart ||
             (currentMonotonicLine == activeStart && currentCursorX > _active.OutputStartColumn)))
        {
            candidates.Add(new OutputRange(
                activeStart,
                _active.OutputStartColumn,
                currentMonotonicLine,
                Math.Max(0, currentCursorX)));
        }

        return candidates;
    }

    private static string ExtractCommandOutput(
        TerminalScreenBuffer buffer,
        OutputRange range,
        long totalEvicted,
        long totalLines)
    {
        long startLine = Math.Max(0, range.StartMonotonicLine - totalEvicted);
        int startCol = range.StartMonotonicLine < totalEvicted ? 0 : range.StartColumn;
        long endLine = Math.Clamp(range.EndMonotonicLine - totalEvicted, 0, totalLines - 1);
        int endCol = range.EndColumn;

        if (startLine > endLine)
        {
            return string.Empty;
        }

        if (startLine == endLine)
        {
            return ExtractLineSlice(buffer.GetLineSpan(startLine), startCol, endCol);
        }

        if (startCol > 0 && IsSliceBlank(buffer.GetLineSpan(startLine), startCol))
        {
            startLine++;
            startCol = 0;
        }

        bool exclusiveEndLine = endCol == 0 && endLine > startLine;
        long lastLine = exclusiveEndLine ? endLine - 1 : endLine;
        return startLine > lastLine
            ? string.Empty
            : JoinLogicalLines(buffer, startLine, startCol, lastLine, endCol, exclusiveEndLine);
    }

    private static string JoinLogicalLines(
        TerminalScreenBuffer buffer,
        long startLine,
        int startCol,
        long lastLine,
        int endCol,
        bool exclusiveEndLine)
    {
        var sb = new StringBuilder();
        for (long line = startLine; line <= lastLine; line++)
        {
            ReadOnlySpan<TerminalCell> cells = buffer.GetLineSpan(line);
            int trimmed = ScrollbackLine.GetTrimmedLength(cells);
            int from = line == startLine ? startCol : 0;
            int to = (!exclusiveEndLine && line == lastLine) ? Math.Min(trimmed, endCol) : trimmed;

            AppendCells(sb, cells, from, to);

            if (line < lastLine && !buffer.IsLineWrapped(line))
            {
                sb.Append('\n');
            }
        }

        return sb.ToString();
    }

    private static bool IsSliceBlank(ReadOnlySpan<TerminalCell> cells, int startCol)
    {
        int trimmed = ScrollbackLine.GetTrimmedLength(cells);
        return startCol >= trimmed;
    }

    private static string ExtractLineSlice(ReadOnlySpan<TerminalCell> cells, int startCol, int endCol)
    {
        int trimmed = ScrollbackLine.GetTrimmedLength(cells);
        int from = Math.Clamp(startCol, 0, trimmed);
        int to = Math.Clamp(endCol, from, trimmed);
        var sb = new StringBuilder(Math.Max(0, to - from));
        AppendCells(sb, cells, from, to);
        return sb.ToString().TrimEnd(' ');
    }

    private static void AppendCells(StringBuilder sb, ReadOnlySpan<TerminalCell> cells, int startCol, int endCol)
    {
        int clampedStart = Math.Clamp(startCol, 0, cells.Length);
        int clampedEnd = Math.Clamp(endCol, clampedStart, cells.Length);
        for (int col = clampedStart; col < clampedEnd; col++)
        {
            TerminalCell cell = cells[col];
            if ((cell.Attributes & CellAttributes.WideContinuation) != 0 || cell.Width == 0)
            {
                continue;
            }

            if (cell.Rune <= 0)
            {
                sb.Append(' ');
            }
            else if (cell.Rune <= 0xFFFF && !char.IsSurrogate((char)cell.Rune))
            {
                sb.Append((char)cell.Rune);
            }
            else if (Rune.TryCreate(cell.Rune, out Rune scalar))
            {
                sb.Append(scalar.ToString());
            }
            else
            {
                sb.Append('\uFFFD');
            }
        }
    }

    private static bool TryProject(
        TrackedCommand cmd,
        long totalEvicted,
        long totalLines,
        out SemanticCommandRecord? projected)
    {
        long maxLine = Math.Max(0, totalLines - 1);
        long? endLine = cmd.OutputEndLine.HasValue
            ? cmd.OutputEndLine.Value - totalEvicted
            : null;
        if (endLine.HasValue && endLine.Value < 0)
        {
            projected = null;
            return false;
        }

        long promptLine = Math.Clamp(cmd.PromptLine - totalEvicted, 0, maxLine);
        long? commandLine = cmd.CommandLine.HasValue
            ? Math.Clamp(cmd.CommandLine.Value - totalEvicted, 0, maxLine)
            : null;
        long? outputStart = cmd.OutputStartLine.HasValue
            ? Math.Clamp(cmd.OutputStartLine.Value - totalEvicted, 0, maxLine)
            : null;
        long? clampedEnd = endLine.HasValue
            ? Math.Clamp(endLine.Value, 0, maxLine)
            : null;

        projected = new SemanticCommandRecord(
            promptLine,
            commandLine,
            outputStart,
            cmd.OutputStartColumn,
            clampedEnd,
            cmd.OutputEndColumn,
            cmd.ExitCode,
            cmd.IsCompleted);
        return true;
    }

    private readonly record struct OutputRange(
        long StartMonotonicLine,
        int StartColumn,
        long EndMonotonicLine,
        int EndColumn);

    private sealed class TrackedCommand(long promptLine)
    {
        public long PromptLine { get; } = promptLine;

        public long? CommandLine { get; set; }

        public long? OutputStartLine { get; set; }

        public int OutputStartColumn { get; set; }

        public long? OutputEndLine { get; set; }

        public int OutputEndColumn { get; set; }

        public int? ExitCode { get; set; }

        public bool IsCompleted { get; set; }
    }
}
