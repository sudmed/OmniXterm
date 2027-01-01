using System.Text.RegularExpressions;
using Xunit;

namespace OmniXterm.UnitTests;

public sealed partial class CiAndHarnessPolicyTests
{
    private static readonly string[] RequiredComposeServices =
    [
        "openssh-target",
        "openssh-bastion",
        "nginx-internal",
        "vsftpd",
        "telnetd",
        "tigervnc",
    ];

    private static readonly string[] ForbiddenPrivateKeyMarkers =
    [
        "BEGIN OPENSSH PRIVATE KEY",
        "BEGIN RSA PRIVATE KEY",
        "BEGIN EC PRIVATE KEY",
        "BEGIN PRIVATE KEY",
    ];

    [Fact]
    public void DockerComposeHarness_Should_Define_All_Required_Services_With_Healthchecks()
    {
        string repoRoot = SolutionPolicyTests.FindRepoRoot();
        string composePath = Path.Combine(repoRoot, "tests", "docker", "docker-compose.test.yml");
        Assert.True(File.Exists(composePath), $"Missing Docker compose harness: '{composePath}'.");

        string content = File.ReadAllText(composePath);
        Dictionary<string, string> services = ParseComposeServices(content);

        foreach (string serviceName in RequiredComposeServices)
        {
            Assert.True(services.TryGetValue(serviceName, out string? block), $"Missing service '{serviceName}' in docker-compose.test.yml.");
            Assert.Contains("healthcheck:", block, StringComparison.Ordinal);
            Assert.Contains("test:", block, StringComparison.Ordinal);
        }

        Assert.Contains("127.0.0.1:2222:22", services["openssh-target"], StringComparison.Ordinal);
        Assert.Contains("127.0.0.1:2223:22", services["openssh-bastion"], StringComparison.Ordinal);
        Assert.Contains("condition: service_healthy", services["openssh-bastion"], StringComparison.Ordinal);
        Assert.Contains("127.0.0.1:2121:21", services["vsftpd"], StringComparison.Ordinal);
        Assert.Contains("127.0.0.1:21100-21110:21100-21110", services["vsftpd"], StringComparison.Ordinal);
        Assert.Contains("127.0.0.1:2323:23", services["telnetd"], StringComparison.Ordinal);
        Assert.Contains("127.0.0.1:5901:5901", services["tigervnc"], StringComparison.Ordinal);

        Assert.Contains("expose:", services["nginx-internal"], StringComparison.Ordinal);
        Assert.Contains("\"80\"", services["nginx-internal"], StringComparison.Ordinal);
        Assert.DoesNotContain("ports:", services["nginx-internal"], StringComparison.Ordinal);
    }

    [Fact]
    public void DockerHarnessFiles_Should_Use_Ephemeral_Or_TestOnly_Credentials_With_No_Committed_PrivateKeys()
    {
        string repoRoot = SolutionPolicyTests.FindRepoRoot();
        string dockerDir = Path.Combine(repoRoot, "tests", "docker");
        string[] files = Directory.GetFiles(dockerDir, "*", SearchOption.AllDirectories);
        Assert.NotEmpty(files);

        foreach (string file in files)
        {
            string text = File.ReadAllText(file);
            foreach (string marker in ForbiddenPrivateKeyMarkers)
            {
                Assert.DoesNotContain(marker, text, StringComparison.Ordinal);
            }

            foreach (string line in text.Split('\n'))
            {
                if (line.Contains("chpasswd", StringComparison.Ordinal) || line.Contains("vncpasswd", StringComparison.Ordinal))
                {
                    Assert.Contains("TEST_ONLY", line, StringComparison.Ordinal);
                }
            }
        }

        string sshEntrypoint = File.ReadAllText(Path.Combine(dockerDir, "openssh", "entrypoint.sh"));
        Assert.Contains("ssh-keygen -q -t ed25519", sshEntrypoint, StringComparison.Ordinal);
        Assert.Contains("TEST_ONLY", sshEntrypoint, StringComparison.Ordinal);

        string sshdConfig = File.ReadAllText(Path.Combine(dockerDir, "openssh", "sshd_config"));
        Assert.Contains("AllowTcpForwarding yes", sshdConfig, StringComparison.Ordinal);
        Assert.Contains("X11Forwarding yes", sshdConfig, StringComparison.Ordinal);
        Assert.Contains("Subsystem sftp", sshdConfig, StringComparison.Ordinal);

        string vsftpdEntrypoint = File.ReadAllText(Path.Combine(dockerDir, "vsftpd", "entrypoint.sh"));
        Assert.Contains("TEST_ONLY", vsftpdEntrypoint, StringComparison.Ordinal);
    }

    [Fact]
    public void CiReleaseWorkflow_Should_Enforce_Governance_Net10_PinnedShas_LockedRestore_And_TrxGates()
    {
        string repoRoot = SolutionPolicyTests.FindRepoRoot();
        string workflowPath = Path.Combine(repoRoot, ".github", "workflows", "ci-release.yml");
        Assert.True(File.Exists(workflowPath), $"Missing CI workflow: '{workflowPath}'.");

        string yaml = File.ReadAllText(workflowPath);

        Assert.Matches(@"^#\s*GOVERNANCE_EPOCH:\s*\d+", yaml);
        Assert.Contains("push:", yaml, StringComparison.Ordinal);
        Assert.Contains("pull_request:", yaml, StringComparison.Ordinal);
        Assert.Contains("tags: ['v*']", yaml, StringComparison.Ordinal);
        Assert.Contains("dotnet-version: '10.0.x'", yaml, StringComparison.Ordinal);

        Assert.Contains("name: Pipeline & Governance Guard", yaml, StringComparison.Ordinal);
        Assert.Contains("name: Quality, Build & Unit Tests (Windows)", yaml, StringComparison.Ordinal);
        Assert.Contains("name: Docker Protocol Integration Tests (Linux)", yaml, StringComparison.Ordinal);
        Assert.Contains("name: Package & Portable E2E Smoke (Windows)", yaml, StringComparison.Ordinal);
        Assert.Contains("name: CI Gate", yaml, StringComparison.Ordinal);

        Assert.Contains("dotnet restore OmniXterm.sln --locked-mode", yaml, StringComparison.Ordinal);
        Assert.Contains("dotnet restore tests/OmniXterm.IntegrationTests --locked-mode", yaml, StringComparison.Ordinal);
        Assert.Contains("./scripts/anti-stub-check.ps1", yaml, StringComparison.Ordinal);
        Assert.Contains("dotnet format OmniXterm.sln --verify-no-changes --no-restore", yaml, StringComparison.Ordinal);
        Assert.Contains("/p:TreatWarningsAsErrors=true", yaml, StringComparison.Ordinal);
        Assert.Contains("dotnet test tests/OmniXterm.UnitTests", yaml, StringComparison.Ordinal);
        Assert.Contains("dotnet test tests/OmniXterm.UiTests", yaml, StringComparison.Ordinal);
        Assert.Contains("dotnet test tests/OmniXterm.IntegrationTests", yaml, StringComparison.Ordinal);
        Assert.Contains("dotnet test tests/OmniXterm.E2eTests", yaml, StringComparison.Ordinal);
        Assert.Contains("docker compose -f tests/docker/docker-compose.test.yml up -d --build --wait", yaml, StringComparison.Ordinal);
        Assert.Contains("--filter \"Category=Docker\"", yaml, StringComparison.Ordinal);
        Assert.Contains("docker compose -f tests/docker/docker-compose.test.yml down -v", yaml, StringComparison.Ordinal);

        Assert.Contains("unit-tests.trx", yaml, StringComparison.Ordinal);
        Assert.Contains("ui-tests.trx", yaml, StringComparison.Ordinal);
        Assert.Contains("integration-tests.trx", yaml, StringComparison.Ordinal);
        Assert.Contains("e2e-tests.trx", yaml, StringComparison.Ordinal);
        Assert.Contains("if: always()", yaml, StringComparison.Ordinal);

        Assert.Contains("./scripts/build-release.ps1", yaml, StringComparison.Ordinal);
        Assert.Contains("OmniXterm-Portable-win-x64.zip", yaml, StringComparison.Ordinal);
        Assert.Contains("OMNIXTERM_EXE:", yaml, StringComparison.Ordinal);

        Assert.Matches(@"actions/checkout@[0-9a-f]{40}\b", yaml);
        Assert.Matches(@"actions/setup-dotnet@[0-9a-f]{40}\b", yaml);
        Assert.Matches(@"actions/upload-artifact@[0-9a-f]{40}\b", yaml);
        Assert.Matches(@"actions/download-artifact@[0-9a-f]{40}\b", yaml);
        Assert.Matches(@"softprops/action-gh-release@[0-9a-f]{40}\b", yaml);

        foreach (Match usesMatch in UsesActionRegex().Matches(yaml))
        {
            string target = usesMatch.Groups["target"].Value;
            Assert.Matches(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+@[0-9a-f]{40}$", target);
        }

        string dependabotPath = Path.Combine(repoRoot, ".github", "dependabot.yml");
        Assert.True(File.Exists(dependabotPath), "Missing .github/dependabot.yml.");
        string dependabotYaml = File.ReadAllText(dependabotPath);
        Assert.Contains("github-actions", dependabotYaml, StringComparison.Ordinal);
    }

    [Fact]
    public void ReleasePackaging_And_NfrScripts_Should_Enforce_LockedMode_Win10_JobObject_And_Sha256Sums()
    {
        string repoRoot = SolutionPolicyTests.FindRepoRoot();
        string buildScript = File.ReadAllText(Path.Combine(repoRoot, "scripts", "build-release.ps1"));
        string installerIss = File.ReadAllText(Path.Combine(repoRoot, "scripts", "installer.iss"));
        string nfrScriptPath = Path.Combine(repoRoot, "scripts", "measure-nfr-baseline.ps1");

        Assert.Contains("--runtime win-x64", buildScript, StringComparison.Ordinal);
        Assert.Contains("--self-contained true", buildScript, StringComparison.Ordinal);
        Assert.Contains("PublishReadyToRun=true", buildScript, StringComparison.Ordinal);
        Assert.Contains("-p:RestoreLockedMode=true", buildScript, StringComparison.Ordinal);
        Assert.Contains("portable.marker", buildScript, StringComparison.Ordinal);
        Assert.Contains("OmniXterm-Portable-win-x64.zip", buildScript, StringComparison.Ordinal);
        Assert.Contains("SHA256SUMS.txt", buildScript, StringComparison.Ordinal);

        Assert.Contains("MinVersion=10.0.19041", installerIss, StringComparison.Ordinal);
        Assert.Contains("PrivilegesRequired=lowest", installerIss, StringComparison.Ordinal);
        Assert.Contains("Excludes: \"portable.marker\"", installerIss, StringComparison.Ordinal);
        Assert.Contains("OutputBaseFilename=OmniXterm-Setup-win-x64", installerIss, StringComparison.Ordinal);

        Assert.True(File.Exists(nfrScriptPath), "Missing scripts/measure-nfr-baseline.ps1.");
        string nfrScript = File.ReadAllText(nfrScriptPath);
        Assert.Contains("JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE", nfrScript, StringComparison.Ordinal);
        Assert.Contains("CreateJobObjectW", nfrScript, StringComparison.Ordinal);
        Assert.Contains("AssignProcessToJobObject", nfrScript, StringComparison.Ordinal);
    }

    private static Dictionary<string, string> ParseComposeServices(string composeYaml)
    {
        Dictionary<string, string> services = new(StringComparer.Ordinal);
        string[] lines = composeYaml.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        bool inServices = false;
        string? currentService = null;
        List<string> currentLines = [];

        foreach (string line in lines)
        {
            if (line == "services:")
            {
                inServices = true;
                continue;
            }

            if (!inServices)
            {
                continue;
            }

            if (TopLevelKeyRegex().IsMatch(line))
            {
                FlushService(services, currentService, currentLines);
                break;
            }

            Match serviceMatch = ServiceHeaderRegex().Match(line);
            if (serviceMatch.Success)
            {
                FlushService(services, currentService, currentLines);
                currentService = serviceMatch.Groups["name"].Value;
                currentLines = [];
                continue;
            }

            if (currentService is not null)
            {
                currentLines.Add(line);
            }
        }

        FlushService(services, currentService, currentLines);
        return services;
    }

    private static void FlushService(Dictionary<string, string> services, string? serviceName, List<string> lines)
    {
        if (serviceName is not null && !services.ContainsKey(serviceName))
        {
            services[serviceName] = string.Join('\n', lines);
        }
    }

    [GeneratedRegex(@"^[a-zA-Z0-9_-]+:\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex TopLevelKeyRegex();

    [GeneratedRegex(@"^  (?<name>[a-zA-Z0-9_-]+):\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex ServiceHeaderRegex();

    [GeneratedRegex(@"^\s*-?\s*uses:\s*(?<target>[^\s#]+)", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex UsesActionRegex();
}
