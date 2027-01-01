using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Config;
using OmniXterm.Core.Sessions.OpenSsh;
using Xunit;

namespace OmniXterm.UnitTests.Import;

public sealed class OpenSshConfigTests : IDisposable
{
    private readonly string _tempDir;

    public OpenSshConfigTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "OmniXterm_OpenSshTests_" + Guid.NewGuid().ToString("N"));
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
    public async Task ParseAsync_Resolves_Hosts_Wildcards_Includes_ProxyJump_And_FirstMatchWins()
    {
        string sshDir = Path.Combine(_tempDir, ".ssh");
        string confD = Path.Combine(sshDir, "config.d");
        Directory.CreateDirectory(confD);

        string mainConfig = Path.Combine(sshDir, "config");
        string extraConf = Path.Combine(confD, "10-prod.conf");

        await File.WriteAllTextAsync(extraConf, """
            Host prod-web
                HostName 10.10.0.15
                Port 2222
                User deploy
                IdentityFile ~/.ssh/id_ed25519
                ProxyJump jumpuser@bastion.internal:2200
                ForwardAgent yes
                ForwardX11 yes
                LocalForward 8080 127.0.0.1:80
                DynamicForward 1080
            """);

        await File.WriteAllTextAsync(mainConfig, """
            Include config.d/*.conf
            Include nonexistent/*.conf

            Host bastion
                HostName 192.0.2.5
                User jumpuser

            Host prod-* !prod-web
                User fallback-prod
                Port 2201

            Host prod-db
                HostName %h.internal.example

            Host *
                User default-user
                Port 22
                ServerAliveInterval 45
            """);

        var parser = new OpenSshConfigParser();
        OpenSshConfigSnapshot snapshot = await parser.ParseAsync(mainConfig);

        Assert.Equal("OpenSSH Config", snapshot.VirtualFolder.Name);
        Assert.True(snapshot.VirtualFolder.IsReadOnly);
        Assert.Equal(3, snapshot.Sessions.Count);

        SessionDefinition prodWeb = Assert.Single(snapshot.Sessions, s => s.Name == "prod-web");
        Assert.Equal("10.10.0.15", prodWeb.Host);
        Assert.Equal(2222, prodWeb.Port);
        Assert.Equal("deploy", prodWeb.Overrides?.Username);
        Assert.Equal(45, prodWeb.Overrides?.KeepAliveSeconds);
        Assert.True(prodWeb.Overrides?.X11Forwarding);
        Assert.Equal(ProxyConfig.TypeJumpHost, prodWeb.Overrides?.Proxy?.Type);
        Assert.Equal("bastion.internal", prodWeb.Overrides?.Proxy?.Host);
        Assert.Equal(2200, prodWeb.Overrides?.Proxy?.Port);
        Assert.Equal("~/.ssh/id_ed25519", prodWeb.ProtocolOptions?[ProtocolOptionKeys.IdentityFile]);
        Assert.Equal("true", prodWeb.ProtocolOptions?[ProtocolOptionKeys.ForwardAgent]);
        Assert.Equal("8080 127.0.0.1:80", prodWeb.ProtocolOptions?[ProtocolOptionKeys.LocalForward]);
        Assert.Equal("1080", prodWeb.ProtocolOptions?[ProtocolOptionKeys.DynamicForward]);
        Assert.True(prodWeb.IsReadOnly);

        SessionDefinition prodDb = Assert.Single(snapshot.Sessions, s => s.Name == "prod-db");
        Assert.Equal("prod-db.internal.example", prodDb.Host);
        Assert.Equal(2201, prodDb.Port);
        Assert.Equal("fallback-prod", prodDb.Overrides?.Username);

        SessionDefinition bastion = Assert.Single(snapshot.Sessions, s => s.Name == "bastion");
        Assert.Equal("192.0.2.5", bastion.Host);
        Assert.Equal(22, bastion.Port);
        Assert.Equal("jumpuser", bastion.Overrides?.Username);
    }

    [Fact]
    public async Task ParseAsync_Handles_Include_Cycles_Without_Hanging()
    {
        string sshDir = Path.Combine(_tempDir, "cyclic");
        Directory.CreateDirectory(sshDir);
        string fileA = Path.Combine(sshDir, "a.conf");
        string fileB = Path.Combine(sshDir, "b.conf");

        await File.WriteAllTextAsync(fileA, """
            Include b.conf
            Host alpha
                HostName 10.0.0.1
            """);
        await File.WriteAllTextAsync(fileB, """
            Include a.conf
            Host beta
                HostName 10.0.0.2
            """);

        var parser = new OpenSshConfigParser();
        OpenSshConfigSnapshot snapshot = await parser.ParseAsync(fileA);

        Assert.Equal(2, snapshot.Sessions.Count);
        Assert.Contains(snapshot.Warnings, w => w.Message.Contains("Cyclic Include", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ParseAsync_Never_Executes_MatchExec_And_Supports_Safe_MatchHost()
    {
        string markerFile = Path.Combine(_tempDir, "must-not-be-created.txt");
        string configPath = Path.Combine(_tempDir, "ssh_config");

        await File.WriteAllTextAsync(configPath, $"""
            Host app-01
                HostName 10.20.0.10

            Match exec "cmd /c echo pwned > \"{markerFile}\""
                User attacker
                Port 9999

            Match host 10.20.0.*
                User ops-team
                Port 2222
            """);

        var parser = new OpenSshConfigParser();
        OpenSshConfigSnapshot snapshot = await parser.ParseAsync(configPath);

        Assert.False(File.Exists(markerFile));
        Assert.Contains(snapshot.Warnings, w => w.Message.Contains("Match exec", StringComparison.OrdinalIgnoreCase));

        SessionDefinition app01 = Assert.Single(snapshot.Sessions);
        Assert.Equal("ops-team", app01.Overrides?.Username);
        Assert.Equal(2222, app01.Port);
    }

    [Fact]
    public async Task ProxyCommand_Requires_Explicit_Sha256_Consent_In_LocalTrustJson()
    {
        string configDir = Path.Combine(_tempDir, "appdata");
        string roaming = Path.Combine(_tempDir, "roaming");
        string local = Path.Combine(_tempDir, "local");
        Directory.CreateDirectory(configDir);
        var pathResolver = new AppDataPathResolver(configDir, roaming, local);

        using var trustStore = new LocalTrustProxyCommandStore(pathResolver);
        var parser = new OpenSshConfigParser(trustStore);

        string sshConfig = Path.Combine(_tempDir, "proxy_config");
        const string cmdV1 = "ssh -W %h:%p bastion";
        await File.WriteAllTextAsync(sshConfig, $"""
            Host internal-app
                HostName 10.50.0.5
                ProxyCommand {cmdV1}
            """);

        // 1. Unconsented by default
        OpenSshConfigSnapshot beforeConsent = await parser.ParseAsync(sshConfig);
        SessionDefinition sessionBefore = Assert.Single(beforeConsent.Sessions);
        Assert.Equal(cmdV1, sessionBefore.ProtocolOptions?[ProtocolOptionKeys.ProxyCommand]);
        Assert.Equal("false", sessionBefore.ProtocolOptions?[ProtocolOptionKeys.ProxyCommandTrusted]);
        Assert.Equal(trustStore.ComputeCommandHash(cmdV1), sessionBefore.ProtocolOptions?[ProtocolOptionKeys.ProxyCommandSha256]);
        Assert.Contains(beforeConsent.Warnings, w => w.Message.Contains("unconsented ProxyCommand", StringComparison.OrdinalIgnoreCase));

        // 2. Grant consent in local-trust.json
        await trustStore.TrustAsync(cmdV1, "internal-app");
        Assert.True(File.Exists(trustStore.TrustFilePath));
        Assert.True(await trustStore.IsTrustedAsync(cmdV1));

        OpenSshConfigSnapshot afterConsent = await parser.ParseAsync(sshConfig);
        SessionDefinition sessionAfter = Assert.Single(afterConsent.Sessions);
        Assert.Equal("true", sessionAfter.ProtocolOptions?[ProtocolOptionKeys.ProxyCommandTrusted]);
        Assert.DoesNotContain(afterConsent.Warnings, w => w.Message.Contains("unconsented ProxyCommand", StringComparison.OrdinalIgnoreCase));

        // 3. Modifying ProxyCommand invalidates hash and requires re-consent
        const string cmdV2 = "ssh -W %h:%p bastion-v2";
        await File.WriteAllTextAsync(sshConfig, $"""
            Host internal-app
                HostName 10.50.0.5
                ProxyCommand {cmdV2}
            """);

        OpenSshConfigSnapshot afterModify = await parser.ParseAsync(sshConfig);
        SessionDefinition sessionModified = Assert.Single(afterModify.Sessions);
        Assert.Equal("false", sessionModified.ProtocolOptions?[ProtocolOptionKeys.ProxyCommandTrusted]);
        Assert.NotEqual(trustStore.ComputeCommandHash(cmdV1), sessionModified.ProtocolOptions?[ProtocolOptionKeys.ProxyCommandSha256]);
        Assert.Contains(afterModify.Warnings, w => w.Message.Contains("unconsented ProxyCommand", StringComparison.OrdinalIgnoreCase));

        // 4. Revoke & fail-closed on corrupt local-trust.json
        await trustStore.RevokeAsync(cmdV1);
        Assert.False(await trustStore.IsTrustedAsync(cmdV1));

        await File.WriteAllTextAsync(trustStore.TrustFilePath, "{ corrupt json !!!");
        Assert.False(await trustStore.IsTrustedAsync(cmdV1));
    }

    [Fact]
    public async Task Watcher_Handles_Missing_Dir_And_Reloads_Debounced_Changes()
    {
        string sshDir = Path.Combine(_tempDir, "watched-ssh");
        string configPath = Path.Combine(sshDir, "config");

        var parser = new OpenSshConfigParser();
        using var watcher = new OpenSshConfigWatcher(parser, configPath, TimeSpan.FromMilliseconds(50));

        // Start when directory and config file do not yet exist
        await watcher.StartAsync();
        Assert.True(watcher.IsWatching);
        Assert.Empty(watcher.Current.Sessions);

        var reloaded = new TaskCompletionSource<OpenSshConfigSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.ConfigReloaded += snap =>
        {
            if (snap.Sessions.Count > 0)
            {
                reloaded.TrySetResult(snap);
            }
        };

        Directory.CreateDirectory(sshDir);
        await File.WriteAllTextAsync(configPath, """
            Host live-node
                HostName 10.99.0.1
                User liveops
            """);

        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        OpenSshConfigSnapshot snapshot = await reloaded.Task.WaitAsync(timeoutCts.Token);

        SessionDefinition live = Assert.Single(snapshot.Sessions);
        Assert.Equal("live-node", live.Name);
        Assert.Equal("10.99.0.1", live.Host);
        Assert.Equal("liveops", live.Overrides?.Username);

        watcher.Stop();
        Assert.False(watcher.IsWatching);
    }

    [Fact]
    public async Task ParseAsync_Rejects_Relative_Include_PathEscape_And_Enforces_GlobCap()
    {
        string sshDir = Path.Combine(_tempDir, "bounded-ssh");
        string manyDir = Path.Combine(sshDir, "many");
        Directory.CreateDirectory(manyDir);

        string escapedFile = Path.Combine(_tempDir, "escaped.conf");
        await File.WriteAllTextAsync(escapedFile, """
            Host escaped-host
                HostName 10.99.99.99
            """);

        for (int i = 0; i < 270; i++)
        {
            await File.WriteAllTextAsync(
                Path.Combine(manyDir, $"h-{i:D3}.conf"),
                $"Host cap-host-{i:D3}\n    HostName 10.0.{(i / 250) + 1}.{(i % 250) + 1}\n");
        }

        string configPath = Path.Combine(sshDir, "config");
        await File.WriteAllTextAsync(configPath, """
            Include ../escaped.conf
            Include ../*.conf
            Include many/*.conf
            """);

        var parser = new OpenSshConfigParser();
        OpenSshConfigSnapshot snapshot = await parser.ParseAsync(configPath);

        Assert.DoesNotContain(snapshot.Sessions, s => s.Name == "escaped-host");
        Assert.Contains(snapshot.Warnings, w => w.Message.Contains("escapes the SSH config directory", StringComparison.OrdinalIgnoreCase));
        Assert.True(snapshot.Sessions.Count <= 256);
        Assert.Contains(snapshot.Warnings, w => w.Message.Contains("truncated", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task LocalTrustProxyCommandStore_FailsClosed_On_Crafted_Null_Entries()
    {
        string trustFile = Path.Combine(_tempDir, "crafted-local-trust.json");
        await File.WriteAllTextAsync(trustFile, """
            {
              "schemaVersion": 1,
              "trustedProxyCommands": [
                null,
                { "sha256Hash": "deadbeef", "commandTemplate": null, "approvedAtUtc": "2026-01-01T00:00:00Z" },
                { "sha256Hash": null, "commandTemplate": "ssh -W %h:%p bastion", "approvedAtUtc": "2026-01-01T00:00:00Z" }
              ]
            }
            """);

        using var store = new LocalTrustProxyCommandStore(trustFile);
        Assert.False(await store.IsTrustedAsync("ssh -W %h:%p bastion"));
        Assert.Empty(await store.ListTrustedAsync());

        await store.RevokeAsync("ssh -W %h:%p bastion");
        await store.TrustAsync("ssh -W %h:%p safe-bastion");
        Assert.True(await store.IsTrustedAsync("ssh -W %h:%p safe-bastion"));
        Assert.Single(await store.ListTrustedAsync());
    }

    [Fact]
    public async Task Watcher_ConcurrentReload_And_Dispose_Never_Throws_Or_Fires_PostDispose_Callbacks()
    {
        var parseEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowParseExit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakeParser = new BlockingOpenSshConfigParser(parseEntered, allowParseExit);

        string configPath = Path.Combine(_tempDir, "race-ssh", "config");
        var watcher = new OpenSshConfigWatcher(fakeParser, configPath, TimeSpan.FromMilliseconds(20));

        int callbacksAfterDispose = 0;
        bool disposed = false;
        watcher.ConfigReloaded += _ =>
        {
            if (Volatile.Read(ref disposed))
            {
                Interlocked.Increment(ref callbacksAfterDispose);
            }
        };

        Task reloadTask = watcher.ReloadAsync();
        await parseEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Volatile.Write(ref disposed, true);
        watcher.Dispose();
        allowParseExit.SetResult();

        await reloadTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, callbacksAfterDispose);
    }

    [Fact]
    public async Task ParseAsync_Malformed_ProxyJump_Emits_Warning_Without_Throwing()
    {
        string configPath = Path.Combine(_tempDir, "bad-proxyjump.conf");
        await File.WriteAllTextAsync(configPath, """
            Host bad-jump-comma
                HostName 10.10.1.1
                ProxyJump ,

            Host bad-jump-useronly
                HostName 10.10.1.2
                ProxyJump ops@
            """);

        var parser = new OpenSshConfigParser();
        OpenSshConfigSnapshot snapshot = await parser.ParseAsync(configPath);

        Assert.Equal(2, snapshot.Sessions.Count);
        Assert.All(snapshot.Sessions, s => Assert.Null(s.Overrides?.Proxy));
        Assert.Equal(2, snapshot.Warnings.Count(w => w.Message.Contains("malformed ProxyJump", StringComparison.OrdinalIgnoreCase)));
    }

    private sealed class BlockingOpenSshConfigParser(
        TaskCompletionSource entered,
        TaskCompletionSource release) : IOpenSshConfigParser
    {
        public async Task<OpenSshConfigSnapshot> ParseAsync(string configFilePath, CancellationToken ct = default)
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return OpenSshConfigParser.CreateEmptySnapshot();
        }
    }
}
