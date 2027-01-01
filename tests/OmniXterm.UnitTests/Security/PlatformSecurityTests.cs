using System.Security.Cryptography;
using OmniXterm.Contracts.Security;
using OmniXterm.Core.Security;
using OmniXterm.Protocols.Local.Security;
using Xunit;

namespace OmniXterm.UnitTests.Security;

public sealed class PlatformSecurityTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"oxv-plat-{Guid.NewGuid():N}");

    public PlatformSecurityTests()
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
    public void WindowsDataProtector_RoundTripsOnWindowsOrThrowsPlatformNotSupportedElsewhere()
    {
        var protector = new WindowsDataProtector();
        Assert.Equal(OperatingSystem.IsWindows(), protector.IsSupported);

        var plaintext = "dpapi-master-key-material-32bytes"u8.ToArray();
        var entropy = "vault-entropy"u8.ToArray();

        if (OperatingSystem.IsWindows())
        {
            var protectedBlob = protector.Protect(plaintext, entropy);
            Assert.NotEqual(plaintext, protectedBlob);

            var unprotected = protector.Unprotect(protectedBlob, entropy);
            Assert.Equal(plaintext, unprotected);

            Assert.Throws<CryptographicException>(() => protector.Unprotect(protectedBlob, "wrong-entropy"u8));
        }
        else
        {
            Assert.Throws<PlatformNotSupportedException>(() => protector.Protect(plaintext, entropy));
            Assert.Throws<PlatformNotSupportedException>(() => protector.Unprotect(plaintext, entropy));
        }
    }

    [Fact]
    public async Task WindowsHelloUnlockProvider_HandlesAvailabilityAndVerificationGracefully()
    {
        var defaultProvider = new WindowsHelloUnlockProvider();
        Assert.False(await defaultProvider.IsAvailableAsync());
        Assert.Equal(PlatformUnlockResult.NotAvailable, await defaultProvider.RequestVerificationAsync("Unlock"));

        var customProvider = new WindowsHelloUnlockProvider(
            _ => Task.FromResult(true),
            (_, _) => Task.FromResult(PlatformUnlockResult.Verified));

        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            Assert.True(await customProvider.IsAvailableAsync());
            Assert.Equal(PlatformUnlockResult.Verified, await customProvider.RequestVerificationAsync("Unlock"));
        }
        else
        {
            Assert.False(await customProvider.IsAvailableAsync());
            Assert.Equal(PlatformUnlockResult.NotAvailable, await customProvider.RequestVerificationAsync("Unlock"));
        }
    }

    [Fact]
    public async Task QuickUnlock_FlippingRequireUserVerificationByte_FailsDpapiAuthentication()
    {
        var vaultPath = Path.Combine(_tempDir, "tamper-quick.oxv");
        var quickPath = $"{vaultPath}.quick";
        var options = new VaultOptions(vaultPath, quickPath, Argon2MemoryKiB: 32, Argon2Iterations: 1, Argon2Parallelism: 1);
        IDataProtector protector = OperatingSystem.IsWindows()
            ? new WindowsDataProtector()
            : new StubDataProtector(isSupported: true);
        var unlockProvider = new StubUnlockProvider(isAvailable: true, () => PlatformUnlockResult.Verified);

        using var vault = new VaultService(options, protector, unlockProvider, new NoOpLockMonitor());
        await vault.CreateAsync("QuickTamper#1".AsMemory());
        await vault.EnableQuickUnlockAsync(requireUserVerification: true);
        vault.Lock();

        var quickBytes = await File.ReadAllBytesAsync(quickPath);
        Assert.Equal(1, quickBytes[5]);
        quickBytes[5] = 0;
        await File.WriteAllBytesAsync(quickPath, quickBytes);

        Assert.False(await vault.TryQuickUnlockAsync());
        Assert.False(vault.IsUnlocked);
    }

    [Fact]
    public void WindowsSystemLockMonitor_ConstructsAndDisposesCleanly()
    {
        using var monitor = new WindowsSystemLockMonitor();
        Assert.Equal(OperatingSystem.IsWindows(), monitor.IsSupported);
    }

    [Fact]
    public async Task QuickUnlock_RespectsPlatformVerificationResultAndDisableRemovesBlob()
    {
        var vaultPath = Path.Combine(_tempDir, "quick.oxv");
        var options = new VaultOptions(vaultPath, Argon2MemoryKiB: 32, Argon2Iterations: 1, Argon2Parallelism: 1);
        var protector = new StubDataProtector(isSupported: true);
        var verificationResult = PlatformUnlockResult.Canceled;
        var unlockProvider = new StubUnlockProvider(
            isAvailable: true,
            () => verificationResult);

        using var vault = new VaultService(options, protector, unlockProvider, new NoOpLockMonitor());
        await vault.CreateAsync("QuickPass#1".AsMemory());
        await vault.SetSecretAsync("k1", "Key", SecretKind.ApiToken, null, "secret-123"u8.ToArray());
        await vault.EnableQuickUnlockAsync(requireUserVerification: true);
        Assert.True(vault.IsQuickUnlockEnabled);

        vault.Lock();
        Assert.False(await vault.TryQuickUnlockAsync());
        Assert.False(vault.IsUnlocked);

        verificationResult = PlatformUnlockResult.Verified;
        Assert.True(await vault.TryQuickUnlockAsync());
        Assert.True(vault.IsUnlocked);

        await vault.DisableQuickUnlockAsync();
        Assert.False(vault.IsQuickUnlockEnabled);
        vault.Lock();
        Assert.False(await vault.TryQuickUnlockAsync());
    }
}
