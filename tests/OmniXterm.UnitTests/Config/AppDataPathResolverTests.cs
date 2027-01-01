using OmniXterm.Contracts.Config;
using OmniXterm.Core.Config;
using Xunit;

namespace OmniXterm.UnitTests.Config;

public sealed class AppDataPathResolverTests : IDisposable
{
    private readonly string _tempRoot;

    public AppDataPathResolverTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "OmniXterm_AppDataTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void PortableMarker_Switches_All_Paths_Under_Data_Directory()
    {
        string baseDir = Path.Combine(_tempRoot, "app");
        string roamingDir = Path.Combine(_tempRoot, "roaming");
        string localDir = Path.Combine(_tempRoot, "local");
        Directory.CreateDirectory(baseDir);
        File.WriteAllText(Path.Combine(baseDir, IAppDataPathResolver.PortableMarkerFileName), string.Empty);

        var resolver = new AppDataPathResolver(baseDir, roamingDir, localDir);

        Assert.True(resolver.IsPortableMode);
        AppDataPaths paths = resolver.Resolve();

        string expectedDataDir = Path.Combine(Path.GetFullPath(baseDir), "data");
        Assert.True(paths.IsPortable);
        Assert.Equal(Path.GetFullPath(baseDir), paths.BaseDirectory);
        Assert.Equal(expectedDataDir, paths.ConfigDirectory);
        Assert.Equal(Path.Combine(expectedDataDir, "sessions.yaml"), paths.SessionsFilePath);
        Assert.Equal(Path.Combine(expectedDataDir, "vault.oxv"), paths.VaultFilePath);
        Assert.Equal(Path.Combine(expectedDataDir, "logs"), paths.LogsDirectory);
        Assert.Equal(Path.Combine(expectedDataDir, "temp"), paths.TempDirectory);
        Assert.Equal(Path.Combine(expectedDataDir, "cache"), paths.CacheDirectory);
    }

    [Fact]
    public void InstalledMode_Uses_Roaming_And_Local_OmniXterm_Directories()
    {
        string baseDir = Path.Combine(_tempRoot, "app");
        string roamingDir = Path.Combine(_tempRoot, "roaming");
        string localDir = Path.Combine(_tempRoot, "local");
        Directory.CreateDirectory(baseDir);

        var resolver = new AppDataPathResolver(baseDir, roamingDir, localDir);

        Assert.False(resolver.IsPortableMode);
        AppDataPaths paths = resolver.Resolve();

        string expectedConfig = Path.Combine(Path.GetFullPath(roamingDir), "OmniXterm");
        string expectedLocal = Path.Combine(Path.GetFullPath(localDir), "OmniXterm");
        Assert.False(paths.IsPortable);
        Assert.Equal(expectedConfig, paths.ConfigDirectory);
        Assert.Equal(Path.Combine(expectedConfig, "sessions.yaml"), paths.SessionsFilePath);
        Assert.Equal(Path.Combine(expectedConfig, "vault.oxv"), paths.VaultFilePath);
        Assert.Equal(Path.Combine(expectedLocal, "logs"), paths.LogsDirectory);
        Assert.Equal(Path.Combine(expectedLocal, "temp"), paths.TempDirectory);
        Assert.Equal(Path.Combine(expectedLocal, "cache"), paths.CacheDirectory);
    }

    [Fact]
    public void ChildPathHelpers_Reject_Rooted_And_Traversal_Paths()
    {
        string baseDir = Path.Combine(_tempRoot, "app");
        Directory.CreateDirectory(baseDir);
        File.WriteAllText(Path.Combine(baseDir, IAppDataPathResolver.PortableMarkerFileName), string.Empty);

        var resolver = new AppDataPathResolver(baseDir);

        Assert.Equal(
            Path.Combine(Path.GetFullPath(baseDir), "data", "tunnels.yaml"),
            resolver.GetConfigFilePath("tunnels.yaml"));
        Assert.Equal(
            Path.Combine(Path.GetFullPath(baseDir), "data", "logs", "app.log"),
            resolver.GetLogFilePath("app.log"));
        Assert.Equal(
            Path.Combine(Path.GetFullPath(baseDir), "data", "temp", "sub", "file.tmp"),
            resolver.GetTempPath(Path.Combine("sub", "file.tmp")));

        Assert.Throws<ArgumentException>(() => resolver.GetConfigFilePath("../escape.yaml"));
        Assert.Throws<ArgumentException>(() => resolver.GetLogFilePath(Path.GetFullPath(baseDir)));
        Assert.Throws<ArgumentException>(() => resolver.GetTempPath("   "));
    }
}
