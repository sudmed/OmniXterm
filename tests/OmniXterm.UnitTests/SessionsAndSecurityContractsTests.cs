using System.Reflection;
using System.Text;
using System.Xml.Linq;
using OmniXterm.Contracts.Config;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;
using Xunit;

namespace OmniXterm.UnitTests;

public sealed class SessionsAndSecurityContractsTests
{
    [Fact]
    public void Contracts_Assembly_Has_Zero_External_Dependencies()
    {
        string csprojPath = Path.Combine(
            FindRepositoryRoot(),
            "src",
            "OmniXterm.Contracts",
            "OmniXterm.Contracts.csproj");

        XDocument doc = XDocument.Load(csprojPath);
        Assert.Empty(doc.Descendants("PackageReference"));
        Assert.Empty(doc.Descendants("ProjectReference"));
        Assert.Empty(doc.Descendants("Reference"));
        Assert.Equal("net10.0", doc.Descendants("TargetFramework").SingleOrDefault()?.Value);

        Assembly assembly = typeof(IVaultService).Assembly;
        AssemblyName[] refs = assembly.GetReferencedAssemblies();
        Assert.All(refs, r => Assert.StartsWith("System.", r.Name ?? string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public void Required_M2_Interfaces_Are_Public_And_Clean()
    {
        Assembly contractsAssembly = typeof(IVaultService).Assembly;
        Type[] requiredInterfaces =
        [
            typeof(IAppDataPathResolver),
            typeof(ISessionRepository),
            typeof(ISessionInheritanceResolver),
            typeof(ISessionSearchService),
            typeof(ISessionImporter),
            typeof(IOpenSshConfigParser),
            typeof(IOpenSshConfigWatcher),
            typeof(ISessionLogger),
            typeof(ISessionLoggerFactory),
            typeof(ISecretProvider),
            typeof(ISecretResolver),
            typeof(IVaultService),
            typeof(IDataProtector),
            typeof(IPlatformUnlockProvider),
            typeof(ISystemLockMonitor),
            typeof(IWindowsCredentialStore),
            typeof(ISecretRedactor),
            typeof(IPolicyService),
            typeof(IKeePassSecretProvider),
        ];

        foreach (Type contractType in requiredInterfaces)
        {
            Assert.True(contractType.IsInterface, $"{contractType.Name} must be an interface.");
            Assert.True(contractType.IsPublic, $"{contractType.Name} must be public.");
            Assert.Equal(contractsAssembly, contractType.Assembly);
        }
    }

    [Fact]
    public void SecretEntry_And_WindowsCredentialRecord_Zero_SecretBytes_On_Dispose()
    {
        byte[] secretBytes = Encoding.UTF8.GetBytes("s3cr3t-canary-value");
        var entry = new SecretEntry("id-1", "prod-ssh", SecretKind.Password, "admin", secretBytes);

        Assert.Equal(secretBytes, entry.SecretBytes);
        entry.Dispose();
        Assert.All(secretBytes, b => Assert.Equal(0, b));

        var emptyEntry = new SecretEntry("id-2", "empty", SecretKind.ApiToken, null, []);
        emptyEntry.Dispose();

        byte[] winSecret = Encoding.UTF8.GetBytes("wincred-canary");
        var winRecord = new WindowsCredentialRecord("OmniXterm/prod", "alice", winSecret);
        winRecord.Dispose();
        Assert.All(winSecret, b => Assert.Equal(0, b));
    }

    [Fact]
    public void NonSecret_Session_Models_Do_Not_Expose_Plaintext_Secret_Members()
    {
        Type[] nonSecretTypes =
        [
            typeof(ProxyConfig),
            typeof(SessionOverrides),
            typeof(SessionFolder),
            typeof(SessionDefinition),
            typeof(EffectiveSession),
            typeof(RecentSessionEntry),
            typeof(SessionTreeSnapshot),
            typeof(SessionSearchHit),
            typeof(CredentialReference),
            typeof(SecretMetadata),
        ];

        string[] forbiddenTokens = ["password", "secret", "privatekey", "passphrase", "apitoken"];

        foreach (Type modelType in nonSecretTypes)
        {
            IEnumerable<string> memberNames = modelType
                .GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .Select(p => p.Name)
                .Concat(modelType
                    .GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                    .Select(f => f.Name));

            foreach (string name in memberNames)
            {
                string lower = name.ToLowerInvariant();
                Assert.DoesNotContain(forbiddenTokens, token => lower.Contains(token, StringComparison.Ordinal));
            }
        }
    }

    [Fact]
    public void CliSecretProfile_Uses_Structured_ArgumentTemplates_Not_Raw_Shell_Commands()
    {
        Type profileType = typeof(CliSecretProfile);
        PropertyInfo? argsProp = profileType.GetProperty(nameof(CliSecretProfile.ArgumentTemplates));
        Assert.NotNull(argsProp);
        Assert.Equal(typeof(IReadOnlyList<string>), argsProp.PropertyType);

        string[] forbiddenShellProps = ["CommandLine", "ShellCommand", "RawCommand", "Command"];
        foreach (string prop in forbiddenShellProps)
        {
            Assert.Null(profileType.GetProperty(prop));
        }

        var defaultTimeoutProfile = new CliSecretProfile(
            "op",
            "op.exe",
            ["read", "op://vault/{key}/password"]);

        Assert.Equal(CliSecretProfile.DefaultTimeout, defaultTimeoutProfile.EffectiveTimeout);
        Assert.Equal(TimeSpan.FromSeconds(10), defaultTimeoutProfile.EffectiveTimeout);

        var customTimeoutProfile = defaultTimeoutProfile with { Timeout = TimeSpan.FromSeconds(3) };
        Assert.Equal(TimeSpan.FromSeconds(3), customTimeoutProfile.EffectiveTimeout);
    }

    [Theory]
    [InlineData("vault:prod/ssh", true, "vault", "prod/ssh")]
    [InlineData("  WINCRED : server-01  ", true, "wincred", "server-01")]
    [InlineData("keepass:db/entry", true, "keepass", "db/entry")]
    [InlineData("cli:op:item/field", true, "cli", "op:item/field")]
    [InlineData(null, false, "", "")]
    [InlineData("", false, "", "")]
    [InlineData("   ", false, "", "")]
    [InlineData(":missing-scheme", false, "", "")]
    [InlineData("missing-key:", false, "", "")]
    [InlineData("no-separator", false, "", "")]
    [InlineData("   :key", false, "", "")]
    [InlineData("scheme:   ", false, "", "")]
    public void CredentialReference_TryParse_Validates_And_Normalizes(
        string? raw,
        bool expectedValid,
        string expectedScheme,
        string expectedKey)
    {
        bool parsed = CredentialReference.TryParse(raw, out CredentialReference reference);

        Assert.Equal(expectedValid, parsed);
        if (expectedValid)
        {
            Assert.Equal(expectedScheme, reference.Scheme);
            Assert.Equal(expectedKey, reference.Key);
            Assert.Equal($"{expectedScheme}:{expectedKey}", reference.ToString());
        }
        else
        {
            Assert.Equal(default, reference);
        }
    }

    [Fact]
    public void Session_And_Security_Default_Invariants_Hold()
    {
        SessionTreeSnapshot empty = SessionTreeSnapshot.Empty;
        Assert.Equal(SessionTreeSnapshot.CurrentSchemaVersion, empty.SchemaVersion);
        Assert.Equal(1, empty.SchemaVersion);
        Assert.Equal(50, SessionTreeSnapshot.MaxRecentSessions);
        Assert.Empty(empty.Folders);
        Assert.Empty(empty.Sessions);
        Assert.NotNull(empty.RecentSessions);
        Assert.Empty(empty.RecentSessions);

        Assert.Equal("FluentDark", EffectiveSession.DefaultThemeName);
        Assert.Equal("Cascadia Code", EffectiveSession.DefaultFontFamily);
        Assert.Equal(14.0, EffectiveSession.DefaultFontSize);
        Assert.Equal(30, EffectiveSession.DefaultKeepAliveSeconds);

        var vaultDefaults = new VaultOptions("vault.oxv");
        Assert.Equal(65_536, vaultDefaults.Argon2MemoryKiB);
        Assert.Equal(3, vaultDefaults.Argon2Iterations);
        Assert.Equal(4, vaultDefaults.Argon2Parallelism);
        Assert.Equal(TimeSpan.FromMinutes(15), vaultDefaults.EffectiveIdleLockTimeout);
        Assert.Equal(TimeSpan.FromMinutes(5), (vaultDefaults with { IdleLockTimeout = TimeSpan.FromMinutes(5) }).EffectiveIdleLockTimeout);

        EnterprisePolicy policy = EnterprisePolicy.Default;
        Assert.False(policy.DisableBuiltInServers);
        Assert.False(policy.DisablePasswordStorage);
        Assert.False(policy.DisableLegacyProtocols);
        Assert.False(policy.DisableExternalCliSecretProvider);
        Assert.Null(policy.ForceSessionLoggingDirectory);
    }

    [Fact]
    public void Config_Sessions_And_Security_Contract_Signatures_Are_Consistent()
    {
        Assert.Equal("portable.marker", IAppDataPathResolver.PortableMarkerFileName);
        Assert.Equal("[REDACTED]", ISecretRedactor.DefaultMask);

        Assert.True(typeof(IDisposable).IsAssignableFrom(typeof(IOpenSshConfigWatcher)));
        Assert.True(typeof(IAsyncDisposable).IsAssignableFrom(typeof(ISessionLogger)));
        Assert.True(typeof(ISecretProvider).IsAssignableFrom(typeof(IVaultService)));
        Assert.True(typeof(IDisposable).IsAssignableFrom(typeof(IVaultService)));
        Assert.True(typeof(ISecretProvider).IsAssignableFrom(typeof(IKeePassSecretProvider)));
        Assert.True(typeof(IDisposable).IsAssignableFrom(typeof(ISystemLockMonitor)));

        Assert.NotNull(typeof(ISessionRepository).GetMethod(nameof(ISessionRepository.LoadAsync)));
        Assert.NotNull(typeof(ISessionRepository).GetMethod(nameof(ISessionRepository.SaveAsync)));
        Assert.NotNull(typeof(ISessionInheritanceResolver).GetMethod(nameof(ISessionInheritanceResolver.ResolveEffective)));
        Assert.NotNull(typeof(ISessionSearchService).GetMethod(nameof(ISessionSearchService.FuzzySearch)));
        Assert.NotNull(typeof(ISessionImporter).GetMethod(nameof(ISessionImporter.ImportAsync)));
        Assert.NotNull(typeof(IOpenSshConfigParser).GetMethod(nameof(IOpenSshConfigParser.ParseAsync)));
        Assert.NotNull(typeof(IDataProtector).GetMethod(nameof(IDataProtector.Protect)));
        Assert.NotNull(typeof(IDataProtector).GetMethod(nameof(IDataProtector.Unprotect)));
        Assert.NotNull(typeof(IPlatformUnlockProvider).GetMethod(nameof(IPlatformUnlockProvider.RequestVerificationAsync)));
        Assert.NotNull(typeof(IWindowsCredentialStore).GetMethod(nameof(IWindowsCredentialStore.ReadGeneric)));
        Assert.NotNull(typeof(IWindowsCredentialStore).GetMethod(nameof(IWindowsCredentialStore.WriteGeneric)));
        Assert.NotNull(typeof(IWindowsCredentialStore).GetMethod(nameof(IWindowsCredentialStore.DeleteGeneric)));
    }

    private static string FindRepositoryRoot()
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

        throw new DirectoryNotFoundException("Could not locate OmniXterm.sln from test base directory.");
    }
}
