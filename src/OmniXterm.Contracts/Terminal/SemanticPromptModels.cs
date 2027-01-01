namespace OmniXterm.Contracts.Terminal;

public enum SemanticPromptMarkerKind
{
    PromptStart = 0,
    CommandStart = 1,
    CommandOutputStart = 2,
    CommandFinished = 3,
}

public readonly record struct SemanticPromptMarker(
    SemanticPromptMarkerKind Kind,
    int? ExitCode = null);

public sealed record SemanticCommandRecord(
    long PromptLine,
    long? CommandLine,
    long? OutputStartLine,
    int OutputStartColumn,
    long? OutputEndLine,
    int OutputEndColumn,
    int? ExitCode,
    bool IsCompleted);

public interface ISemanticPromptSink
{
    void RecordSemanticMarker(SemanticPromptMarker marker);
}
