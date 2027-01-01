using System.Reflection;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using OmniXterm.Contracts;
using OmniXterm.Core;
using OmniXterm.Protocols.Ssh;
using OmniXterm.Terminal.Core;
using OmniXterm.UI;
using Xunit;

namespace OmniXterm.UnitTests;

public sealed partial class SolutionPolicyTests
{
    private const string ExpectedWin10Tfm = "net10.0-windows10.0.19041.0";
    private const string ExpectedPureCoreTfm = "net10.0";

    private static readonly HashSet<string> PureCoreProjects = new(StringComparer.OrdinalIgnoreCase)
    {
        "OmniXterm.Contracts",
        "OmniXterm.Core",
        "OmniXterm.Terminal.Core",
        "OmniXterm.Protocols.Ssh",
        "OmniXterm.IntegrationTests",
    };

    [Fact]
    public void DirectoryBuildProps_Should_Enforce_Build_Safety_LockFiles_Audit_And_Win10_Default_Tfm()
    {
        string repoRoot = FindRepoRoot();
        XDocument doc = XDocument.Load(Path.Combine(repoRoot, "Directory.Build.props"));

        Assert.Equal(ExpectedWin10Tfm, GetPropertyValue(doc, "TargetFramework"));
        Assert.Equal("win-x64", GetPropertyValue(doc, "RuntimeIdentifiers"));
        Assert.Equal("true", GetPropertyValue(doc, "RestorePackagesWithLockFile"));
        Assert.Equal("true", GetPropertyValue(doc, "NuGetAudit"));
        Assert.Equal("moderate", GetPropertyValue(doc, "NuGetAuditLevel"));
        Assert.Equal("all", GetPropertyValue(doc, "NuGetAuditMode"));
        Assert.Equal("enable", GetPropertyValue(doc, "Nullable"));
        Assert.Equal("true", GetPropertyValue(doc, "TreatWarningsAsErrors"));
        Assert.Equal("latest", GetPropertyValue(doc, "AnalysisLevel"));
        Assert.Equal("true", GetPropertyValue(doc, "AvaloniaUseCompiledBindingsByDefault"));

        XElement? securityMode = doc.Descendants("AnalysisModeSecurity").FirstOrDefault();
        Assert.NotNull(securityMode);
        Assert.Equal("All", securityMode.Value.Trim());
        Assert.Contains("Tests", securityMode.Attribute("Condition")?.Value ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void GlobalJson_And_NuGetConfig_Should_Enforce_Net10_Sdk_And_Official_NuGetOrg_Only()
    {
        string repoRoot = FindRepoRoot();

        string globalJsonPath = Path.Combine(repoRoot, "global.json");
        Assert.True(File.Exists(globalJsonPath), "Missing global.json at repository root.");
        using JsonDocument globalJson = JsonDocument.Parse(File.ReadAllText(globalJsonPath));
        JsonElement sdk = globalJson.RootElement.GetProperty("sdk");
        Assert.Equal("10.0.100", sdk.GetProperty("version").GetString());
        Assert.Equal("latestFeature", sdk.GetProperty("rollForward").GetString());

        string nugetConfigPath = Path.Combine(repoRoot, "nuget.config");
        Assert.True(File.Exists(nugetConfigPath), "Missing nuget.config at repository root.");
        XDocument nugetDoc = XDocument.Load(nugetConfigPath);

        XElement? packageSources = nugetDoc.Root?.Element("packageSources");
        Assert.NotNull(packageSources);
        Assert.NotNull(packageSources.Element("clear"));
        XElement[] addedSources = packageSources.Elements("add").ToArray();
        XElement singleSource = Assert.Single(addedSources);
        Assert.Equal("nuget.org", singleSource.Attribute("key")?.Value);
        Assert.Equal("https://api.nuget.org/v3/index.json", singleSource.Attribute("value")?.Value);

        XElement? mapping = nugetDoc.Root?.Element("packageSourceMapping");
        Assert.NotNull(mapping);
        XElement mappedSource = Assert.Single(mapping.Elements("packageSource"));
        Assert.Equal("nuget.org", mappedSource.Attribute("key")?.Value);
        XElement mappedPattern = Assert.Single(mappedSource.Elements("package"));
        Assert.Equal("*", mappedPattern.Attribute("pattern")?.Value);
    }

    [Fact]
    public void DirectoryPackagesProps_Should_Enable_Central_Package_Management()
    {
        string repoRoot = FindRepoRoot();
        XDocument doc = XDocument.Load(Path.Combine(repoRoot, "Directory.Packages.props"));

        Assert.Equal("true", GetPropertyValue(doc, "ManagePackageVersionsCentrally"));

        XElement[] packageVersions = doc.Descendants("PackageVersion").ToArray();
        Assert.NotEmpty(packageVersions);

        foreach (XElement item in packageVersions)
        {
            Assert.False(string.IsNullOrWhiteSpace(item.Attribute("Include")?.Value));
            Assert.False(string.IsNullOrWhiteSpace(item.Attribute("Version")?.Value));
        }
    }

    [Fact]
    public void All_Solution_Projects_Should_Use_Cpm_LockFiles_And_Compliant_TargetFrameworks()
    {
        string repoRoot = FindRepoRoot();
        IReadOnlyList<string> projectPaths = GetSolutionProjectPaths(repoRoot);

        Assert.True(projectPaths.Count >= 5, $"Expected at least 5 projects in solution, found {projectPaths.Count}.");

        foreach (string relativePath in projectPaths)
        {
            ValidateProjectFile(repoRoot, relativePath);
        }
    }

    [Fact]
    public void Contracts_Project_Should_Have_Zero_Project_And_Package_References()
    {
        string repoRoot = FindRepoRoot();
        string csprojPath = Path.Combine(repoRoot, "src", "OmniXterm.Contracts", "OmniXterm.Contracts.csproj");
        XDocument doc = XDocument.Load(csprojPath);

        Assert.Empty(doc.Descendants("ProjectReference"));
        Assert.Empty(doc.Descendants("PackageReference"));
    }

    [Fact]
    public void Loaded_Assemblies_Should_Have_Expected_Target_Platforms()
    {
        Assembly[] pureCoreAssemblies =
        [
            typeof(SessionDescriptor).Assembly,
            typeof(AppMetadata).Assembly,
            typeof(TerminalScreenBuffer).Assembly,
            typeof(SshProtocolModule).Assembly,
        ];

        foreach (Assembly assembly in pureCoreAssemblies)
        {
            TargetFrameworkAttribute? tfm = assembly.GetCustomAttribute<TargetFrameworkAttribute>();
            Assert.NotNull(tfm);
            Assert.Equal(".NETCoreApp,Version=v10.0", tfm.FrameworkName);
            Assert.Null(assembly.GetCustomAttribute<TargetPlatformAttribute>());
        }

        Assembly uiAssembly = typeof(App).Assembly;
        TargetPlatformAttribute? uiPlatform = uiAssembly.GetCustomAttribute<TargetPlatformAttribute>();
        Assert.NotNull(uiPlatform);
        Assert.Equal("Windows10.0.19041.0", uiPlatform.PlatformName, ignoreCase: true);
    }

    private static void ValidateProjectFile(string repoRoot, string relativePath)
    {
        string fullPath = Path.Combine(repoRoot, relativePath);
        Assert.True(File.Exists(fullPath), $"Missing project file: {fullPath}");

        string projectDir = Path.GetDirectoryName(fullPath)
            ?? throw new InvalidOperationException($"Invalid project path: {fullPath}");
        string lockFilePath = Path.Combine(projectDir, "packages.lock.json");
        Assert.True(File.Exists(lockFilePath), $"Missing NuGet lock file: {lockFilePath}");

        string projectName = Path.GetFileNameWithoutExtension(fullPath);
        XDocument doc = XDocument.Load(fullPath);

        foreach (XElement pkgRef in doc.Descendants("PackageReference"))
        {
            Assert.Null(pkgRef.Attribute("Version"));
            Assert.Null(pkgRef.Element("Version"));
        }

        Assert.NotEqual("false", GetPropertyValue(doc, "ManagePackageVersionsCentrally"), StringComparer.OrdinalIgnoreCase);
        Assert.NotEqual("false", GetPropertyValue(doc, "TreatWarningsAsErrors"), StringComparer.OrdinalIgnoreCase);
        Assert.NotEqual("disable", GetPropertyValue(doc, "Nullable"), StringComparer.OrdinalIgnoreCase);

        string? tfm = GetPropertyValue(doc, "TargetFramework");
        if (PureCoreProjects.Contains(projectName))
        {
            Assert.Equal(ExpectedPureCoreTfm, tfm);
        }
        else if (tfm is not null)
        {
            Assert.Equal(ExpectedWin10Tfm, tfm);
        }
    }

    private static IReadOnlyList<string> GetSolutionProjectPaths(string repoRoot)
    {
        string slnContent = File.ReadAllText(Path.Combine(repoRoot, "OmniXterm.sln"));
        List<string> paths = [];

        foreach (Match match in CsprojRegex().Matches(slnContent))
        {
            paths.Add(match.Groups["path"].Value);
        }

        return paths;
    }

    private static string? GetPropertyValue(XDocument doc, string propertyName)
    {
        return doc.Descendants(propertyName).FirstOrDefault()?.Value.Trim();
    }

    internal static string FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OmniXterm.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate OmniXterm.sln from test base directory.");
    }

    [GeneratedRegex(@"Project\(""[^""]+""\)\s*=\s*""[^""]+"",\s*""(?<path>[^""]+\.csproj)""", RegexOptions.CultureInvariant)]
    private static partial Regex CsprojRegex();
}
