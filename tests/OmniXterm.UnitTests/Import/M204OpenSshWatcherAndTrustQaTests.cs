using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Config;
using OmniXterm.Core.Sessions.OpenSsh;
using Xunit;

namespace OmniXterm.UnitTests.Import;

public sealed class M204OpenSshWatcherAndTrustQaTests : IDisposable
{
    private readonly string _tempDir;

    public M204OpenSshWatcherAndTrustQaTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "OmniXterm_M204_WatchTrust_" + Guid.NewGuid().ToString("N"));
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
    public async Task ProxyCommand_Without_TrustStore_Is_Never_Trusted_And_ProxyCommandNone_Suppresses_Warning()
    {
        string configPath = Path.Combine(_tempDir, "proxy_cmd_config");
        await File.WriteAllTextAsync(configPath, """
            Host proxied-app
                HostName 192.0.2.80
                ProxyCommand ssh -W %h:%p jump.example

            Host direct-app
                HostName 192.0.2.81
                ProxyCommand none

            Host *
                ProxyCommand ssh -W %h:%p default-jump.example
            """);

        var parser = new OpenSshConfigParser();
        OpenSshConfigSnapshot snapshot = await parser.ParseAsync(configPath);

        SessionDefinition proxied = Assert.Single(snapshot.Sessions, s => s.Name == "proxied-app");
        Assert.Equal("false", proxied.ProtocolOptions?[ProtocolOptionKeys.ProxyCommandTrusted]);
        string? hash = proxied.ProtocolOptions?[ProtocolOptionKeys.ProxyCommandSha256];
        Assert.NotNull(hash);
        Assert.Equal(64, hash.Length);
        Assert.Contains(snapshot.Warnings, w => w.Message.Contains("proxied-app", StringComparison.Ordinal));

        SessionDefinition direct = Assert.Single(snapshot.Sessions, s => s.Name == "direct-app");
        Assert.False(direct.ProtocolOptions?.ContainsKey(ProtocolOptionKeys.ProxyCommand) ?? false);
        Assert.DoesNotContain(snapshot.Warnings, w => w.Message.Contains("direct-app", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LocalTrustProxyCommandStore_Persists_Sha256_In_LocalTrustJson_Across_Instances()
    {
        string baseDir = Path.Combine(_tempDir, "app");
        string roaming = Path.Combine(_tempDir, "roaming");
        string local = Path.Combine(_tempDir, "local");
        Directory.CreateDirectory(baseDir);

        var resolver = new AppDataPathResolver(baseDir, roaming, local);
        const string cmd = "ssh -W %h:%p bastion.example";

        string trustPath;
        string expectedHash;
        using (var store1 = new LocalTrustProxyCommandStore(resolver))
        {
            trustPath = store1.TrustFilePath;
            Assert.Equal("local-trust.json", Path.GetFileName(trustPath));

            expectedHash = store1.ComputeCommandHash(cmd);
            Assert.Equal(64, expectedHash.Length);
            Assert.Equal(expectedHash, store1.ComputeCommandHash(cmd));

            Assert.False(await store1.IsTrustedAsync(cmd));
            await store1.TrustAsync(cmd, "prod-*");
            Assert.True(await store1.IsTrustedAsync(cmd));
        }

        // Reload in a brand-new instance
        using (var store2 = new LocalTrustProxyCommandStore(resolver))
        {
            Assert.True(await store2.IsTrustedAsync(cmd));
            Assert.False(await store2.IsTrustedAsync(cmd + " -v"));

            IReadOnlyList<TrustedProxyCommandEntry> entries = await store2.ListTrustedAsync();
            TrustedProxyCommandEntry entry = Assert.Single(entries);
            Assert.Equal(expectedHash, entry.Sha256Hash);
            Assert.Equal("prod-*", entry.HostPattern);

            await store2.RevokeAsync(cmd);
            Assert.False(await store2.IsTrustedAsync(cmd));
            Assert.Empty(await store2.ListTrustedAsync());
        }
    }

    [Fact]
    public async Task Watcher_Debounces_Rapid_Burst_Edits_Handles_Delete_And_Disposes_Cleanly()
    {
        string sshDir = Path.Combine(_tempDir, "burst-ssh");
        Directory.CreateDirectory(sshDir);
        string configPath = Path.Combine(sshDir, "config");
        await File.WriteAllTextAsync(configPath, "Host init-node\n  HostName 192.0.2.1\n");

        var parser = new OpenSshConfigParser();
        using var watcher = new OpenSshConfigWatcher(parser, configPath, TimeSpan.FromMilliseconds(120));
        await watcher.StartAsync();

        Assert.Single(watcher.Current.Sessions, s => s.Name == "init-node");

        int reloadCount = 0;
        var finalReached = new TaskCompletionSource<OpenSshConfigSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.ConfigReloaded += snap =>
        {
            Interlocked.Increment(ref reloadCount);
            if (snap.Sessions.Any(s => s.Name == "burst-9"))
            {
                finalReached.TrySetResult(snap);
            }
        };

        // Rapid burst of 10 edits inside debounce window
        for (int i = 0; i < 10; i++)
        {
            await File.WriteAllTextAsync(configPath, $"Host burst-{i}\n  HostName 192.0.2.{10 + i}\n");
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        OpenSshConfigSnapshot burstSnap = await finalReached.Task.WaitAsync(cts.Token);
        Assert.Equal("burst-9", Assert.Single(burstSnap.Sessions).Name);
        Assert.True(reloadCount < 10, $"Expected debounced reloads < 10, observed {reloadCount}.");

        // Deleting config file reloads gracefully to empty snapshot
        var deletedReached = new TaskCompletionSource<OpenSshConfigSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.ConfigReloaded += snap =>
        {
            if (snap.Sessions.Count == 0)
            {
                deletedReached.TrySetResult(snap);
            }
        };

        File.Delete(configPath);
        OpenSshConfigSnapshot emptySnap = await deletedReached.Task.WaitAsync(cts.Token);
        Assert.Empty(emptySnap.Sessions);

        // Stop & double-dispose should not throw or emit further reloads
        int countAtStop = Volatile.Read(ref reloadCount);
        watcher.Stop();
        Assert.False(watcher.IsWatching);
        watcher.Dispose();
        watcher.Dispose();

        await File.WriteAllTextAsync(configPath, "Host after-dispose\n  HostName 192.0.2.99\n");
        await Task.Delay(250);
        Assert.Equal(countAtStop, Volatile.Read(ref reloadCount));
    }

    [Fact]
    public async Task Watcher_Explicit_ReloadAsync_Refreshes_Current_Snapshot()
    {
        string sshDir = Path.Combine(_tempDir, "manual-ssh");
        Directory.CreateDirectory(sshDir);
        string configPath = Path.Combine(sshDir, "config");
        await File.WriteAllTextAsync(configPath, "Host node-v1\n  HostName 192.0.2.10\n");

        var parser = new OpenSshConfigParser();
        using var watcher = new OpenSshConfigWatcher(parser, configPath, TimeSpan.FromMilliseconds(300));
        await watcher.ReloadAsync();
        Assert.Single(watcher.Current.Sessions, s => s.Name == "node-v1");

        await File.WriteAllTextAsync(configPath, "Host node-v2\n  HostName 192.0.2.11\n");
        await watcher.ReloadAsync();
        Assert.Single(watcher.Current.Sessions, s => s.Name == "node-v2");
    }
}
