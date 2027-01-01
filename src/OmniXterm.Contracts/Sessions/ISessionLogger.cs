namespace OmniXterm.Contracts.Sessions;

public enum SessionLogFormat
{
    PlainText = 0,
    RawAnsi = 1,
    Html = 2,
}

public sealed record SessionLogOptions(
    string OutputDirectory,
    SessionLogFormat Format = SessionLogFormat.PlainText,
    string FileNameTemplate = "{session}_{host}_{date}_{time}.log",
    bool RedactSecrets = true,
    bool AppendIfExists = false);

public sealed record SessionLogContext(
    string SessionName,
    string Host,
    DateTimeOffset StartedAtUtc)
{
    public string? Username { get; init; }

    public string? Protocol { get; init; }
}

public interface ISessionLogger : IAsyncDisposable
{
    string FilePath { get; }

    SessionLogFormat Format { get; }

    ValueTask WriteAsync(ReadOnlyMemory<byte> rawOutput, CancellationToken ct = default);

    ValueTask FlushAsync(CancellationToken ct = default);
}

public interface ISessionLoggerFactory
{
    string ResolveFilePath(SessionLogOptions options, SessionLogContext context);

    ISessionLogger Create(SessionLogOptions options, SessionLogContext context);
}
