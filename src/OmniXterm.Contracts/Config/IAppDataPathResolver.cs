namespace OmniXterm.Contracts.Config;

public sealed record AppDataPaths(
    bool IsPortable,
    string BaseDirectory,
    string ConfigDirectory,
    string VaultFilePath,
    string SessionsFilePath,
    string LogsDirectory,
    string TempDirectory,
    string CacheDirectory);

public interface IAppDataPathResolver
{
    const string PortableMarkerFileName = "portable.marker";

    bool IsPortableMode { get; }

    AppDataPaths Resolve();

    string GetConfigFilePath(string fileName);

    string GetLogFilePath(string fileName);

    string GetTempPath(string relativePath);
}
