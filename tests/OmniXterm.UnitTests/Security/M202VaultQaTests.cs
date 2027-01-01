using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Security;
using OmniXterm.Core.Security;
using OmniXterm.Protocols.Local.Security;
using Xunit;

namespace OmniXterm.UnitTests.Security;

public sealed class M202VaultQaTests : IDisposable
{
    private const string CanarySecret = "OMNIX_CANARY_VAULT_SECRET_9941";
    private const string CanaryMaster = "CANARY_MASTER_PASS_9941";
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"oxv-qa-{Guid.NewGuid():N}");

    public M202VaultQaTests()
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
    public void Rfc9106Section53Vector_MatchesExactHexDigest()
    {
        var password = Enumerable.Repeat((byte)0x01, 32).ToArray();
        var salt = Enumerable.Repeat((byte)0x02, 16).ToArray();
        var secret = Enumerable.Repeat((byte)0x03, 8).ToArray();
        var associatedData = Enumerable.Repeat((byte)0x04, 12).ToArray();
        Span<byte> output = stackalloc byte[32];

        Argon2Kdf.DeriveKey(password, salt, memoryKiB: 32, iterations: 3, parallelism: 4, output, secret, associatedData);

        var actualHex = Convert.ToHexString(output).ToLowerInvariant();
        Assert.Equal("0d640df58d78766c08c037a34a8b53c9d01ef0452d75b65eb52520e96b01e659", actualHex);
    }

    [Fact]
    public async Task DefaultVaultOptions_MatchesProductionSpecAndUnlocksRealVault()
    {
        var vaultPath = Path.Combine(_tempDir, "prod-default.oxv");
        var options = new VaultOptions(vaultPath);

        Assert.Equal(65_536, options.Argon2MemoryKiB);
        Assert.Equal(3, options.Argon2Iterations);
        Assert.Equal(4, options.Argon2Parallelism);
        Assert.Equal(TimeSpan.FromMinutes(15), options.EffectiveIdleLockTimeout);

        using (var vault = CreateVault(options))
        {
            await vault.CreateAsync("ProdMaster#2027".AsMemory());
            await vault.SetSecretAsync("ssh-1", "Prod", SecretKind.Password, "ops", "prod-secret"u8.ToArray());
            vault.Lock();
        }

        using var reopened = CreateVault(options);
        Assert.False(await reopened.UnlockAsync("WrongProd#2027".AsMemory()));
        Assert.True(await reopened.UnlockAsync("ProdMaster#2027".AsMemory()));
        using var entry = await reopened.GetSecretAsync("ssh-1");
        Assert.NotNull(entry);
        Assert.Equal("prod-secret", Encoding.UTF8.GetString(entry.SecretBytes));
    }

    [Fact]
    public async Task TamperingAnyByteInVaultFile_ThrowsCryptographicExceptionAndStaysLocked()
    {
        var vaultPath = Path.Combine(_tempDir, "tamper-all.oxv");
        var options = FastOptions(vaultPath);
        using (var vault = CreateVault(options))
        {
            await vault.CreateAsync("TamperPass#1".AsMemory());
            await vault.SetSecretAsync("s1", "Prod", SecretKind.Password, "root", "secret-val"u8.ToArray());
        }

        var original = await File.ReadAllBytesAsync(vaultPath);
        Assert.True(original.Length > 80);

        for (var i = 0; i < original.Length; i++)
        {
            var mutated = (byte[])original.Clone();
            mutated[i] ^= 0x01;
            await File.WriteAllBytesAsync(vaultPath, mutated);

            using var reopened = CreateVault(options);
            await Assert.ThrowsAnyAsync<CryptographicException>(() => reopened.UnlockAsync("TamperPass#1".AsMemory()));
            Assert.False(reopened.IsUnlocked);
        }
    }

    [Fact]
    public void TamperingEveryEnvelopeRegionWithRecomputedTrailer_ThrowsAuthenticationMismatch()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var salt = RandomNumberGenerator.GetBytes(32);
        var plaintext = "{\"version\":1,\"entries\":[{\"id\":\"k1\",\"name\":\"n\",\"kind\":0,\"secretBase64\":\"YWJj\",\"updatedAtUtc\":\"2027-01-01T00:00:00Z\"}]}"u8;
        var envelope = VaultEnvelope.Encrypt(32, 1, 1, salt, key, plaintext);
        var tagStart = envelope.Length - VaultEnvelope.IntegrityDigestSize - 16;

        int[] regionOffsets = [0, 3, 4, 5, 8, 12, 16, 20, 51, 52, 63, 64, tagStart, tagStart + 15];
        foreach (var offset in regionOffsets)
        {
            var tampered = (byte[])envelope.Clone();
            tampered[offset] ^= 0x80;
            SHA256.HashData(
                tampered.AsSpan(0, tampered.Length - VaultEnvelope.IntegrityDigestSize),
                tampered.AsSpan(tampered.Length - VaultEnvelope.IntegrityDigestSize));

            Assert.Throws<AuthenticationTagMismatchException>(() =>
                VaultEnvelope.DecryptAuthenticatedPayload(tampered, key));
        }
    }

    [Fact]
    public async Task SavingSameSecretRepeatedly_ProducesUnique96BitNoncesAndCiphertexts()
    {
        var vaultPath = Path.Combine(_tempDir, "same-secret-nonces.oxv");
        var options = FastOptions(vaultPath);
        var nonces = new HashSet<string>(StringComparer.Ordinal);
        var ciphertexts = new HashSet<string>(StringComparer.Ordinal);
        var payload = "identical-secret-payload"u8.ToArray();

        using var vault = CreateVault(options);
        await vault.CreateAsync("NoncePass#1".AsMemory());

        for (var i = 0; i < 6; i++)
        {
            await vault.SetSecretAsync("dup", "Duplicate", SecretKind.Password, "alice", payload);
            var raw = await File.ReadAllBytesAsync(vaultPath);
            var nonce = raw.AsSpan(52, VaultEnvelope.NonceSize);
            var cipherAndTag = raw.AsSpan(64);
            Assert.Equal(12, nonce.Length);
            Assert.True(nonces.Add(Convert.ToHexString(nonce)));
            Assert.True(ciphertexts.Add(Convert.ToHexString(cipherAndTag)));
        }
    }

    [Fact]
    public async Task WrongMasterPassword_FailsWithoutLeakingSecretsOrPasswords()
    {
        var vaultPath = Path.Combine(_tempDir, "no-leak.oxv");
        var options = FastOptions(vaultPath);
        using var vault = CreateVault(options);
        await vault.CreateAsync(CanaryMaster.AsMemory());
        await vault.SetSecretAsync("c1", "Canary", SecretKind.Password, "user", Encoding.UTF8.GetBytes(CanarySecret));

        var wrongPass = "WRONG_ATTEMPT_7788";
        var ex = await Assert.ThrowsAsync<CryptographicException>(() =>
            vault.RotateMasterPasswordAsync(wrongPass.AsMemory(), "NewPass#2".AsMemory()));
        Assert.DoesNotContain(CanaryMaster, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(CanarySecret, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(wrongPass, ex.Message, StringComparison.Ordinal);

        vault.Lock();
        Assert.False(await vault.UnlockAsync(wrongPass.AsMemory()));
        Assert.False(vault.IsUnlocked);

        var lockEx = await Assert.ThrowsAsync<InvalidOperationException>(() => vault.GetSecretAsync("c1"));
        Assert.DoesNotContain(CanarySecret, lockEx.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RotateMasterPassword_ChangesSaltAndNonceInvalidatesOldAndKeepsSecrets()
    {
        var vaultPath = Path.Combine(_tempDir, "rotate-qa.oxv");
        var options = FastOptions(vaultPath);
        using (var vault = CreateVault(options))
        {
            await vault.CreateAsync("OldMaster#99".AsMemory());
            await vault.SetSecretAsync("ssh", "SSH Key", SecretKind.PrivateKey, "deploy", "key-material"u8.ToArray());
            await vault.SetSecretAsync("tok", "API Token", SecretKind.ApiToken, null, "tok-value"u8.ToArray());
        }

        var beforeBytes = await File.ReadAllBytesAsync(vaultPath);
        var saltBefore = beforeBytes.AsSpan(20, 32).ToArray();
        var nonceBefore = beforeBytes.AsSpan(52, VaultEnvelope.NonceSize).ToArray();

        using (var vault = CreateVault(options))
        {
            Assert.True(await vault.UnlockAsync("OldMaster#99".AsMemory()));
            await vault.RotateMasterPasswordAsync("OldMaster#99".AsMemory(), "NewMaster#100".AsMemory());
        }

        var afterBytes = await File.ReadAllBytesAsync(vaultPath);
        Assert.NotEqual(saltBefore, afterBytes.AsSpan(20, 32).ToArray());
        Assert.NotEqual(nonceBefore, afterBytes.AsSpan(52, VaultEnvelope.NonceSize).ToArray());

        using var reopened = CreateVault(options);
        Assert.False(await reopened.UnlockAsync("OldMaster#99".AsMemory()));
        Assert.True(await reopened.UnlockAsync("NewMaster#100".AsMemory()));
        using var ssh = await reopened.GetSecretAsync("ssh");
        using var tok = await reopened.GetSecretAsync("tok");
        Assert.Equal("key-material", Encoding.UTF8.GetString(ssh!.SecretBytes));
        Assert.Equal("tok-value", Encoding.UTF8.GetString(tok!.SecretBytes));
    }

    [Fact]
    public async Task CanarySecret_NeverAppearsInVaultFileAndIsZeroedOnDisposeAndLock()
    {
        var vaultPath = Path.Combine(_tempDir, "canary.oxv");
        var options = FastOptions(vaultPath);
        var canaryBytes = Encoding.UTF8.GetBytes(CanarySecret);

        using var vault = CreateVault(options);
        await vault.CreateAsync(CanaryMaster.AsMemory());
        await vault.SetSecretAsync("canary", "Canary", SecretKind.Password, "svc", canaryBytes);

        var diskBytes = await File.ReadAllBytesAsync(vaultPath);
        Assert.Equal(-1, diskBytes.AsSpan().IndexOf(canaryBytes));
        Assert.Equal(-1, diskBytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(CanarySecret)));
        Assert.Equal(-1, diskBytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(CanaryMaster)));

        var fetched = await vault.GetSecretAsync("canary");
        Assert.NotNull(fetched);
        var rawSecretRef = fetched.SecretBytes;
        fetched.Dispose();
        Assert.All(rawSecretRef, b => Assert.Equal(0, b));

        vault.Lock();
        Assert.False(vault.IsUnlocked);
        await Assert.ThrowsAsync<InvalidOperationException>(() => vault.GetSecretAsync("canary"));
    }

    [Fact]
    public async Task IdleAutoLockAndSystemLockMonitor_LockVaultAndBlockAccess()
    {
        var vaultPath = Path.Combine(_tempDir, "autolock-qa.oxv");
        var time = new ControllableTimeProvider();
        var lockMonitor = new TestSystemLockMonitor();
        var options = new VaultOptions(
            vaultPath,
            IdleLockTimeout: TimeSpan.FromMinutes(2),
            Argon2MemoryKiB: 32,
            Argon2Iterations: 1,
            Argon2Parallelism: 1);

        using var vault = new VaultService(options, new StubDataProtector(false), new StubUnlockProvider(), lockMonitor, time);
        await vault.CreateAsync("LockPass#1".AsMemory());
        await vault.SetSecretAsync("s1", "S1", SecretKind.Password, null, "val"u8.ToArray());

        time.Advance(TimeSpan.FromMinutes(1));
        vault.NotifyUserActivity();
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.True(vault.IsUnlocked);

        time.Advance(TimeSpan.FromMinutes(2));
        Assert.False(vault.IsUnlocked);
        await Assert.ThrowsAsync<InvalidOperationException>(() => vault.GetSecretAsync("s1"));

        Assert.True(await vault.UnlockAsync("LockPass#1".AsMemory()));
        lockMonitor.RaiseLocked(SystemLockReason.SessionLock);
        Assert.False(vault.IsUnlocked);
        await Assert.ThrowsAsync<InvalidOperationException>(() => vault.GetSecretAsync("s1"));
    }

    [Fact]
    public async Task DpapiQuickUnlockAndUnavailableWindowsHello_BehaveCorrectlyCrossPlatform()
    {
        var vaultPath = Path.Combine(_tempDir, "dpapi-qa.oxv");
        var options = FastOptions(vaultPath);
        var dpapi = new WindowsDataProtector();
        var unavailableHello = new WindowsHelloUnlockProvider(
            _ => Task.FromResult(false),
            (_, _) => Task.FromResult(PlatformUnlockResult.NotAvailable));

        using var vault = new VaultService(options, dpapi, unavailableHello, new NoOpLockMonitor());
        await vault.CreateAsync("DpapiPass#1".AsMemory());
        await vault.SetSecretAsync("k1", "K1", SecretKind.ApiToken, null, "dpapi-secret"u8.ToArray());

        if (OperatingSystem.IsWindows())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                vault.EnableQuickUnlockAsync(requireUserVerification: true));

            await vault.EnableQuickUnlockAsync(requireUserVerification: false);
            Assert.True(vault.IsQuickUnlockEnabled);
            vault.Lock();
            Assert.True(await vault.TryQuickUnlockAsync());
            using var k1 = await vault.GetSecretAsync("k1");
            Assert.Equal("dpapi-secret", Encoding.UTF8.GetString(k1!.SecretBytes));

            await vault.DisableQuickUnlockAsync();
            Assert.False(vault.IsQuickUnlockEnabled);
        }
        else
        {
            Assert.False(dpapi.IsSupported);
            await Assert.ThrowsAsync<PlatformNotSupportedException>(() =>
                vault.EnableQuickUnlockAsync(requireUserVerification: false));
            Assert.False(await vault.TryQuickUnlockAsync());
        }
    }

    [Fact]
    public async Task QuickUnlock_FallsBackGracefullyWhenWindowsHelloBecomesUnavailable()
    {
        var vaultPath = Path.Combine(_tempDir, "hello-fallback.oxv");
        var options = FastOptions(vaultPath);
        var helloResult = PlatformUnlockResult.Verified;
        var helloProvider = new StubUnlockProvider(isAvailable: true, () => helloResult);

        using var vault = new VaultService(options, new StubDataProtector(true), helloProvider, new NoOpLockMonitor());
        await vault.CreateAsync("HelloPass#1".AsMemory());
        await vault.EnableQuickUnlockAsync(requireUserVerification: true);

        helloResult = PlatformUnlockResult.NotAvailable;
        vault.Lock();

        Assert.False(await vault.TryQuickUnlockAsync());
        Assert.False(vault.IsUnlocked);
        Assert.True(await vault.UnlockAsync("HelloPass#1".AsMemory()));
    }

    private static VaultService CreateVault(VaultOptions options) =>
        new(options, new StubDataProtector(false), new StubUnlockProvider(), new NoOpLockMonitor());

    private static VaultOptions FastOptions(string vaultPath) =>
        new(vaultPath, Argon2MemoryKiB: 32, Argon2Iterations: 1, Argon2Parallelism: 1);
}
