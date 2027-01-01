using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Security;
using OmniXterm.Core.Security;
using Xunit;

namespace OmniXterm.UnitTests.Security;

public sealed class VaultCryptoTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"oxv-crypto-{Guid.NewGuid():N}");

    public VaultCryptoTests()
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
    public async Task FlippingAnySingleByteInVaultFile_ThrowsCryptographicExceptionOnUnlock()
    {
        var vaultPath = Path.Combine(_tempDir, "vault.oxv");
        var options = CreateFastOptions(vaultPath);
        using (var vault = new VaultService(options, new StubDataProtector(false), new StubUnlockProvider(), new NoOpLockMonitor()))
        {
            await vault.CreateAsync("MasterPass#1".AsMemory());
            await vault.SetSecretAsync("s1", "Prod SSH", SecretKind.Password, "admin", "s3cr3t-value"u8.ToArray());
        }

        var originalBytes = await File.ReadAllBytesAsync(vaultPath);
        Assert.True(originalBytes.Length >= 112);

        for (var offset = 0; offset < originalBytes.Length; offset++)
        {
            var tampered = (byte[])originalBytes.Clone();
            tampered[offset] ^= 0x01;
            await File.WriteAllBytesAsync(vaultPath, tampered);

            using var tamperedVault = new VaultService(options, new StubDataProtector(false), new StubUnlockProvider(), new NoOpLockMonitor());
            await Assert.ThrowsAnyAsync<CryptographicException>(() => tamperedVault.UnlockAsync("MasterPass#1".AsMemory()));
            Assert.False(tamperedVault.IsUnlocked);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(20)]
    [InlineData(52)]
    [InlineData(64)]
    public void TamperingHeaderNonceCiphertextOrTagWithRecomputedTrailer_StillThrowsAuthenticationMismatch(int offset)
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var salt = RandomNumberGenerator.GetBytes(32);
        var plaintext = "{\"version\":1,\"entries\":[{\"id\":\"k1\",\"name\":\"n\",\"kind\":0,\"secretBase64\":\"YWJj\",\"updatedAtUtc\":\"2027-01-01T00:00:00Z\"}]}"u8;

        var envelope = VaultEnvelope.Encrypt(32, 1, 1, salt, key, plaintext);
        var targetOffset = Math.Min(offset, envelope.Length - VaultEnvelope.IntegrityDigestSize - 1);
        envelope[targetOffset] ^= 0x80;
        SHA256.HashData(
            envelope.AsSpan(0, envelope.Length - VaultEnvelope.IntegrityDigestSize),
            envelope.AsSpan(envelope.Length - VaultEnvelope.IntegrityDigestSize));

        Assert.Throws<AuthenticationTagMismatchException>(() =>
            VaultEnvelope.DecryptAuthenticatedPayload(envelope, key));
    }

    [Fact]
    public async Task EverySaveProducesUnique96BitNonce()
    {
        var vaultPath = Path.Combine(_tempDir, "nonces.oxv");
        var options = CreateFastOptions(vaultPath);
        var observedNonces = new List<string>();

        using var vault = new VaultService(options, new StubDataProtector(false), new StubUnlockProvider(), new NoOpLockMonitor());
        await vault.CreateAsync("MasterPass#1".AsMemory());
        observedNonces.Add(ReadNonceHex(vaultPath));

        for (var i = 0; i < 5; i++)
        {
            await vault.SetSecretAsync($"id-{i}", $"Name {i}", SecretKind.ApiToken, null, Encoding.UTF8.GetBytes($"tok-{i}"));
            observedNonces.Add(ReadNonceHex(vaultPath));
        }

        await vault.DeleteSecretAsync("id-0");
        observedNonces.Add(ReadNonceHex(vaultPath));

        await vault.RotateMasterPasswordAsync("MasterPass#1".AsMemory(), "MasterPass#2".AsMemory());
        observedNonces.Add(ReadNonceHex(vaultPath));

        Assert.Equal(observedNonces.Count, observedNonces.Distinct(StringComparer.Ordinal).Count());
        Assert.All(observedNonces, hex => Assert.Equal(24, hex.Length));
    }

    [Fact]
    public void VaultState_ClearZeroesMasterKeySaltAndSecrets()
    {
        var key = Enumerable.Repeat((byte)0x55, 32).ToArray();
        var salt = Enumerable.Repeat((byte)0x66, 32).ToArray();
        var secret = Encoding.UTF8.GetBytes("top-secret-password");
        var state = new VaultState();
        state.ApplyUnlocked(key, salt, new Dictionary<string, StoredVaultEntry>(StringComparer.Ordinal)
        {
            ["s1"] = new("s1", "Secret", SecretKind.Password, "user", secret, DateTimeOffset.UtcNow),
        });

        Assert.True(state.IsUnlocked);
        Assert.True(state.Clear());
        Assert.False(state.IsUnlocked);
        Assert.All(key, b => Assert.Equal(0, b));
        Assert.All(salt, b => Assert.Equal(0, b));
        Assert.All(secret, b => Assert.Equal(0, b));
    }

    [Theory]
    [InlineData(32, 1, 0x40000000)]
    [InlineData(524_289, 1, 1)]
    [InlineData(64, 65, 1)]
    [InlineData(512, 1, 65)]
    [InlineData(64, 0, 1)]
    public void ParseAndVerifyIntegrity_UntrustedKdfBoundsOrOverflow_ThrowsCryptographicException(
        int memoryKiB,
        int iterations,
        int parallelism)
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var salt = RandomNumberGenerator.GetBytes(32);
        var envelope = VaultEnvelope.Encrypt(32, 1, 1, salt, key, "{}"u8);

        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(envelope.AsSpan(8, 4), memoryKiB);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(envelope.AsSpan(12, 4), iterations);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(envelope.AsSpan(16, 4), parallelism);
        SHA256.HashData(
            envelope.AsSpan(0, envelope.Length - VaultEnvelope.IntegrityDigestSize),
            envelope.AsSpan(envelope.Length - VaultEnvelope.IntegrityDigestSize));

        Assert.Throws<CryptographicException>(() => VaultEnvelope.ParseAndVerifyIntegrity(envelope));
    }

    [Fact]
    public void SecretEntry_DisposeZeroesSecretBytes()
    {
        var secret = Encoding.UTF8.GetBytes("super-secret");
        var entry = new SecretEntry("1", "Test", SecretKind.Password, "u", secret);
        entry.Dispose();
        Assert.All(secret, b => Assert.Equal(0, b));
    }

    private static string ReadNonceHex(string vaultPath)
    {
        var bytes = File.ReadAllBytes(vaultPath);
        return Convert.ToHexString(bytes.AsSpan(52, VaultEnvelope.NonceSize));
    }

    private static VaultOptions CreateFastOptions(string vaultPath) =>
        new(vaultPath, Argon2MemoryKiB: 32, Argon2Iterations: 1, Argon2Parallelism: 1);
}
