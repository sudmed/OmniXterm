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

public interface ISessionImportService
{
    IReadOnlyList<ISessionImporter> Importers { get; }

    ISessionImporter? FindByExtension(string fileNameOrExtension);

    ISessionImporter? FindByFormatName(string formatName);

    Task<ImportResult> ImportAsync(
        Stream input,
        string sourceName,
        string? formatName = null,
        CancellationToken ct = default);

    Task<ImportResult> ImportFileAsync(
        string filePath,
        string? formatName = null,
        CancellationToken ct = default);
}

public sealed record TrustedProxyCommandEntry(
    string Sha256Hash,
    string CommandTemplate,
    DateTimeOffset ApprovedAtUtc,
    string? HostPattern = null);

public interface IProxyCommandTrustStore
{
    string ComputeCommandHash(string commandTemplate);

    Task<bool> IsTrustedAsync(string commandTemplate, CancellationToken ct = default);

    Task TrustAsync(string commandTemplate, string? hostPattern = null, CancellationToken ct = default);

    Task RevokeAsync(string commandTemplate, CancellationToken ct = default);

    Task<IReadOnlyList<TrustedProxyCommandEntry>> ListTrustedAsync(CancellationToken ct = default);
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
