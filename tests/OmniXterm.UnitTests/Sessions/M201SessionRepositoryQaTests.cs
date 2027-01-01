using System.Diagnostics;
using OmniXterm.Contracts.Config;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Config;
using OmniXterm.Core.Sessions;
using Xunit;
using Xunit.Abstractions;

namespace OmniXterm.UnitTests.Sessions;

[Collection("SerialPerformanceBenchmarks")]
public sealed class M201SessionRepositoryQaTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ITestOutputHelper _output;

    public M201SessionRepositoryQaTests(ITestOutputHelper output)
    {
        _output = output;
        _tempDir = Path.Combine(Path.GetTempPath(), "OmniXterm_M201Qa_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task PortableMode_Toggles_On_Marker_And_AutoCreates_Data_Subdirectory()
    {
        string appDir = Path.Combine(_tempDir, "app");
        string roaming = Path.Combine(_tempDir, "roaming");
        string local = Path.Combine(_tempDir, "local");
        Directory.CreateDirectory(appDir);
        string markerPath = Path.Combine(appDir, IAppDataPathResolver.PortableMarkerFileName);

        var resolver = new AppDataPathResolver(appDir, roaming, local);
        Assert.False(resolver.IsPortableMode);
        Assert.Equal(Path.Combine(Path.GetFullPath(roaming), "OmniXterm", "sessions.yaml"), resolver.Resolve().SessionsFilePath);

        await File.WriteAllTextAsync(markerPath, string.Empty);
        Assert.True(resolver.IsPortableMode);
        AppDataPaths portablePaths = resolver.Resolve();
        string expectedData = Path.Combine(Path.GetFullPath(appDir), "data");
        Assert.Equal(Path.Combine(expectedData, "sessions.yaml"), portablePaths.SessionsFilePath);
        Assert.Equal(Path.Combine(expectedData, "vault.oxv"), portablePaths.VaultFilePath);
        Assert.Equal(Path.Combine(expectedData, "logs"), portablePaths.LogsDirectory);

        Assert.False(Directory.Exists(expectedData));
        using var repo = new YamlSessionRepository(resolver);
        SessionTreeSnapshot empty = await repo.LoadAsync();
        Assert.Empty(empty.Sessions);

        await repo.AddSessionAsync(new SessionDefinition("s-1", null, "srv", ProtocolType.Ssh, "10.0.0.1", 22));
        Assert.True(Directory.Exists(expectedData));
        Assert.True(File.Exists(portablePaths.SessionsFilePath));

        File.Delete(markerPath);
        Assert.False(resolver.IsPortableMode);
    }

    [Fact]
    public void Inheritance_Merges_Four_Level_Hierarchy_And_All_Override_Properties()
    {
        var fRoot = new SessionFolder("f-root", null, "Root", "#111111", new SessionOverrides(
            Username: "u-root", CredentialRef: "vault:root",
            Proxy: new ProxyConfig(ProxyConfig.TypeSocks4, "p0", 1080, "vault:p0"),
            ThemeName: "Light", FontFamily: "Consolas", FontSize: 11.0,
            SftpAutoOpen: false, X11Forwarding: true, KeepAliveSeconds: 10,
            Tags: ["root", "Shared"], EnvironmentVariables: new Dictionary<string, string> { ["A"] = "1", ["B"] = "1" }));
        var fA = new SessionFolder("f-a", "f-root", "LevelA", Overrides: new SessionOverrides(
            Username: "u-a", ThemeName: "Solarized", FontSize: 12.5, Tags: ["tier-a"]));
        var fB = new SessionFolder("f-b", "f-a", "LevelB", Overrides: new SessionOverrides(
            Proxy: new ProxyConfig(ProxyConfig.TypeHttpConnect, "p2", 3128, "wincred:p2"),
            FontFamily: "JetBrains Mono", SftpAutoOpen: true, KeepAliveSeconds: 45,
            EnvironmentVariables: new Dictionary<string, string> { ["B"] = "2", ["C"] = "2" }));
        var fC = new SessionFolder("f-c", "f-b", "LevelC", IsReadOnly: true, Overrides: new SessionOverrides(
            X11Forwarding: false, Tags: ["shared", "tier-c"]));
        var session = new SessionDefinition("s-deep", "f-c", "deep-node", ProtocolType.Ssh, "10.0.1.5", 2222,
            new SessionOverrides(
                CredentialRef: "cli:op:prod", FontSize: 14.5, Tags: ["leaf"],
                EnvironmentVariables: new Dictionary<string, string> { ["C"] = "3", ["D"] = "4" }),
            IsFavorite: true, Notes: "Deep node", ProtocolOptions: new Dictionary<string, string> { ["k"] = "v" });

        var snapshot = new SessionTreeSnapshot(1, [fRoot, fA, fB, fC], [session]);
        var resolver = new SessionInheritanceResolver();
        EffectiveSession eff = resolver.ResolveEffective(snapshot, "s-deep");

        Assert.Equal("u-a", eff.Username);
        Assert.Equal("cli:op:prod", eff.CredentialRef);
        Assert.Equal(ProxyConfig.TypeHttpConnect, eff.Proxy?.Type);
        Assert.Equal("wincred:p2", eff.Proxy?.CredentialRef);
        Assert.Equal("Solarized", eff.ThemeName);
        Assert.Equal("JetBrains Mono", eff.FontFamily);
        Assert.Equal(14.5, eff.FontSize);
        Assert.True(eff.SftpAutoOpen);
        Assert.False(eff.X11Forwarding);
        Assert.Equal(45, eff.KeepAliveSeconds);
        Assert.True(eff.IsReadOnly);
        Assert.Equal(["root", "Shared", "tier-a", "tier-c", "leaf"], eff.Tags);
        Assert.Equal(new Dictionary<string, string> { ["A"] = "1", ["B"] = "2", ["C"] = "3", ["D"] = "4" }, eff.EnvironmentVariables);
    }

    [Fact]
    public void Cycle_And_Orphan_Parent_Do_Not_StackOverflow_Or_Hang()
    {
        var selfCycle = new SessionFolder("f-self", "f-self", "Self");
        var cycA = new SessionFolder("f-ca", "f-cc", "CA");
        var cycB = new SessionFolder("f-cb", "f-ca", "CB");
        var cycC = new SessionFolder("f-cc", "f-cb", "CC");
        var orphanFolder = new SessionFolder("f-orphan", "f-missing-parent", "Orphan", Overrides: new SessionOverrides(Username: "op"));

        var sSelf = new SessionDefinition("s-self", "f-self", "self", ProtocolType.Ssh, "1.1.1.1", 22);
        var sCycle = new SessionDefinition("s-cyc", "f-ca", "cyc", ProtocolType.Ssh, "1.1.1.2", 22);
        var sOrphanFolder = new SessionDefinition("s-of", "f-orphan", "of", ProtocolType.Ssh, "1.1.1.3", 22);
        var sMissingFolder = new SessionDefinition("s-mf", "f-does-not-exist", "mf", ProtocolType.Ssh, "1.1.1.4", 22);

        var snapshot = new SessionTreeSnapshot(1, [selfCycle, cycA, cycB, cycC, orphanFolder], [sSelf, sCycle, sOrphanFolder, sMissingFolder]);
        var inheritance = new SessionInheritanceResolver();
        var search = new SessionSearchService();

        Assert.Throws<InvalidOperationException>(() => inheritance.ResolveEffective(snapshot, "s-self"));
        Assert.Throws<InvalidOperationException>(() => inheritance.ResolveEffective(snapshot, "s-cyc"));

        EffectiveSession ofEff = inheritance.ResolveEffective(snapshot, "s-of");
        Assert.Equal("op", ofEff.Username);
        EffectiveSession mfEff = inheritance.ResolveEffective(snapshot, "s-mf");
        Assert.Equal("s-mf", mfEff.Id);

        IReadOnlyList<SessionSearchHit> hits = search.FuzzySearch(snapshot, "1.1.1");
        Assert.Equal(4, hits.Count);
    }

    [Fact]
    public async Task Crud_And_RoundTrip_Preserve_Unicode_SpecialChars_EmptyLists_And_Mru()
    {
        string sessionsFile = Path.Combine(_tempDir, "sessions.yaml");
        using var repo = new YamlSessionRepository(sessionsFile);

        await repo.AddFolderAsync(new SessionFolder("f-1", null, "Dev: [EU] #1 — テスト", "#00FF88",
            new SessionOverrides(Tags: [], EnvironmentVariables: new Dictionary<string, string>())));
        var special = new SessionDefinition(
            "s-1", "f-1", "node \"alpha\" 'beta': {prod} & *!", ProtocolType.KubernetesExec, "k8s.example.com", 6443,
            new SessionOverrides(CredentialRef: "keepass:uuid-1", Tags: []),
            IsFavorite: false, Notes: "Line1: #hash\nLine2: café 🚀\nLine3: C:\\temp\\run");
        await repo.AddSessionAsync(special);

        await repo.SetFavoriteAsync("s-1", true);
        await repo.UpdateSessionAsync(special with { Host = "k8s-v2.example.com", IsFavorite = true });
        await repo.SetFavoriteAsync("s-1", false);

        for (int i = 0; i < 55; i++)
        {
            await repo.AddSessionAsync(new SessionDefinition($"s-mru-{i}", null, $"mru-{i}", ProtocolType.Ssh, "10.0.0.1", 22));
            await repo.RecordRecentSessionAsync($"s-mru-{i}", DateTimeOffset.UnixEpoch.AddSeconds(i));
        }

        SessionTreeSnapshot reloaded = await repo.LoadAsync();
        SessionDefinition loadedSpecial = Assert.Single(reloaded.Sessions, s => s.Id == "s-1");
        Assert.Equal("node \"alpha\" 'beta': {prod} & *!", loadedSpecial.Name);
        Assert.Equal("k8s-v2.example.com", loadedSpecial.Host);
        Assert.Equal(ProtocolType.KubernetesExec, loadedSpecial.Protocol);
        Assert.False(loadedSpecial.IsFavorite);
        Assert.Equal(special.Notes, loadedSpecial.Notes);
        Assert.Equal(SessionTreeSnapshot.MaxRecentSessions, reloaded.RecentSessions!.Count);
        Assert.Equal("s-mru-54", reloaded.RecentSessions[0].SessionId);
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));

        await repo.DeleteSessionAsync("s-1");
        SessionTreeSnapshot afterDelete = await repo.LoadAsync();
        Assert.DoesNotContain(afterDelete.Sessions, s => s.Id == "s-1");
    }

    [Fact]
    public async Task NonSecretGuard_Prevents_Canary_Leak_Across_All_Fields_And_Yaml_File()
    {
        const string canary = "CANARY_SECRET_TOKEN_9F8A7B6C";
        string sessionsFile = Path.Combine(_tempDir, "sessions.yaml");
        using var repo = new YamlSessionRepository(sessionsFile);

        SessionDefinition[] badSnapshots =
        [
            new("b1", null, "n", ProtocolType.Ssh, "h", 22, new SessionOverrides(CredentialRef: canary)),
            new("b2", null, "n", ProtocolType.Ssh, "h", 22, new SessionOverrides(Proxy: new ProxyConfig(ProxyConfig.TypeSocks5, "p", 1080, canary))),
            new("b3", null, "n", ProtocolType.Ssh, "h", 22, ProtocolOptions: new Dictionary<string, string> { ["password"] = canary }),
            new("b4", null, "n", ProtocolType.Ssh, "h", 22, ProtocolOptions: new Dictionary<string, string> { ["private_key"] = canary }),
            new("b5", null, "n", ProtocolType.Ssh, "h", 22, new SessionOverrides(EnvironmentVariables: new Dictionary<string, string> { ["API_TOKEN"] = canary })),
        ];

        foreach (SessionDefinition bad in badSnapshots)
        {
            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => repo.SaveAsync(new SessionTreeSnapshot(1, [], [bad])));
            Assert.DoesNotContain(canary, ex.Message, StringComparison.Ordinal);
        }

        Assert.False(File.Exists(sessionsFile));

        var valid = new SessionDefinition("ok", null, "ok", ProtocolType.Ssh, "10.0.0.2", 22,
            new SessionOverrides(CredentialRef: "vault:safe-id-123"));
        await repo.SaveAsync(new SessionTreeSnapshot(1, [], [valid]));

        string yaml = await File.ReadAllTextAsync(sessionsFile);
        Assert.DoesNotContain(canary, yaml, StringComparison.Ordinal);
        Assert.Contains("vault:safe-id-123", yaml, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    [Fact]
    public async Task NonSecretGuard_Rejects_OAuth_Aws_Token_And_Hyphenated_Key_Names()
    {
        const string canary = "CANARY_SECRET_9988";
        string sessionsFile = Path.Combine(_tempDir, "guard-keys.yaml");
        using var repo = new YamlSessionRepository(sessionsFile);
        string[] forbiddenKeys = ["client_secret", "aws_secret_access_key", "auth_token", "access_token", "private-key"];

        foreach (string key in forbiddenKeys)
        {
            var inOptions = new SessionDefinition("s-opt", null, "n", ProtocolType.Ssh, "h", 22,
                ProtocolOptions: new Dictionary<string, string> { [key] = canary });
            var inEnv = new SessionDefinition("s-env", null, "n", ProtocolType.Ssh, "h", 22,
                new SessionOverrides(EnvironmentVariables: new Dictionary<string, string> { [key] = canary }));

            InvalidOperationException exOpt = await Assert.ThrowsAsync<InvalidOperationException>(
                () => repo.SaveAsync(new SessionTreeSnapshot(1, [], [inOptions])));
            InvalidOperationException exEnv = await Assert.ThrowsAsync<InvalidOperationException>(
                () => repo.SaveAsync(new SessionTreeSnapshot(1, [], [inEnv])));

            Assert.DoesNotContain(canary, exOpt.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(canary, exEnv.Message, StringComparison.Ordinal);
        }

        Assert.False(File.Exists(sessionsFile));
    }

    [Fact]
    public void FuzzySearch_Matches_Child_Sessions_By_Inherited_Parent_Folder_Tags()
    {
        var grandparent = new SessionFolder("f-gp", null, "Finance",
            Overrides: new SessionOverrides(Tags: ["pci-dss"]));
        var parent = new SessionFolder("f-p", "f-gp", "Payments",
            Overrides: new SessionOverrides(Tags: ["eu-tier1"]));
        var child = new SessionDefinition("s-pay", "f-p", "ledger-api", ProtocolType.Ssh, "10.50.0.10", 22,
            Overrides: new SessionOverrides(Tags: ["dotnet"]));
        var unrelated = new SessionDefinition("s-other", null, "sandbox", ProtocolType.Ssh, "10.99.0.1", 22);

        var snapshot = new SessionTreeSnapshot(1, [grandparent, parent], [child, unrelated]);
        var search = new SessionSearchService();

        SessionSearchHit gpTagHit = Assert.Single(search.FuzzySearch(snapshot, "pci-dss"));
        Assert.Equal("s-pay", gpTagHit.Session.Id);

        SessionSearchHit parentTagHit = Assert.Single(search.FuzzySearch(snapshot, "eu-tier1"));
        Assert.Equal("s-pay", parentTagHit.Session.Id);
    }

    [Fact]
    public async Task Benchmark_10000_Sessions_Load_Under_200ms_And_FuzzySearch_Under_30ms()
    {
        string sessionsFile = Path.Combine(_tempDir, "bench-10k.yaml");
        using var repo = new YamlSessionRepository(sessionsFile);
        await repo.SaveAsync(BuildBenchmarkSnapshot(10_000));

        for (int w = 0; w < 2; w++)
        {
            SessionTreeSnapshot warm = await repo.LoadAsync();
            Assert.Equal(10_000, warm.Sessions.Count);
            Assert.NotEmpty(repo.FuzzySearch(warm, "eu edge 042", 50));
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        double[] loadSamples = new double[3];
        double[] searchSamples = new double[3];
        SessionTreeSnapshot loaded = SessionTreeSnapshot.Empty;
        IReadOnlyList<SessionSearchHit> hits = [];
        for (int i = 0; i < 3; i++)
        {
            var sw = Stopwatch.StartNew();
            loaded = await repo.LoadAsync();
            sw.Stop();
            loadSamples[i] = sw.Elapsed.TotalMilliseconds;

            sw.Restart();
            hits = repo.FuzzySearch(loaded, "eu edge 99", 100);
            sw.Stop();
            searchSamples[i] = sw.Elapsed.TotalMilliseconds;
        }

        Array.Sort(loadSamples);
        Array.Sort(searchSamples);
        double bestLoadMs = loadSamples[0];
        double bestSearchMs = searchSamples[0];
        _output.WriteLine($"M2-01 10k Best-of-3 Benchmark: Load={bestLoadMs:F2} ms (<200 ms), FuzzySearch={bestSearchMs:F2} ms (<30 ms)");

        Assert.Equal(10_000, loaded.Sessions.Count);
        Assert.NotEmpty(hits);
        Assert.True(bestLoadMs < 200.0, $"10k YAML Load best-of-3 took {bestLoadMs:F2} ms (limit < 200 ms).");
        Assert.True(bestSearchMs < 30.0, $"10k FuzzySearch best-of-3 took {bestSearchMs:F2} ms (limit < 30 ms).");
    }

    private static SessionTreeSnapshot BuildBenchmarkSnapshot(int count)
    {
        var folders = new SessionFolder[24];
        for (int i = 0; i < folders.Length; i++)
        {
            folders[i] = new SessionFolder($"f-{i}", i >= 4 ? $"f-{i % 4}" : null, $"Region-{i % 4}-Zone-{i}",
                Overrides: new SessionOverrides(Username: "ops"));
        }

        var sessions = new SessionDefinition[count];
        for (int i = 0; i < count; i++)
        {
            sessions[i] = new SessionDefinition(
                $"s-{i:D5}", $"f-{i % folders.Length}", i % 10 == 0 ? $"eu-edge-{i:D4}" : $"core-node-{i:D4}",
                (ProtocolType)(i % 6), $"10.{(i / 256) % 255}.{i % 255}.{(i % 200) + 1}", 22,
                new SessionOverrides(CredentialRef: $"vault:k-{i:D5}", Tags: ["prod", i % 2 == 0 ? "edge" : "core"]),
                IsFavorite: i % 50 == 0);
        }

        return new SessionTreeSnapshot(1, folders, sessions);
    }
}
