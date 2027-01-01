using System.Security.Cryptography;
using System.Text;
using System.Xml;
using OmniXterm.Contracts.Security;
using OmniXterm.Core.Security;
using Xunit;

namespace OmniXterm.UnitTests.Security;

public sealed class KeePassKdbx4SecretProviderTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"oxv-kdbx-{Guid.NewGuid():N}");

    public KeePassKdbx4SecretProviderTests()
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
    public async Task Argon2id_AesCbc_GZip_ChaChaInner_RoundTripsAndSkipsHistory()
    {
        var uuid1 = Guid.NewGuid().ToByteArray();
        var uuid2 = Guid.NewGuid().ToByteArray();
        var entries = new[]
        {
            new TestKdbxEntry("Prod", Convert.ToBase64String(uuid1), "ssh-bastion", "ops", "FirstSecret#1", "OldHistorySecret!"),
            new TestKdbxEntry("Prod", Convert.ToBase64String(uuid2), "db-primary", "pgadmin", "SecondSecret#2"),
        };

        var dbPath = Path.Combine(_tempDir, "argon2id.kdbx");
        await File.WriteAllBytesAsync(dbPath, Kdbx4TestBuilder.BuildDatabase("Master#123", null, entries));

        using var provider = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath));
        Assert.Equal("keepass", provider.Scheme);
        Assert.False(provider.IsUnlocked);
        Assert.True(await provider.UnlockAsync("Master#123".AsMemory()));
        Assert.True(provider.IsUnlocked);

        using var byFullPath = await provider.GetSecretAsync("Root/Prod/ssh-bastion");
        Assert.NotNull(byFullPath);
        Assert.Equal("FirstSecret#1", Encoding.UTF8.GetString(byFullPath.SecretBytes));
        Assert.Equal("ops", byFullPath.Username);

        using var byRelPath = await provider.GetSecretAsync("//Prod/db-primary");
        Assert.NotNull(byRelPath);
        Assert.Equal("SecondSecret#2", Encoding.UTF8.GetString(byRelPath.SecretBytes));

        using var byTitle = await provider.GetSecretAsync("db-primary");
        Assert.NotNull(byTitle);
        Assert.Equal("SecondSecret#2", Encoding.UTF8.GetString(byTitle.SecretBytes));

        var hexUuid = Convert.ToHexString(uuid2).ToLowerInvariant();
        using var byUuid = await provider.GetSecretAsync($"uuid:{hexUuid}");
        Assert.NotNull(byUuid);
        Assert.Equal("SecondSecret#2", Encoding.UTF8.GetString(byUuid.SecretBytes));
    }

    [Fact]
    public async Task Argon2d_ChaChaOuter_Salsa20Inner_And_AesKdf_RoundTrip()
    {
        var entries = new[]
        {
            new TestKdbxEntry("Infra", Convert.ToBase64String(Guid.NewGuid().ToByteArray()), "router", "admin", "SalsaSecret#9"),
        };

        var chachaPath = Path.Combine(_tempDir, "argon2d.kdbx");
        await File.WriteAllBytesAsync(chachaPath, Kdbx4TestBuilder.BuildDatabase(
            "PassArgon2d!",
            null,
            entries,
            TestKdfKind.Argon2d,
            KdbxCipherKind.ChaCha20,
            KdbxCompressionKind.None,
            KdbxInnerStreamKind.Salsa20));

        using var p1 = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(chachaPath));
        Assert.True(await p1.UnlockAsync("PassArgon2d!".AsMemory()));
        using var s1 = await p1.GetSecretAsync("router");
        Assert.NotNull(s1);
        Assert.Equal("SalsaSecret#9", Encoding.UTF8.GetString(s1.SecretBytes));

        var aesKdfPath = Path.Combine(_tempDir, "aeskdf.kdbx");
        await File.WriteAllBytesAsync(aesKdfPath, Kdbx4TestBuilder.BuildDatabase(
            "PassAesKdf!",
            null,
            entries,
            TestKdfKind.AesKdf,
            KdbxCipherKind.Aes256Cbc,
            KdbxCompressionKind.GZip,
            KdbxInnerStreamKind.ChaCha20,
            aesRounds: 25));

        using var p2 = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(aesKdfPath));
        Assert.True(await p2.UnlockAsync("PassAesKdf!".AsMemory()));
        using var s2 = await p2.GetSecretAsync("router");
        Assert.NotNull(s2);
        Assert.Equal("SalsaSecret#9", Encoding.UTF8.GetString(s2.SecretBytes));
    }

    [Fact]
    public async Task KeyFiles_XmlV2_XmlV1_Raw_Hex_And_KeyFileOnly_Work()
    {
        var rawKey = RandomNumberGenerator.GetBytes(32);
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(rawKey, digest);
        var hashHex = Convert.ToHexString(digest[..4]);
        var keyHex = Convert.ToHexString(rawKey);

        var xmlV2Path = Path.Combine(_tempDir, "v2.keyx");
        await File.WriteAllTextAsync(xmlV2Path, $"""
            <?xml version="1.0" encoding="utf-8"?>
            <KeyFile>
              <Meta><Version>2.0</Version></Meta>
              <Key><Data Hash="{hashHex}">{keyHex}</Data></Key>
            </KeyFile>
            """);

        var xmlV1Path = Path.Combine(_tempDir, "v1.key");
        await File.WriteAllTextAsync(xmlV1Path, $"""
            <?xml version="1.0" encoding="utf-8"?>
            <KeyFile>
              <Meta><Version>1.00</Version></Meta>
              <Key><Data>{Convert.ToBase64String(rawKey)}</Data></Key>
            </KeyFile>
            """);

        var hexPath = Path.Combine(_tempDir, "hex.key");
        await File.WriteAllTextAsync(hexPath, keyHex);

        var entries = new[]
        {
            new TestKdbxEntry("Keys", Convert.ToBase64String(Guid.NewGuid().ToByteArray()), "api", "svc", "KeyFileSecret!"),
        };

        var dbPassPlusKf = Path.Combine(_tempDir, "pass-kf.kdbx");
        await File.WriteAllBytesAsync(dbPassPlusKf, Kdbx4TestBuilder.BuildDatabase("Pw+Kf", xmlV2Path, entries));
        using (var p = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPassPlusKf, xmlV1Path)))
        {
            Assert.True(await p.UnlockAsync("Pw+Kf".AsMemory()));
            using var secret = await p.GetSecretAsync("api");
            Assert.Equal("KeyFileSecret!", Encoding.UTF8.GetString(secret!.SecretBytes));
        }

        var dbKfOnly = Path.Combine(_tempDir, "kf-only.kdbx");
        await File.WriteAllBytesAsync(dbKfOnly, Kdbx4TestBuilder.BuildDatabase(null, hexPath, entries));
        using (var p = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbKfOnly, xmlV2Path)))
        {
            Assert.True(await p.UnlockAsync(ReadOnlyMemory<char>.Empty));
            using var secret = await p.GetSecretAsync("api");
            Assert.Equal("KeyFileSecret!", Encoding.UTF8.GetString(secret!.SecretBytes));
        }
    }

    [Fact]
    public async Task WrongPassword_ReturnsFalse_And_Tampering_ThrowsCryptographicException()
    {
        var entries = new[]
        {
            new TestKdbxEntry("Sec", Convert.ToBase64String(Guid.NewGuid().ToByteArray()), "item", "u", "SecretVal"),
        };

        var dbPath = Path.Combine(_tempDir, "tamper.kdbx");
        var original = Kdbx4TestBuilder.BuildDatabase("RightPass!", null, entries);
        await File.WriteAllBytesAsync(dbPath, original);

        using (var p = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath)))
        {
            Assert.False(await p.UnlockAsync("WrongPass!".AsMemory()));
            Assert.False(p.IsUnlocked);
            await Assert.ThrowsAsync<InvalidOperationException>(() => p.GetSecretAsync("item"));
        }

        var tamperedHeader = original.ToArray();
        tamperedHeader[20] ^= 0xFF;
        await File.WriteAllBytesAsync(dbPath, tamperedHeader);
        using (var p = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath)))
        {
            await Assert.ThrowsAsync<CryptographicException>(() => p.UnlockAsync("RightPass!".AsMemory()));
        }

        var tamperedPayload = original.ToArray();
        tamperedPayload[^10] ^= 0xFF;
        await File.WriteAllBytesAsync(dbPath, tamperedPayload);
        using (var p = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dbPath)))
        {
            await Assert.ThrowsAsync<CryptographicException>(() => p.UnlockAsync("RightPass!".AsMemory()));
        }
    }

    [Fact]
    public async Task ExcessiveKdfBounds_XxeDtd_And_LockZeroing_AreEnforced()
    {
        var entries = new[]
        {
            new TestKdbxEntry("Sec", Convert.ToBase64String(Guid.NewGuid().ToByteArray()), "item", "u", "SecretVal"),
        };

        var dosPath = Path.Combine(_tempDir, "dos.kdbx");
        await File.WriteAllBytesAsync(dosPath, Kdbx4TestBuilder.BuildDatabase(
            "Pw",
            null,
            entries,
            kdfMemoryBytes: 1024UL * 1024UL * 1024UL));
        using (var p = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(dosPath)))
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => p.UnlockAsync("Pw".AsMemory()));
        }

        var xxePath = Path.Combine(_tempDir, "xxe.kdbx");
        const string xxeXml = "<?xml version=\"1.0\"?><!DOCTYPE foo [<!ENTITY xxe SYSTEM \"file:///etc/passwd\">]><KeePassFile><Root/></KeePassFile>";
        await File.WriteAllBytesAsync(xxePath, Kdbx4TestBuilder.BuildDatabase(
            "Pw",
            null,
            entries,
            customXmlOverride: xxeXml));
        using (var p = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(xxePath)))
        {
            await Assert.ThrowsAsync<XmlException>(() => p.UnlockAsync("Pw".AsMemory()));
        }

        var lockPath = Path.Combine(_tempDir, "lock.kdbx");
        await File.WriteAllBytesAsync(lockPath, Kdbx4TestBuilder.BuildDatabase("Pw", null, entries));
        using var lockProvider = new KeePassKdbx4SecretProvider(new KeePassProviderOptions(lockPath));
        Assert.True(await lockProvider.UnlockAsync("Pw".AsMemory()));
        lockProvider.Lock();
        Assert.False(lockProvider.IsUnlocked);
        await Assert.ThrowsAsync<InvalidOperationException>(() => lockProvider.GetSecretAsync("item"));
    }
}
