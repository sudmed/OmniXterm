using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Security;
using OmniXterm.Core.Security;
using Xunit;

namespace OmniXterm.UnitTests.Security;

public sealed class VaultServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"oxv-svc-{Guid.NewGuid():N}");

    public VaultServiceTests()
    {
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
    public async Task CreateUnlockCrudAndLockLifecycle_WorksAsExpected()
    {
        var vaultPath = Path.Combine(_tempDir, "vault.oxv");
        var options = CreateFastOptions(vaultPath);
        var lockEvents = new List<bool>();

        using (var vault = CreateVault(options))
        {
            vault.LockStateChanged += unlocked => lockEvents.Add(unlocked);
            Assert.False(vault.Exists);
            Assert.False(vault.IsUnlocked);

            await vault.CreateAsync("Correct#Pass1".AsMemory());
            Assert.True(vault.Exists);
            Assert.True(vault.IsUnlocked);

            await vault.SetSecretAsync("ssh-prod", "Production SSH", SecretKind.Password, "deploy", "P@ssw0rd!"u8.ToArray());
            await vault.SetSecretAsync("api-key", "GitHub Token", SecretKind.ApiToken, null, "ghp_12345"u8.ToArray());

            var list = await vault.ListSecretsAsync();
            Assert.Equal(2, list.Count);

            using var fetched = await vault.GetSecretAsync("ssh-prod");
            Assert.NotNull(fetched);
            Assert.Equal("P@ssw0rd!", Encoding.UTF8.GetString(fetched.SecretBytes));

            using var prefixed = await vault.GetSecretAsync("vault:api-key");
            Assert.NotNull(prefixed);
            Assert.Equal("ghp_12345", Encoding.UTF8.GetString(prefixed.SecretBytes));

            vault.Lock();
            Assert.False(vault.IsUnlocked);
            await Assert.ThrowsAsync<InvalidOperationException>(() => vault.GetSecretAsync("ssh-prod"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => vault.ListSecretsAsync());
        }

        Assert.Equal([true, false], lockEvents);

        using var reopened = CreateVault(options);
        Assert.False(await reopened.UnlockAsync("Wrong#Password".AsMemory()));
        Assert.False(reopened.IsUnlocked);

        Assert.True(await reopened.UnlockAsync("Correct#Pass1".AsMemory()));
        Assert.True(reopened.IsUnlocked);

        await reopened.DeleteSecretAsync("api-key");
        var remaining = await reopened.ListSecretsAsync();
        Assert.Single(remaining);
        Assert.Equal("ssh-prod", remaining[0].Id);
    }

    [Fact]
    public async Task RotateMasterPassword_InvalidatesOldPasswordAndPreservesSecrets()
    {
        var vaultPath = Path.Combine(_tempDir, "rotate.oxv");
        var options = CreateFastOptions(vaultPath);
        var protector = new StubDataProtector(isSupported: true);

        using (var vault = new VaultService(options, protector, new StubUnlockProvider(), new NoOpLockMonitor()))
        {
            await vault.CreateAsync("OldMaster#1".AsMemory());
            await vault.SetSecretAsync("db", "DB Root", SecretKind.Password, "root", "db-secret-42"u8.ToArray());
            await vault.EnableQuickUnlockAsync(requireUserVerification: false);

            await Assert.ThrowsAsync<CryptographicException>(() =>
                vault.RotateMasterPasswordAsync("WrongOld#1".AsMemory(), "NewMaster#2".AsMemory()));

            await vault.RotateMasterPasswordAsync("OldMaster#1".AsMemory(), "NewMaster#2".AsMemory());
        }

        using var reopened = new VaultService(options, protector, new StubUnlockProvider(), new NoOpLockMonitor());
        Assert.False(await reopened.UnlockAsync("OldMaster#1".AsMemory()));
        Assert.False(reopened.IsUnlocked);

        Assert.True(await reopened.UnlockAsync("NewMaster#2".AsMemory()));
        using var entry = await reopened.GetSecretAsync("db");
        Assert.NotNull(entry);
        Assert.Equal("db-secret-42", Encoding.UTF8.GetString(entry.SecretBytes));

        reopened.Lock();
        Assert.True(await reopened.TryQuickUnlockAsync());
        Assert.True(reopened.IsUnlocked);
    }

    [Fact]
    public async Task IdleAutoLockTimer_ResetsOnActivityAndLocksAfterTimeout()
    {
        var vaultPath = Path.Combine(_tempDir, "idle.oxv");
        var timeProvider = new ControllableTimeProvider();
        var options = new VaultOptions(
            vaultPath,
            IdleLockTimeout: TimeSpan.FromMinutes(5),
            Argon2MemoryKiB: 32,
            Argon2Iterations: 1,
            Argon2Parallelism: 1);

        using var vault = new VaultService(
            options,
            new StubDataProtector(false),
            new StubUnlockProvider(),
            new NoOpLockMonitor(),
            timeProvider);

        var lockedEvents = 0;
        vault.LockStateChanged += unlocked =>
        {
            if (!unlocked)
            {
                lockedEvents++;
            }
        };

        await vault.CreateAsync("IdleMaster#1".AsMemory());
        Assert.True(vault.IsUnlocked);

        timeProvider.Advance(TimeSpan.FromMinutes(4));
        Assert.True(vault.IsUnlocked);

        vault.NotifyUserActivity();
        timeProvider.Advance(TimeSpan.FromMinutes(4));
        Assert.True(vault.IsUnlocked);

        timeProvider.Advance(TimeSpan.FromMinutes(2));
        Assert.False(vault.IsUnlocked);
        Assert.Equal(1, lockedEvents);
    }

    [Fact]
    public async Task SystemLockMonitor_LocksVaultImmediatelyOnSessionLock()
    {
        var vaultPath = Path.Combine(_tempDir, "syslock.oxv");
        var lockMonitor = new TestSystemLockMonitor();
        using var vault = new VaultService(
            CreateFastOptions(vaultPath),
            new StubDataProtector(false),
            new StubUnlockProvider(),
            lockMonitor);

        await vault.CreateAsync("SysLock#1".AsMemory());
        Assert.True(vault.IsUnlocked);

        lockMonitor.RaiseLocked(SystemLockReason.SessionLock);
        Assert.False(vault.IsUnlocked);

        Assert.True(await vault.UnlockAsync("SysLock#1".AsMemory()));
        lockMonitor.RaiseLocked(SystemLockReason.RemoteDisconnect);
        Assert.False(vault.IsUnlocked);
    }

    private static VaultService CreateVault(VaultOptions options) =>
        new(options, new StubDataProtector(false), new StubUnlockProvider(), new NoOpLockMonitor());

    private static VaultOptions CreateFastOptions(string vaultPath) =>
        new(vaultPath, Argon2MemoryKiB: 32, Argon2Iterations: 1, Argon2Parallelism: 1);
}
