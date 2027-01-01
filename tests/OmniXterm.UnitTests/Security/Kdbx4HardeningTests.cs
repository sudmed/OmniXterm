using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Xml;
using OmniXterm.Contracts.Security;
using OmniXterm.Core.Security;
using Xunit;

namespace OmniXterm.UnitTests.Security;

public sealed class Kdbx4HardeningTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"oxv-kdbx-hardening-{Guid.NewGuid():N}");

    public Kdbx4HardeningTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData(0UL, 1UL, 1U)] // memoryBytes == 0
    [InlineData(32_769UL, 1UL, 1U)] // non-KiB-aligned
    [InlineData(4_096UL, 1UL, 1U)] // < 8 KiB
    [InlineData(16_384UL, 1UL, 4U)] // < 8 * parallelism KiB
    [InlineData(524_289UL * 1024UL, 1UL, 1U)] // > default MaxArgon2MemoryKiB (512 MiB)
    [InlineData(65_536UL, 0UL, 1U)] // iterations == 0
    [InlineData(65_536UL, 65UL, 1U)] // iterations > default MaxArgon2Iterations (64)
    [InlineData(65_536UL, 1UL, 0U)] // parallelism == 0
    [InlineData(262_144UL, 1UL, 17U)] // parallelism > default MaxArgon2Parallelism (16)
    [InlineData(524_288UL * 1024UL, 9UL, 1U)] // work factor 524,288 * 9 > 4,194,304 KiB
    [InlineData(ulong.MaxValue - 1023UL, 2UL, 1U)] // overflow-safe work factor check
    public async Task Argon2PreFlightValidation_RejectsInvalidOrExcessiveParametersBeforeAllocation(
        ulong memoryBytes,
        ulong iterations,
        uint parallelism)
    {
        var dbPath = Path.Combine(_tempDir, $"argon2-dos-{Guid.NewGuid():N}.kdbx");
        var bytes = Kdbx4TestBuilder.BuildDatabase(
            "Pw#1",
            null,
            [new TestKdbxEntry("Sec", Convert.ToBase64String(Guid.NewGuid().ToByteArray()), "k", "u", "v")],
            kdfMemoryBytes: memoryBytes,
            kdfIterations: iterations,
            kdfParallelism: parallelism,
            skipKdfComputation: true);
        await File.WriteAllBytesAsync(dbPath, bytes);

        using var provider = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath));
        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAsync<InvalidDataException>(() => provider.UnlockAsync("Pw#1".AsMemory()));
        sw.Stop();

        Assert.False(provider.IsUnlocked);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Pre-flight rejection took too long: {sw.Elapsed}");
    }

    [Fact]
    public async Task Argon2PreFlightValidation_ConfigurableTighterWorkFactorLimit_IsEnforced()
    {
        var dbPath = Path.Combine(_tempDir, "argon2-custom-limit.kdbx");
        var bytes = Kdbx4TestBuilder.BuildDatabase(
            "Pw#1",
            null,
            [new TestKdbxEntry("Sec", Convert.ToBase64String(Guid.NewGuid().ToByteArray()), "k", "u", "v")],
            kdfMemoryBytes: 64 * 1024,
            kdfIterations: 4,
            kdfParallelism: 1);
        await File.WriteAllBytesAsync(dbPath, bytes);

        var tightLimits = new Kdbx4Limits(MaxArgon2WorkFactorKiB: 128UL);
        using var strictProvider = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath), tightLimits);
        await Assert.ThrowsAsync<InvalidDataException>(() => strictProvider.UnlockAsync("Pw#1".AsMemory()));

        var matchingLimits = new Kdbx4Limits(MaxArgon2WorkFactorKiB: 256UL);
        using var allowedProvider = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath), matchingLimits);
        Assert.True(await allowedProvider.UnlockAsync("Pw#1".AsMemory()));
    }

    [Theory]
    [InlineData(0UL)]
    [InlineData(500_000_001UL)]
    public async Task AesKdf_ZeroOrExcessiveRounds_RejectedPreFlight(ulong rounds)
    {
        var dbPath = Path.Combine(_tempDir, $"aes-rounds-{rounds}.kdbx");
        var bytes = Kdbx4TestBuilder.BuildDatabase(
            "Pw#1",
            null,
            [new TestKdbxEntry("Sec", Convert.ToBase64String(Guid.NewGuid().ToByteArray()), "k", "u", "v")],
            TestKdfKind.AesKdf,
            aesRounds: rounds,
            skipKdfComputation: true);
        await File.WriteAllBytesAsync(dbPath, bytes);

        using var provider = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath));
        await Assert.ThrowsAsync<InvalidDataException>(() => provider.UnlockAsync("Pw#1".AsMemory()));
        Assert.False(provider.IsUnlocked);
    }

    [Fact]
    public async Task AesKdf_WallClockTimeBudget_ThrowsTimeoutExceptionPromptly()
    {
        var dbPath = Path.Combine(_tempDir, "aes-timeout.kdbx");
        var bytes = Kdbx4TestBuilder.BuildDatabase(
            "Pw#1",
            null,
            [new TestKdbxEntry("Sec", Convert.ToBase64String(Guid.NewGuid().ToByteArray()), "k", "u", "v")],
            TestKdfKind.AesKdf,
            aesRounds: 50_000_000UL,
            skipKdfComputation: true);
        await File.WriteAllBytesAsync(dbPath, bytes);

        var fastTimeoutLimits = new Kdbx4Limits(
            MaxAesKdfDuration: TimeSpan.FromMilliseconds(20),
            AesKdfCheckInterval: 4_096UL);
        using var provider = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath), fastTimeoutLimits);

        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => provider.UnlockAsync("Pw#1".AsMemory()));
        sw.Stop();

        Assert.False(provider.IsUnlocked);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"AES-KDF timeout took too long: {sw.Elapsed}");
    }

    [Fact]
    public async Task AesKdf_CooperativeCancellation_CancelsPreCancelledAndInFlightDerivation()
    {
        var dbPath = Path.Combine(_tempDir, "aes-cancel.kdbx");
        var bytes = Kdbx4TestBuilder.BuildDatabase(
            "Pw#1",
            null,
            [new TestKdbxEntry("Sec", Convert.ToBase64String(Guid.NewGuid().ToByteArray()), "k", "u", "v")],
            TestKdfKind.AesKdf,
            aesRounds: 50_000_000UL,
            skipKdfComputation: true);
        await File.WriteAllBytesAsync(dbPath, bytes);

        var limits = new Kdbx4Limits(
            MaxAesKdfDuration: TimeSpan.FromSeconds(30),
            AesKdfCheckInterval: 4_096UL);
        using var provider = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath), limits);

        using (var preCancelled = new CancellationTokenSource())
        {
            preCancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                provider.UnlockAsync("Pw#1".AsMemory(), ct: preCancelled.Token));
        }

        using var inFlightCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(25));
        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.UnlockAsync("Pw#1".AsMemory(), ct: inFlightCts.Token));
        sw.Stop();

        Assert.False(provider.IsUnlocked);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"AES-KDF cancellation took too long: {sw.Elapsed}");
    }

    [Fact]
    public async Task GZipDecompressionCap_StopsAtLimitPlusOneAndRejectsZipBomb()
    {
        var filler = new string('A', 256 * 1024);
        var bombXml = $"<?xml version=\"1.0\" encoding=\"utf-8\"?><KeePassFile><Root><Group><Name>Root</Name><Notes>{filler}</Notes></Group></Root></KeePassFile>";
        var dbPath = Path.Combine(_tempDir, "gzip-bomb.kdbx");
        var bytes = Kdbx4TestBuilder.BuildDatabase(
            "Pw#1",
            null,
            [],
            compressionKind: KdbxCompressionKind.GZip,
            customXmlOverride: bombXml);
        await File.WriteAllBytesAsync(dbPath, bytes);

        var smallCapLimits = new Kdbx4Limits(MaxDecompressedPayloadBytes: 32 * 1024);
        using var cappedProvider = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath), smallCapLimits);
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => cappedProvider.UnlockAsync("Pw#1".AsMemory()));
        Assert.Contains("decompressed payload exceeds", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(cappedProvider.IsUnlocked);

        using var defaultProvider = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath));
        Assert.True(await defaultProvider.UnlockAsync("Pw#1".AsMemory()));

        var maxIntLimits = new Kdbx4Limits(MaxDecompressedPayloadBytes: int.MaxValue);
        using var maxIntProvider = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath), maxIntLimits);
        Assert.True(await maxIntProvider.UnlockAsync("Pw#1".AsMemory()));
    }

    [Fact]
    public async Task HardenedXmlReader_MaxCharactersInDocumentCap_ThrowsXmlException()
    {
        var filler = new string('B', 2048);
        var largeXml = $"<?xml version=\"1.0\" encoding=\"utf-8\"?><KeePassFile><Root><Group><Name>Root</Name><Notes>{filler}</Notes></Group></Root></KeePassFile>";
        var dbPath = Path.Combine(_tempDir, "xml-cap.kdbx");
        var bytes = Kdbx4TestBuilder.BuildDatabase(
            "Pw#1",
            null,
            [],
            compressionKind: KdbxCompressionKind.None,
            customXmlOverride: largeXml);
        await File.WriteAllBytesAsync(dbPath, bytes);

        var tightXmlLimits = new Kdbx4Limits(MaxXmlCharacters: 512L);
        using var provider = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath), tightXmlLimits);
        await Assert.ThrowsAsync<XmlException>(() => provider.UnlockAsync("Pw#1".AsMemory()));
        Assert.False(provider.IsUnlocked);
    }

    [Theory]
    [InlineData(12)]
    [InlineData(128)]
    public async Task Kdbx31Database_ThrowsExplicitUserFacingNotSupportedException(int fileLength)
    {
        var dbPath = Path.Combine(_tempDir, $"legacy-kdbx31-{fileLength}.kdbx");
        var raw = new byte[fileLength];
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(0, 4), 0x9AA2D903);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(4, 4), 0xB54BFB67);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(8, 4), 0x00030001); // KDBX 3.1
        await File.WriteAllBytesAsync(dbPath, raw);

        using var provider = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath));
        var ex = await Assert.ThrowsAsync<NotSupportedException>(() => provider.UnlockAsync("Pw#1".AsMemory()));
        Assert.Contains("3.1", ex.Message, StringComparison.Ordinal);
        Assert.Contains("KDBX 4", ex.Message, StringComparison.Ordinal);
        Assert.Contains("KeePassXC", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DpapiWindowsUserAccountBindings_AllDetectionPaths_ThrowUserFacingNotSupportedException()
    {
        var entry = new TestKdbxEntry("Sec", Convert.ToBase64String(Guid.NewGuid().ToByteArray()), "k", "u", "v");

        // 1. Explicit KeePassProviderOptions.UseWindowsUserAccount
        var validDbPath = Path.Combine(_tempDir, "dpapi-opt.kdbx");
        await File.WriteAllBytesAsync(validDbPath, Kdbx4TestBuilder.BuildDatabase("Pw#1", null, [entry]));
        using (var optProvider = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(validDbPath, UseWindowsUserAccount: true)))
        {
            var ex = await Assert.ThrowsAsync<NotSupportedException>(() => optProvider.UnlockAsync("Pw#1".AsMemory()));
            Assert.Contains("Windows User Account", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("DPAPI", ex.Message, StringComparison.OrdinalIgnoreCase);
        }

        // 2. DPAPI ProtectedUserKey.bin blob passed as key file
        var dpapiKeyPath = Path.Combine(_tempDir, "ProtectedUserKey.bin");
        byte[] dpapiBlob =
        [
            0x01, 0x00, 0x00, 0x00,
            0xD0, 0x8C, 0x9D, 0xDF,
            0x01, 0x15, 0xD1, 0x11,
            0x8C, 0x7A, 0x00, 0xC0,
            0x4F, 0xC2, 0x97, 0xEB,
            0x01, 0x02, 0x03, 0x04,
        ];
        await File.WriteAllBytesAsync(dpapiKeyPath, dpapiBlob);
        using (var kfProvider = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(validDbPath, dpapiKeyPath)))
        {
            var ex = await Assert.ThrowsAsync<NotSupportedException>(() => kfProvider.UnlockAsync("Pw#1".AsMemory()));
            Assert.Contains("DPAPI", ex.Message, StringComparison.OrdinalIgnoreCase);
        }

        // 3. Outer header PublicCustomData (Field 12) Windows User Account marker
        var customDataDbPath = Path.Combine(_tempDir, "dpapi-header.kdbx");
        var customDataDb = Kdbx4TestBuilder.BuildDatabase(
            "Pw#1",
            null,
            [entry],
            publicCustomData: new Dictionary<string, string> { ["KeePass.WindowsUserAccount"] = "true" });
        await File.WriteAllBytesAsync(customDataDbPath, customDataDb);
        using (var headerProvider = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(customDataDbPath)))
        {
            var ex = await Assert.ThrowsAsync<NotSupportedException>(() => headerProvider.UnlockAsync("Pw#1".AsMemory()));
            Assert.Contains("DPAPI", ex.Message, StringComparison.OrdinalIgnoreCase);
        }

        // 4. Inner XML <Meta><WindowsUserAccount>True</WindowsUserAccount></Meta>
        var metaXmlDbPath = Path.Combine(_tempDir, "dpapi-meta.kdbx");
        const string dpapiMetaXml = "<?xml version=\"1.0\" encoding=\"utf-8\"?><KeePassFile><Meta><WindowsUserAccount>True</WindowsUserAccount></Meta><Root/></KeePassFile>";
        await File.WriteAllBytesAsync(metaXmlDbPath, Kdbx4TestBuilder.BuildDatabase("Pw#1", null, [], customXmlOverride: dpapiMetaXml));
        using (var metaProvider = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(metaXmlDbPath)))
        {
            var ex = await Assert.ThrowsAsync<NotSupportedException>(() => metaProvider.UnlockAsync("Pw#1".AsMemory()));
            Assert.Contains("DPAPI", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
    }
}
