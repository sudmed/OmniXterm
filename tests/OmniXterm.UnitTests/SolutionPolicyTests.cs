using System.Reflection;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using OmniXterm.Contracts;
using OmniXterm.Core;
using OmniXterm.Terminal.Core;
using OmniXterm.UI;
using Xunit;

namespace OmniXterm.UnitTests;

public sealed partial class SolutionPolicyTests
{
    private const string ExpectedWin10Tfm = "net9.0-windows10.0.19041.0";
    private const string ExpectedPureCoreTfm = "net9.0";

    private static readonly HashSet<string> PureCoreProjects = new(StringComparer.OrdinalIgnoreCase)
    {
        "OmniXterm.Contracts",
        "OmniXterm.Core",
        "OmniXterm.Terminal.Core",
        "OmniXterm.IntegrationTests",
    };

    [Fact]
    public void DirectoryBuildProps_Should_Enforce_Build_Safety_And_Win10_Default_Tfm()
    {
        string repoRoot = FindRepoRoot();
        XDocument doc = XDocument.Load(Path.Combine(repoRoot, "Directory.Build.props"));

        Assert.Equal(ExpectedWin10Tfm, GetPropertyValue(doc, "TargetFramework"));
        Assert.Equal("enable", GetPropertyValue(doc, "Nullable"));
        Assert.Equal("true", GetPropertyValue(doc, "TreatWarningsAsErrors"));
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
    public void All_Solution_Projects_Should_Use_Cpm_And_Compliant_TargetFrameworks()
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
        ];

        foreach (Assembly assembly in pureCoreAssemblies)
        {
            TargetFrameworkAttribute? tfm = assembly.GetCustomAttribute<TargetFrameworkAttribute>();
            Assert.NotNull(tfm);
            Assert.Equal(".NETCoreApp,Version=v9.0", tfm.FrameworkName);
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
