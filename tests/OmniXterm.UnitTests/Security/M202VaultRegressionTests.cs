using System.Buffers.Binary;
using System.Security.Cryptography;
using OmniXterm.Contracts.Security;
using OmniXterm.Core.Security;
using OmniXterm.Protocols.Local.Security;
using Xunit;

namespace OmniXterm.UnitTests.Security;

public sealed class M202VaultRegressionTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"oxv-reg-{Guid.NewGuid():N}");

    public M202VaultRegressionTests()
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

    [Theory]
    [InlineData(32, 1, 0x40000000)]
    [InlineData(524_289, 1, 1)]
    [InlineData(int.MaxValue, 1, 1)]
    [InlineData(64, 65, 1)]
    [InlineData(512, 1, 65)]
    [InlineData(64, 0, 1)]
    public async Task UntrustedVaultHeader_OverflowOrExcessiveKdf_FailsFastOnUnlock(
        int memoryKiB,
        int iterations,
        int parallelism)
    {
        var vaultPath = Path.Combine(_tempDir, $"untrusted-{Guid.NewGuid():N}.oxv");
        var options = new VaultOptions(vaultPath, Argon2MemoryKiB: 32, Argon2Iterations: 1, Argon2Parallelism: 1);
        using (var vault = new VaultService(options, new StubDataProtector(false), new StubUnlockProvider(), new NoOpLockMonitor()))
        {
            await vault.CreateAsync("Master#1".AsMemory());
        }

        var bytes = await File.ReadAllBytesAsync(vaultPath);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8, 4), memoryKiB);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12, 4), iterations);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16, 4), parallelism);
        SHA256.HashData(
            bytes.AsSpan(0, bytes.Length - VaultEnvelope.IntegrityDigestSize),
            bytes.AsSpan(bytes.Length - VaultEnvelope.IntegrityDigestSize));
        await File.WriteAllBytesAsync(vaultPath, bytes);

        using var reopened = new VaultService(options, new StubDataProtector(false), new StubUnlockProvider(), new NoOpLockMonitor());
        await Assert.ThrowsAnyAsync<CryptographicException>(() => reopened.UnlockAsync("Master#1".AsMemory()));
        Assert.False(reopened.IsUnlocked);
    }

    [Theory]
    [InlineData(32, 1, 0x40000000)]
    [InlineData(int.MaxValue, 1, 4)]
    public void Argon2idDeriveKey_OverflowOrExcessiveParameters_ThrowsArgumentOutOfRangeWithoutDivideByZero(
        int memoryKiB,
        int iterations,
        int parallelism)
    {
        var password = "pw"u8.ToArray();
        var salt = new byte[16];
        var output = new byte[32];

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Argon2Kdf.DeriveKey(password, salt, memoryKiB, iterations, parallelism, output));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QuickUnlockBlob_FlippingRequireUserVerificationByte5_IsRejected(bool initialRequireVerification)
    {
        var vaultPath = Path.Combine(_tempDir, $"quick-byte5-{initialRequireVerification}.oxv");
        var quickPath = $"{vaultPath}.quick";
        var options = new VaultOptions(vaultPath, quickPath, Argon2MemoryKiB: 32, Argon2Iterations: 1, Argon2Parallelism: 1);
        IDataProtector protector = OperatingSystem.IsWindows()
            ? new WindowsDataProtector()
            : new StubDataProtector(isSupported: true);
        var unlockProvider = new StubUnlockProvider(isAvailable: true, () => PlatformUnlockResult.Verified);

        using var vault = new VaultService(options, protector, unlockProvider, new NoOpLockMonitor());
        await vault.CreateAsync("QuickByte5#1".AsMemory());
        await vault.EnableQuickUnlockAsync(requireUserVerification: initialRequireVerification);
        vault.Lock();

        var quickBytes = await File.ReadAllBytesAsync(quickPath);
        Assert.Equal(initialRequireVerification ? (byte)1 : (byte)0, quickBytes[5]);
        quickBytes[5] ^= 0x01;
        await File.WriteAllBytesAsync(quickPath, quickBytes);

        Assert.False(await vault.TryQuickUnlockAsync());
        Assert.False(vault.IsUnlocked);
    }
}
