using OmniXterm.Contracts.Config;

namespace OmniXterm.Core.Config;

public sealed class AppDataPathResolver : IAppDataPathResolver
{
    private const string AppFolderName = "OmniXterm";
    private const string PortableDataFolderName = "data";
    private const string SessionsFileName = "sessions.yaml";
    private const string VaultFileName = "vault.oxv";

    private readonly string _baseDirectory;
    private readonly string? _roamingAppDataOverride;
    private readonly string? _localAppDataOverride;

    public AppDataPathResolver()
        : this(AppContext.BaseDirectory)
    {
    }

    public AppDataPathResolver(
        string baseDirectory,
        string? roamingAppDataDirectory = null,
        string? localAppDataDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);

        _baseDirectory = Path.GetFullPath(baseDirectory);
        _roamingAppDataOverride = string.IsNullOrWhiteSpace(roamingAppDataDirectory)
            ? null
            : Path.GetFullPath(roamingAppDataDirectory);
        _localAppDataOverride = string.IsNullOrWhiteSpace(localAppDataDirectory)
            ? null
            : Path.GetFullPath(localAppDataDirectory);
    }

    public bool IsPortableMode =>
        File.Exists(Path.Combine(_baseDirectory, IAppDataPathResolver.PortableMarkerFileName));

    public AppDataPaths Resolve()
    {
        bool isPortable = IsPortableMode;
        if (isPortable)
        {
            string dataDir = Path.Combine(_baseDirectory, PortableDataFolderName);
            return new AppDataPaths(
                IsPortable: true,
                BaseDirectory: _baseDirectory,
                ConfigDirectory: dataDir,
                VaultFilePath: Path.Combine(dataDir, VaultFileName),
                SessionsFilePath: Path.Combine(dataDir, SessionsFileName),
                LogsDirectory: Path.Combine(dataDir, "logs"),
                TempDirectory: Path.Combine(dataDir, "temp"),
                CacheDirectory: Path.Combine(dataDir, "cache"));
        }

        string roamingRoot = ResolveRoamingRoot();
        string localRoot = ResolveLocalRoot(roamingRoot);
        string configDir = Path.Combine(roamingRoot, AppFolderName);
        string localDir = Path.Combine(localRoot, AppFolderName);

        return new AppDataPaths(
            IsPortable: false,
            BaseDirectory: _baseDirectory,
            ConfigDirectory: configDir,
            VaultFilePath: Path.Combine(configDir, VaultFileName),
            SessionsFilePath: Path.Combine(configDir, SessionsFileName),
            LogsDirectory: Path.Combine(localDir, "logs"),
            TempDirectory: Path.Combine(localDir, "temp"),
            CacheDirectory: Path.Combine(localDir, "cache"));
    }

    public string GetConfigFilePath(string fileName) =>
        CombineSafeChildPath(Resolve().ConfigDirectory, fileName, nameof(fileName));

    public string GetLogFilePath(string fileName) =>
        CombineSafeChildPath(Resolve().LogsDirectory, fileName, nameof(fileName));

    public string GetTempPath(string relativePath) =>
        CombineSafeChildPath(Resolve().TempDirectory, relativePath, nameof(relativePath));

    private string ResolveRoamingRoot()
    {
        if (_roamingAppDataOverride is not null)
        {
            return _roamingAppDataOverride;
        }

        string folder = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(folder))
        {
            return Path.GetFullPath(folder);
        }

        return Path.Combine(_baseDirectory, "appdata", "roaming");
    }

    private string ResolveLocalRoot(string roamingFallback)
    {
        if (_localAppDataOverride is not null)
        {
            return _localAppDataOverride;
        }

        string folder = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrWhiteSpace(folder)
            ? roamingFallback
            : Path.GetFullPath(folder);
    }

    private static string CombineSafeChildPath(string rootDirectory, string relativePath, string paramName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath, paramName);

        if (Path.IsPathRooted(relativePath))
        {
            throw new ArgumentException("Path must be relative.", paramName);
        }

        string fullRoot = Path.GetFullPath(rootDirectory);
        string combined = Path.GetFullPath(Path.Combine(fullRoot, relativePath));
        string rootWithSeparator = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;

        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!combined.StartsWith(rootWithSeparator, comparison))
        {
            throw new ArgumentException("Relative path escapes the target directory.", paramName);
        }

        return combined;
    }
}
