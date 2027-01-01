using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Xml;
using OmniXterm.Contracts.Security;
using OmniXterm.Core.Security;
using Xunit;

namespace OmniXterm.UnitTests.Security;

public sealed class M2R1CryptoAndKdbx4QaTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"oxv-m2r1-qa-{Guid.NewGuid():N}");

    public M2R1CryptoAndKdbx4QaTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void CoreAssembly_ReferencesBouncyCastle_And_ContainsNoLegacyHandRolledCryptoTypes()
    {
        var coreAssembly = typeof(Argon2Kdf).Assembly;
        var referencedNames = coreAssembly.GetReferencedAssemblies().Select(a => a.Name).ToArray();
        Assert.Contains("BouncyCastle.Cryptography", referencedNames);

        string[] forbiddenTypes = ["Argon2Compression", "Argon2id", "Blake2b", "ChaCha20Cipher", "Salsa20Cipher"];
        var securityTypes = coreAssembly.GetTypes()
            .Where(t => t.Namespace == "OmniXterm.Core.Security")
            .Select(t => t.Name)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var forbidden in forbiddenTypes) Assert.DoesNotContain(forbidden, securityTypes);
    }

    [Fact]
    public void Argon2d_MatchesRfc9106Section51OfficialVector_AndDiffersFromArgon2id()
    {
        var password = Enumerable.Repeat((byte)0x01, 32).ToArray();
        var salt = Enumerable.Repeat((byte)0x02, 16).ToArray();
        var secret = Enumerable.Repeat((byte)0x03, 8).ToArray();
        var ad = Enumerable.Repeat((byte)0x04, 12).ToArray();

        Span<byte> argon2dOut = stackalloc byte[32];
        Span<byte> argon2idOut = stackalloc byte[32];
        Argon2Kdf.DeriveKey(Argon2Kind.Argon2d, password, salt, 32, 3, 4, argon2dOut, secret, ad);
        Argon2Kdf.DeriveKey(Argon2Kind.Argon2id, password, salt, 32, 3, 4, argon2idOut, secret, ad);

        var expectedRfc9106Argon2d = Convert.FromHexString("512b391b6f1162975371d30919734294f868e3be3984f3c1a13a4db9fabe4acb");
        Assert.Equal(expectedRfc9106Argon2d, argon2dOut.ToArray());
        Assert.NotEqual(argon2dOut.ToArray(), argon2idOut.ToArray());
    }

    [Fact]
    public void Blake2b_MultiBlockDeterminismAndBoundsValidation_Enforced()
    {
        var multiBlock = Enumerable.Range(0, 300).Select(i => (byte)((i * 31 + 7) & 0xFF)).ToArray();
        var hash1 = new byte[48];
        var hash2 = new byte[48];
        Blake2bHash.ComputeHash(multiBlock, hash1);
        Blake2bHash.ComputeHash(multiBlock, hash2);

        Assert.Equal(hash1, hash2);
        Assert.Contains(hash1, b => b != 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => Blake2bHash.ComputeHash(multiBlock, Span<byte>.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => Blake2bHash.ComputeHash(multiBlock, new byte[65]));
    }

    [Fact]
    public void ChaCha20AndSalsa20_InvolutionChunkParityCounterSeparationAndArgValidation_Work()
    {
        var key = Enumerable.Range(0, 32).Select(i => (byte)(i + 1)).ToArray();
        var chachaNonce = Enumerable.Range(0, 12).Select(i => (byte)(0x40 + i)).ToArray();
        byte[] salsaNonce = [0xE8, 0x30, 0x09, 0x4B, 0x97, 0x20, 0x5D, 0x2A];
        var plaintext = Enumerable.Range(0, 257).Select(i => (byte)((i * 13 + 9) & 0xFF)).ToArray();
        int[] irregularChunks = [1, 63, 1, 64, 128];

        var chachaCtr0 = new byte[plaintext.Length];
        var chachaCtr1 = new byte[plaintext.Length];
        var chachaRoundTrip = new byte[plaintext.Length];
        ChaCha20StreamCipher.Transform(key, chachaNonce, plaintext, chachaCtr0, initialCounter: 0);
        ChaCha20StreamCipher.Transform(key, chachaNonce, plaintext, chachaCtr1, initialCounter: 1);
        ChaCha20StreamCipher.Transform(key, chachaNonce, chachaCtr0, chachaRoundTrip, initialCounter: 0);
        Assert.NotEqual(chachaCtr0, chachaCtr1);
        Assert.Equal(plaintext, chachaRoundTrip);

        var chachaChunked = (byte[])plaintext.Clone();
        using (var c = new ChaCha20StreamCipher(key, chachaNonce, initialCounter: 0)) ApplyChunks(c, chachaChunked, irregularChunks);
        Assert.Equal(chachaCtr0, chachaChunked);

        var salsaSingle = (byte[])plaintext.Clone();
        using (var s = new Salsa20StreamCipher(key, salsaNonce)) s.XorKeystream(salsaSingle);

        var salsaChunked = (byte[])plaintext.Clone();
        using (var s = new Salsa20StreamCipher(key, salsaNonce)) ApplyChunks(s, salsaChunked, irregularChunks);
        Assert.Equal(salsaSingle, salsaChunked);
        using (var s = new Salsa20StreamCipher(key, salsaNonce)) s.XorKeystream(salsaChunked);
        Assert.Equal(plaintext, salsaChunked);

        Assert.Throws<ArgumentException>(() => new ChaCha20StreamCipher(new byte[31], chachaNonce));
        Assert.Throws<ArgumentException>(() => new ChaCha20StreamCipher(key, new byte[8]));
        Assert.Throws<ArgumentException>(() => new Salsa20StreamCipher(new byte[31], salsaNonce));
        Assert.Throws<ArgumentException>(() => new Salsa20StreamCipher(key, new byte[12]));
    }

    [Fact]
    public void Kdbx4Limits_DefaultValues_MatchAdr008AndFr12Specification()
    {
        var defaults = Kdbx4Limits.Default;
        Assert.Equal(524_288, defaults.MaxArgon2MemoryKiB);
        Assert.Equal(64, defaults.MaxArgon2Iterations);
        Assert.Equal(16, defaults.MaxArgon2Parallelism);
        Assert.Equal(4_194_304UL, defaults.MaxArgon2WorkFactorKiB);
        Assert.Equal(500_000_000UL, defaults.MaxAesKdfRounds);
        Assert.Equal(TimeSpan.FromSeconds(10), defaults.EffectiveMaxAesKdfDuration);
        Assert.Equal(65_536UL, defaults.AesKdfCheckInterval);
        Assert.Equal(64 * 1024 * 1024, defaults.MaxDecompressedPayloadBytes);
        Assert.Equal(67_108_864L, defaults.MaxXmlCharacters);
    }

    [Theory]
    [InlineData(0UL, 1UL, 1U)]
    [InlineData(32_769UL, 1UL, 1U)]
    [InlineData(524_289UL * 1024UL, 1UL, 1U)]
    [InlineData(65_536UL, 65UL, 1U)]
    [InlineData(262_144UL, 1UL, 17U)]
    [InlineData(524_288UL * 1024UL, 9UL, 1U)]
    public async Task Argon2d_PreFlightValidation_RejectsExcessiveOrInvalidParamsBeforeAllocation(
        ulong memoryBytes,
        ulong iterations,
        uint parallelism)
    {
        var dbPath = Path.Combine(_tempDir, $"argon2d-dos-{Guid.NewGuid():N}.kdbx");
        await File.WriteAllBytesAsync(dbPath, Kdbx4TestBuilder.BuildDatabase(
            "Pw#1", null, [new TestKdbxEntry("Sec", Convert.ToBase64String(Guid.NewGuid().ToByteArray()), "k", "u", "v")],
            TestKdfKind.Argon2d, kdfMemoryBytes: memoryBytes, kdfIterations: iterations, kdfParallelism: parallelism, skipKdfComputation: true));

        using var provider = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath));
        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAsync<InvalidDataException>(() => provider.UnlockAsync("Pw#1".AsMemory()));
        sw.Stop();
        Assert.False(provider.IsUnlocked);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Argon2d pre-flight took too long: {sw.Elapsed}");
    }

    [Fact]
    public async Task Kdbx4Limits_ConfigurableOverrides_EnforcedForMemoryIterationsParallelismAndAesRounds()
    {
        var entry = new TestKdbxEntry("Sec", Convert.ToBase64String(Guid.NewGuid().ToByteArray()), "k", "u", "val");
        var argonDbPath = Path.Combine(_tempDir, "argon-overrides.kdbx");
        await File.WriteAllBytesAsync(argonDbPath, Kdbx4TestBuilder.BuildDatabase(
            "Pw#1", null, [entry], kdfMemoryBytes: 64 * 1024, kdfIterations: 3, kdfParallelism: 2));

        await AssertLimitRejectsThenAllowsAsync(argonDbPath, new Kdbx4Limits(MaxArgon2MemoryKiB: 32), new Kdbx4Limits(MaxArgon2MemoryKiB: 64));
        await AssertLimitRejectsThenAllowsAsync(argonDbPath, new Kdbx4Limits(MaxArgon2Iterations: 2), new Kdbx4Limits(MaxArgon2Iterations: 3));
        await AssertLimitRejectsThenAllowsAsync(argonDbPath, new Kdbx4Limits(MaxArgon2Parallelism: 1), new Kdbx4Limits(MaxArgon2Parallelism: 2));

        var aesDbPath = Path.Combine(_tempDir, "aes-overrides.kdbx");
        await File.WriteAllBytesAsync(aesDbPath, Kdbx4TestBuilder.BuildDatabase(
            "Pw#1", null, [entry], TestKdfKind.AesKdf, aesRounds: 10));

        await AssertLimitRejectsThenAllowsAsync(aesDbPath, new Kdbx4Limits(MaxAesKdfRounds: 9), new Kdbx4Limits(MaxAesKdfRounds: 10));
    }

    [Fact]
    public async Task GZipDecompressionCap_ExactLimitSucceeds_And_LimitPlusOneThrowsInvalidDataException()
    {
        const string xml =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<KeePassFile><Root><Group><Name>Root</Name>" +
            "<Entry><UUID>AAAAAAAAAAAAAAAAAAAAAA==</UUID>" +
            "<String><Key>Title</Key><Value>exact-cap</Value></String>" +
            "<String><Key>UserName</Key><Value>qa</Value></String>" +
            "<String><Key>Password</Key><Value>ExactBoundary#1</Value></String>" +
            "</Entry></Group></Root></KeePassFile>";

        // Kdbx4TestBuilder inner header TLV: field1 (9B) + field2 (69B for 64B key) + end field0 (5B) = 83 bytes.
        var exactInnerStreamBytes = 83 + Encoding.UTF8.GetByteCount(xml);
        var dbPath = Path.Combine(_tempDir, "gzip-exact-boundary.kdbx");
        await File.WriteAllBytesAsync(dbPath, Kdbx4TestBuilder.BuildDatabase(
            "Pw#1", null, [], compressionKind: KdbxCompressionKind.GZip, customXmlOverride: xml));

        using (var exact = new KeePassKdbx4SecretProvider(
            new KeePassProviderOptions(dbPath), new Kdbx4Limits(MaxDecompressedPayloadBytes: exactInnerStreamBytes)))
        {
            Assert.True(await exact.UnlockAsync("Pw#1".AsMemory()));
            using var secret = await exact.GetSecretAsync("exact-cap");
            Assert.Equal("ExactBoundary#1", Encoding.UTF8.GetString(secret!.SecretBytes));
        }

        using (var minusOne = new KeePassKdbx4SecretProvider(
            new KeePassProviderOptions(dbPath), new Kdbx4Limits(MaxDecompressedPayloadBytes: exactInnerStreamBytes - 1)))
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => minusOne.UnlockAsync("Pw#1".AsMemory()));
            Assert.False(minusOne.IsUnlocked);
        }
    }

    [Fact]
    public async Task HardenedXmlReader_BillionLaughsEntityExpansion_IsRejected()
    {
        const string billionLaughsXml =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<!DOCTYPE lolz [<!ENTITY lol \"lol\"><!ENTITY lol2 \"&lol;&lol;&lol;&lol;\">]>" +
            "<KeePassFile><Root><Group><Name>&lol2;</Name></Group></Root></KeePassFile>";

        var dbPath = Path.Combine(_tempDir, "billion-laughs.kdbx");
        await File.WriteAllBytesAsync(dbPath, Kdbx4TestBuilder.BuildDatabase(
            "Pw#1", null, [], compressionKind: KdbxCompressionKind.None, customXmlOverride: billionLaughsXml));

        using var provider = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath));
        await Assert.ThrowsAsync<XmlException>(() => provider.UnlockAsync("Pw#1".AsMemory()));
        Assert.False(provider.IsUnlocked);
    }

    [Theory]
    [InlineData(0x00030000U, "3.0")]
    [InlineData(0x00030001U, "3.1")]
    public async Task Kdbx3xVersions_ThrowExplicitUserFacingNotSupportedException(uint version, string expectedText)
    {
        var dbPath = Path.Combine(_tempDir, $"kdbx-{expectedText}.kdbx");
        var raw = new byte[64];
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(0, 4), 0x9AA2D903);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(4, 4), 0xB54BFB67);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(8, 4), version);
        await File.WriteAllBytesAsync(dbPath, raw);

        using var provider = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath));
        var ex = await Assert.ThrowsAsync<NotSupportedException>(() => provider.UnlockAsync("Pw#1".AsMemory()));
        Assert.Contains(expectedText, ex.Message, StringComparison.Ordinal);
        Assert.Contains("KDBX 4", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, (int)KdbxCipherKind.ChaCha20, (int)KdbxCompressionKind.GZip, (int)KdbxInnerStreamKind.ChaCha20)]
    [InlineData(0, (int)KdbxCipherKind.Aes256Cbc, (int)KdbxCompressionKind.None, (int)KdbxInnerStreamKind.Salsa20)]
    [InlineData(1, (int)KdbxCipherKind.Aes256Cbc, (int)KdbxCompressionKind.GZip, (int)KdbxInnerStreamKind.ChaCha20)]
    [InlineData(1, (int)KdbxCipherKind.ChaCha20, (int)KdbxCompressionKind.GZip, (int)KdbxInnerStreamKind.Salsa20)]
    [InlineData(2, (int)KdbxCipherKind.ChaCha20, (int)KdbxCompressionKind.None, (int)KdbxInnerStreamKind.ChaCha20)]
    [InlineData(2, (int)KdbxCipherKind.ChaCha20, (int)KdbxCompressionKind.GZip, (int)KdbxInnerStreamKind.Salsa20)]
    public async Task EndToEndKdbx4Matrix_UnlocksAndDecryptsMultipleProtectedEntries(
        int kdfKindRaw,
        int cipherKindRaw,
        int compressionKindRaw,
        int innerStreamKindRaw)
    {
        var kdfKind = (TestKdfKind)kdfKindRaw;
        var cipherKind = (KdbxCipherKind)cipherKindRaw;
        var compressionKind = (KdbxCompressionKind)compressionKindRaw;
        var innerStreamKind = (KdbxInnerStreamKind)innerStreamKindRaw;
        var entries = new[]
        {
            new TestKdbxEntry("Net", Convert.ToBase64String(Guid.NewGuid().ToByteArray()), "edge-fw", "netops", "EdgeSecret#A", "OldHistory#0"),
            new TestKdbxEntry("Net", Convert.ToBase64String(Guid.NewGuid().ToByteArray()), "core-sw", "swadmin", "CoreSecret#B"),
        };

        var dbPath = Path.Combine(_tempDir, $"matrix-{kdfKind}-{cipherKind}-{compressionKind}-{innerStreamKind}.kdbx");
        await File.WriteAllBytesAsync(dbPath, Kdbx4TestBuilder.BuildDatabase(
            "MatrixPw#99", null, entries, kdfKind, cipherKind, compressionKind, innerStreamKind, aesRounds: 16));

        using var provider = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath));
        Assert.True(await provider.UnlockAsync("MatrixPw#99".AsMemory()));
        using var first = await provider.GetSecretAsync("Root/Net/edge-fw");
        using var second = await provider.GetSecretAsync("Root/Net/core-sw");
        Assert.Equal("EdgeSecret#A", Encoding.UTF8.GetString(first!.SecretBytes));
        Assert.Equal("CoreSecret#B", Encoding.UTF8.GetString(second!.SecretBytes));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Argon2Unlock_PreCancelledToken_ThrowsOperationCanceledException(int kdfKindRaw)
    {
        var kdfKind = (TestKdfKind)kdfKindRaw;
        var dbPath = Path.Combine(_tempDir, $"cancel-{kdfKind}.kdbx");
        await File.WriteAllBytesAsync(dbPath, Kdbx4TestBuilder.BuildDatabase(
            "Pw#1", null, [new TestKdbxEntry("Sec", Convert.ToBase64String(Guid.NewGuid().ToByteArray()), "k", "u", "v")], kdfKind));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var provider = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.UnlockAsync("Pw#1".AsMemory(), ct: cts.Token));
        Assert.False(provider.IsUnlocked);
    }

    [Fact]
    public async Task VaultService_BouncyCastleArgon2id_CreateUnlockAndRotateMasterPasswordRoundTrip()
    {
        var vaultPath = Path.Combine(_tempDir, "m2r1-vault.oxv");
        var options = new VaultOptions(vaultPath, Argon2MemoryKiB: 32, Argon2Iterations: 2, Argon2Parallelism: 2);

        using (var vault = new VaultService(options, new StubDataProtector(false), new StubUnlockProvider(), new NoOpLockMonitor()))
        {
            await vault.CreateAsync("OldMaster#1".AsMemory());
            await vault.SetSecretAsync("ssh1", "Bastion", SecretKind.Password, "ops", "VaultSec#1"u8.ToArray());
            await vault.SetSecretAsync("api1", "Token", SecretKind.ApiToken, null, "TokSec#2"u8.ToArray());
            await vault.RotateMasterPasswordAsync("OldMaster#1".AsMemory(), "NewMaster#2".AsMemory());
        }

        using var reopened = new VaultService(options, new StubDataProtector(false), new StubUnlockProvider(), new NoOpLockMonitor());
        Assert.False(await reopened.UnlockAsync("OldMaster#1".AsMemory()));
        Assert.False(reopened.IsUnlocked);
        Assert.True(await reopened.UnlockAsync("NewMaster#2".AsMemory()));

        using var s1 = await reopened.GetSecretAsync("ssh1");
        using var s2 = await reopened.GetSecretAsync("api1");
        Assert.Equal("VaultSec#1", Encoding.UTF8.GetString(s1!.SecretBytes));
        Assert.Equal("TokSec#2", Encoding.UTF8.GetString(s2!.SecretBytes));
    }

    private static async Task AssertLimitRejectsThenAllowsAsync(string dbPath, Kdbx4Limits rejecting, Kdbx4Limits allowing)
    {
        using (var strict = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath), rejecting))
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => strict.UnlockAsync("Pw#1".AsMemory()));
            Assert.False(strict.IsUnlocked);
        }

        using var allowed = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath), allowing);
        Assert.True(await allowed.UnlockAsync("Pw#1".AsMemory()));
    }

    private static void ApplyChunks(IKeystreamCipher cipher, byte[] buffer, int[] chunkSizes)
    {
        var offset = 0;
        foreach (var size in chunkSizes)
        {
            cipher.XorKeystream(buffer.AsSpan(offset, size));
            offset += size;
        }
    }
}
