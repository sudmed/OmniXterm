namespace OmniXterm.Contracts.Sessions;

public sealed record ImportWarning(
    string Source,
    int? LineNumber,
    string Message);

public sealed record ImportResult(
    string FormatName,
    string SourceName,
    IReadOnlyList<SessionFolder> Folders,
    IReadOnlyList<SessionDefinition> Sessions,
    IReadOnlyList<ImportWarning> Warnings);

public interface ISessionImporter
{
    string FormatName { get; }

    IReadOnlyList<string> SupportedExtensions { get; }

    Task<ImportResult> ImportAsync(Stream input, string sourceName, CancellationToken ct = default);
}

public sealed record OpenSshConfigSnapshot(
    SessionFolder VirtualFolder,
    IReadOnlyList<SessionDefinition> Sessions,
    IReadOnlyList<ImportWarning> Warnings,
    DateTimeOffset LoadedAtUtc);

public interface IOpenSshConfigParser
{
    Task<OpenSshConfigSnapshot> ParseAsync(string configFilePath, CancellationToken ct = default);
}

public interface IOpenSshConfigWatcher : IDisposable
{
    string ConfigFilePath { get; }

    OpenSshConfigSnapshot Current { get; }

    bool IsWatching { get; }

    event Action<OpenSshConfigSnapshot>? ConfigReloaded;

    event Action<Exception>? WatchError;

    Task StartAsync(CancellationToken ct = default);

    Task ReloadAsync(CancellationToken ct = default);

    void Stop();
}
