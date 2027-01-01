using OmniXterm.Contracts.Config;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Config;
using OmniXterm.Core.Sessions;
using Xunit;

namespace OmniXterm.UnitTests.Sessions;

public sealed class YamlSessionRepositoryTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _sessionsPath;

    public YamlSessionRepositoryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "OmniXterm_YamlRepoTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _sessionsPath = Path.Combine(_tempDir, "sessions.yaml");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Save_And_Load_RoundTrips_Full_Tree_And_Leaves_No_Temp_Files()
    {
        var folder = new SessionFolder(
            "f-prod",
            null,
            "Production",
            ColorHex: "#D32F2F",
            Overrides: new SessionOverrides(
                Username: "ops",
                CredentialRef: "vault:7f9c1b2e-4a12-4c11-9a10-1234567890ab",
                Proxy: new ProxyConfig(ProxyConfig.TypeSocks5, "127.0.0.1", 1080, "wincred:proxy-01"),
                ThemeName: "FluentDark",
                FontFamily: "Cascadia Code",
                FontSize: 13.5,
                SftpAutoOpen: true,
                X11Forwarding: false,
                KeepAliveSeconds: 45,
                Tags: ["prod", "critical"],
                EnvironmentVariables: new Dictionary<string, string> { ["TERM"] = "xterm-256color" }));

        var session = new SessionDefinition(
            "s-web01",
            "f-prod",
            "web-01 \"primary\"",
            ProtocolType.Ssh,
            "10.10.0.15",
            22,
            Overrides: new SessionOverrides(
                CredentialRef: "keepass:db/web01",
                Tags: ["nginx"]),
            IsFavorite: true,
            Notes: "Line 1\nLine 2: check #hash",
            ProtocolOptions: new Dictionary<string, string>
            {
                [ProtocolOptionKeys.AllowLegacyCrypto] = "false",
                ["keep_alive_seconds"] = "30",
            });

        var recent = new RecentSessionEntry("s-web01", new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var original = new SessionTreeSnapshot(1, [folder], [session], [recent]);

        using var repo = new YamlSessionRepository(_sessionsPath);
        await repo.SaveAsync(original);
        // Save a second time to exercise File.Replace over an existing file
        await repo.SaveAsync(original);

        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));

        SessionTreeSnapshot loaded = await repo.LoadAsync();
        Assert.Equal(1, loaded.SchemaVersion);
        Assert.Single(loaded.Folders);
        Assert.Single(loaded.Sessions);
        Assert.NotNull(loaded.RecentSessions);
        Assert.Single(loaded.RecentSessions);

        SessionFolder loadedFolder = loaded.Folders[0];
        Assert.Equal("f-prod", loadedFolder.Id);
        Assert.Equal("#D32F2F", loadedFolder.ColorHex);
        Assert.Equal("ops", loadedFolder.Overrides?.Username);
        Assert.Equal(ProxyConfig.TypeSocks5, loadedFolder.Overrides?.Proxy?.Type);
        Assert.Equal(1080, loadedFolder.Overrides?.Proxy?.Port);
        Assert.Equal(["prod", "critical"], loadedFolder.Overrides?.Tags);
        Assert.Equal("xterm-256color", loadedFolder.Overrides?.EnvironmentVariables?["TERM"]);

        SessionDefinition loadedSession = loaded.Sessions[0];
        Assert.Equal(session.Name, loadedSession.Name);
        Assert.Equal(session.Notes, loadedSession.Notes);
        Assert.True(loadedSession.IsFavorite);
        Assert.Equal("false", loadedSession.ProtocolOptions?[ProtocolOptionKeys.AllowLegacyCrypto]);
        Assert.Equal("s-web01", loaded.RecentSessions[0].SessionId);
    }

    [Fact]
    public async Task Load_Parses_HandWritten_FR01_Yaml_With_Comments_And_Block_Scalars()
    {
        string yaml = """
            # User-maintained sessions file
            schema_version: 1
            folders:
              - id: "f-prod"
                parent_id: null
                name: "Production"
                color_hex: "#D32F2F"
                overrides:
                  tags:
                    - "prod"
                    - "tier1"
                  sftp_auto_open: true
                  x11_forwarding: false
                  proxy_jump_session_id: "s-bastion"
            sessions:
              - id: "s-web01"
                folder_id: "f-prod"
                name: "web-01"
                protocol: "Ssh"
                host: "10.10.0.15"
                port: 22
                username: "ops"
                credential_ref: "vault:7f9c1b2e-4a12-4c11-9a10-1234567890ab"
                tags: ["nginx"]
                is_favorite: true
                notes: |
                  Primary web server
                  Managed via Git
                protocol_options:
                  allow_legacy_crypto: false
                  keep_alive_seconds: 30
            """;

        await File.WriteAllTextAsync(_sessionsPath, yaml);

        using var repo = new YamlSessionRepository(_sessionsPath);
        SessionTreeSnapshot snapshot = await repo.LoadAsync();

        Assert.Single(snapshot.Folders);
        Assert.Single(snapshot.Sessions);
        Assert.Equal(["prod", "tier1"], snapshot.Folders[0].Overrides?.Tags);
        Assert.Equal(ProxyConfig.TypeJumpHost, snapshot.Folders[0].Overrides?.Proxy?.Type);
        Assert.Equal("s-bastion", snapshot.Folders[0].Overrides?.Proxy?.JumpSessionId);

        SessionDefinition s = snapshot.Sessions[0];
        Assert.Equal("ops", s.Overrides?.Username);
        Assert.Equal("vault:7f9c1b2e-4a12-4c11-9a10-1234567890ab", s.Overrides?.CredentialRef);
        Assert.Equal(["nginx"], s.Overrides?.Tags);
        Assert.Equal("Primary web server\nManaged via Git", s.Notes);
        Assert.True(s.IsFavorite);
    }

    [Fact]
    public async Task Crud_Favorites_And_Mru_Recent_History_Work_EndToEnd()
    {
        string baseDir = Path.Combine(_tempDir, "portable-app");
        Directory.CreateDirectory(baseDir);
        await File.WriteAllTextAsync(Path.Combine(baseDir, IAppDataPathResolver.PortableMarkerFileName), string.Empty);

        var pathResolver = new AppDataPathResolver(baseDir);
        using var repo = new YamlSessionRepository(pathResolver);

        await repo.AddFolderAsync(new SessionFolder("f-root", null, "Root"));
        await repo.AddFolderAsync(new SessionFolder("f-sub", "f-root", "Sub"));

        for (int i = 0; i < 55; i++)
        {
            await repo.AddSessionAsync(new SessionDefinition(
                $"s-{i:D2}",
                "f-sub",
                $"server-{i:D2}",
                ProtocolType.Ssh,
                $"10.0.0.{i + 1}",
                22));
            await repo.RecordRecentSessionAsync($"s-{i:D2}", DateTimeOffset.UtcNow.AddMinutes(i));
        }

        // Recording s-05 again moves it to the top without duplicating
        SessionTreeSnapshot afterMru = await repo.RecordRecentSessionAsync("s-05");
        Assert.NotNull(afterMru.RecentSessions);
        Assert.Equal(SessionTreeSnapshot.MaxRecentSessions, afterMru.RecentSessions.Count);
        Assert.Equal("s-05", afterMru.RecentSessions[0].SessionId);
        Assert.Single(afterMru.RecentSessions, r => r.SessionId == "s-05");

        SessionTreeSnapshot afterFav = await repo.SetFavoriteAsync("s-10", true);
        Assert.Single(SessionTreeOperations.GetFavorites(afterFav), s => s.Id == "s-10");

        // Non-recursive delete on non-empty folder must fail
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.DeleteFolderAsync("f-root", recursive: false));

        // Cycle prevention on UpdateFolder
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repo.UpdateFolderAsync(new SessionFolder("f-root", "f-sub", "Root")));

        // Recursive delete removes subtree, sessions, and prunes MRU
        SessionTreeSnapshot afterDelete = await repo.DeleteFolderAsync("f-root", recursive: true);
        Assert.Empty(afterDelete.Folders);
        Assert.Empty(afterDelete.Sessions);
        Assert.Empty(afterDelete.RecentSessions!);
        Assert.True(File.Exists(Path.Combine(baseDir, "data", "sessions.yaml")));
    }

    [Fact]
    public async Task NonSecretGuard_Rejects_Plaintext_Secrets_And_Never_Writes_Secret_Fields()
    {
        using var repo = new YamlSessionRepository(_sessionsPath);

        var rawPasswordCredRef = new SessionDefinition(
            "s-bad-1",
            null,
            "bad1",
            ProtocolType.Ssh,
            "10.0.0.1",
            22,
            Overrides: new SessionOverrides(CredentialRef: "hunter2-plaintext-password"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repo.SaveAsync(new SessionTreeSnapshot(1, [], [rawPasswordCredRef])));
        Assert.False(File.Exists(_sessionsPath));

        var secretInOptions = new SessionDefinition(
            "s-bad-2",
            null,
            "bad2",
            ProtocolType.Ssh,
            "10.0.0.1",
            22,
            ProtocolOptions: new Dictionary<string, string> { ["password"] = "super-secret" });

        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repo.SaveAsync(new SessionTreeSnapshot(1, [], [secretInOptions])));
        Assert.DoesNotContain("super-secret", ex.Message, StringComparison.Ordinal);

        var secretKeyInEnv = new SessionDefinition(
            "s-bad-3",
            null,
            "bad3",
            ProtocolType.Ssh,
            "10.0.0.1",
            22,
            Overrides: new SessionOverrides(
                EnvironmentVariables: new Dictionary<string, string> { ["private_key"] = "-----BEGIN KEY-----" }));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repo.SaveAsync(new SessionTreeSnapshot(1, [], [secretKeyInEnv])));

        // Valid snapshot serialization guard: no "password:" or "private_key:" fields in sessions.yaml
        var valid = new SessionDefinition(
            "s-ok",
            null,
            "ok",
            ProtocolType.Ssh,
            "10.0.0.1",
            22,
            Overrides: new SessionOverrides(CredentialRef: "vault:abc-123"));
        await repo.SaveAsync(new SessionTreeSnapshot(1, [], [valid]));

        string writtenYaml = await File.ReadAllTextAsync(_sessionsPath);
        Assert.DoesNotContain("password:", writtenYaml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("private_key:", writtenYaml, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("client_secret")]
    [InlineData("aws_secret_access_key")]
    [InlineData("secret_key")]
    [InlineData("auth_token")]
    [InlineData("access_token")]
    [InlineData("private-key")]
    public async Task NonSecretGuard_Rejects_Secret_Key_Fragments_In_Options_And_EnvVars(string forbiddenKey)
    {
        using var repo = new YamlSessionRepository(_sessionsPath);

        var inOptions = new SessionDefinition(
            "s-opt",
            null,
            "opt",
            ProtocolType.Ssh,
            "10.0.0.1",
            22,
            ProtocolOptions: new Dictionary<string, string> { [forbiddenKey] = "canary-value" });

        InvalidOperationException optEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repo.SaveAsync(new SessionTreeSnapshot(1, [], [inOptions])));
        Assert.DoesNotContain("canary-value", optEx.Message, StringComparison.Ordinal);

        var inEnv = new SessionDefinition(
            "s-env",
            null,
            "env",
            ProtocolType.Ssh,
            "10.0.0.1",
            22,
            Overrides: new SessionOverrides(
                EnvironmentVariables: new Dictionary<string, string> { [forbiddenKey] = "canary-value" }));

        InvalidOperationException envEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repo.SaveAsync(new SessionTreeSnapshot(1, [], [inEnv])));
        Assert.DoesNotContain("canary-value", envEx.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(_sessionsPath));
    }
}
