using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;
using OmniXterm.Protocols.Ssh;
using OmniXterm.Protocols.Ssh.Pool;
using Xunit;

namespace OmniXterm.IntegrationTests.Ssh;

internal static class SshKeyAndAgentDockerTestHelpers
{
    public const string HarnessHost = "127.0.0.1";
    public const int TargetSshPort = 2222;
    public const string TestUsername = "testuser";
    public const string TestPassword = "TEST_ONLY_pass123";

    public static async Task BootstrapAuthorizedKeyAndVerifyRemoteFingerprintAsync(
        string knownHostsPath,
        string publicKeyAuthorizedLine,
        string expectedSha256Fingerprint,
        string remotePubPath)
    {
        string pubB64 = Convert.ToBase64String(Encoding.ASCII.GetBytes(publicKeyAuthorizedLine + "\n"));

        await using var setupPool = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15));
        await using var setupTransport = new SshNetTransport(setupPool);
        await setupTransport.ConnectAsync(
            CreatePasswordOptions(knownHostsPath),
            _ => Task.FromResult(HostKeyDecision.AcceptAndSave),
            (_, _, _) => Task.FromResult<string?>(null));

        string cmd =
            $"mkdir -p /home/testuser/.ssh && chmod 700 /home/testuser/.ssh && " +
            $"printf '%s' '{pubB64}' | base64 -d > \"{remotePubPath}\" && " +
            $"cat \"{remotePubPath}\" >> /home/testuser/.ssh/authorized_keys && " +
            $"chmod 600 /home/testuser/.ssh/authorized_keys && " +
            $"ssh-keygen -lf \"{remotePubPath}\"";

        SshExecResult result = await setupTransport.ExecuteCommandAsync(cmd, TimeSpan.FromSeconds(10));
        Assert.Equal(0, result.ExitCode);
        Assert.Contains(expectedSha256Fingerprint, result.StandardOutput, StringComparison.Ordinal);
    }

    public static async Task CleanupAuthorizedKeyAsync(string knownHostsPath, string keyTag, string remotePubPath)
    {
        await using var cleanupPool = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15));
        await using var cleanupTransport = new SshNetTransport(cleanupPool);
        await cleanupTransport.ConnectAsync(
            CreatePasswordOptions(knownHostsPath),
            _ => Task.FromResult(HostKeyDecision.AcceptOnce),
            (_, _, _) => Task.FromResult<string?>(null));

        _ = await cleanupTransport.ExecuteCommandAsync(
            $"rm -f \"{remotePubPath}\" && (grep -v \"{keyTag}\" /home/testuser/.ssh/authorized_keys || true) > /tmp/ak_{keyTag} && mv /tmp/ak_{keyTag} /home/testuser/.ssh/authorized_keys && chmod 600 /home/testuser/.ssh/authorized_keys",
            TimeSpan.FromSeconds(10));
    }

    public static SshConnectionOptions CreatePasswordOptions(string knownHostsPath) => new(
        Host: HarnessHost,
        Port: TargetSshPort,
        Username: TestUsername,
        Password: TestPassword,
        PrivateKeyBytes: null,
        PrivateKeyPassphrase: null,
        UseAgent: false,
        ForwardAgent: false,
        ForwardX11: false,
        X11Display: null,
        AllowLegacyCrypto: false,
        KeepAliveSeconds: 30,
        KnownHostsPath: knownHostsPath);

    public static SshConnectionOptions CreateKeyOrAgentOptions(
        string knownHostsPath,
        ReadOnlyMemory<byte>? privateKeyBytes,
        string? passphrase,
        bool useAgent) => new(
        Host: HarnessHost,
        Port: TargetSshPort,
        Username: TestUsername,
        Password: null,
        PrivateKeyBytes: privateKeyBytes,
        PrivateKeyPassphrase: passphrase,
        UseAgent: useAgent,
        ForwardAgent: false,
        ForwardX11: false,
        X11Display: null,
        AllowLegacyCrypto: false,
        KeepAliveSeconds: 30,
        KnownHostsPath: knownHostsPath);

    public static string CreateTempDir(string prefix)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ox-m302-int-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
            // Ignore transient cleanup locks.
        }
    }

    internal sealed class InMemoryTestVaultService : IVaultService
    {
        private readonly Dictionary<string, (SecretMetadata Meta, byte[] Bytes)> _entries = new(StringComparer.Ordinal);
        private bool _exists;
        private bool _unlocked;

        public string Scheme => CredentialSchemes.Vault;
        public bool Exists => _exists;
        public bool IsUnlocked => _unlocked;
        public bool IsQuickUnlockEnabled => false;

        public event Action<bool>? LockStateChanged;

        public Task CreateAsync(ReadOnlyMemory<char> masterPassword, CancellationToken ct = default)
        {
            _exists = true;
            _unlocked = true;
            LockStateChanged?.Invoke(true);
            return Task.CompletedTask;
        }

        public Task<bool> UnlockAsync(ReadOnlyMemory<char> masterPassword, CancellationToken ct = default)
        {
            _unlocked = true;
            LockStateChanged?.Invoke(true);
            return Task.FromResult(true);
        }

        public Task<bool> TryQuickUnlockAsync(CancellationToken ct = default) => Task.FromResult(false);
        public Task EnableQuickUnlockAsync(bool requireUserVerification = false, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisableQuickUnlockAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task RotateMasterPasswordAsync(ReadOnlyMemory<char> currentPassword, ReadOnlyMemory<char> newPassword, CancellationToken ct = default) => Task.CompletedTask;
        public void NotifyUserActivity() { }

        public Task SetSecretAsync(
            string id,
            string name,
            SecretKind kind,
            string? username,
            ReadOnlyMemory<byte> secretBytes,
            CancellationToken ct = default)
        {
            EnsureUnlocked();
            var meta = new SecretMetadata(id, name, kind, username, DateTimeOffset.UtcNow);
            _entries[id] = (meta, secretBytes.ToArray());
            return Task.CompletedTask;
        }

        public Task DeleteSecretAsync(string id, CancellationToken ct = default)
        {
            EnsureUnlocked();
            _entries.Remove(id);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<SecretMetadata>> ListSecretsAsync(CancellationToken ct = default)
        {
            EnsureUnlocked();
            return Task.FromResult<IReadOnlyList<SecretMetadata>>(_entries.Values.Select(v => v.Meta).ToList());
        }

        public Task<SecretEntry?> GetSecretAsync(string key, CancellationToken ct = default)
        {
            EnsureUnlocked();
            if (!_entries.TryGetValue(key, out (SecretMetadata Meta, byte[] Bytes) item))
            {
                return Task.FromResult<SecretEntry?>(null);
            }

            return Task.FromResult<SecretEntry?>(new SecretEntry(
                item.Meta.Id,
                item.Meta.Name,
                item.Meta.Kind,
                item.Meta.Username,
                item.Bytes.ToArray()));
        }

        public void Lock()
        {
            _unlocked = false;
            LockStateChanged?.Invoke(false);
        }

        public void Dispose()
        {
            _entries.Clear();
            _unlocked = false;
        }

        private void EnsureUnlocked()
        {
            if (!_unlocked)
            {
                throw new InvalidOperationException("Vault is locked.");
            }
        }
    }
}
