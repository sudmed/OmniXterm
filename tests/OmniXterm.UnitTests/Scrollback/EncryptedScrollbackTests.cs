using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Protocols.Local.Security;
using OmniXterm.Terminal.Core.Scrollback;
using OmniXterm.UI;
using OmniXterm.UI.Platform;
using Xunit;

namespace OmniXterm.UnitTests.Scrollback;

public sealed class EncryptedScrollbackTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"oxsb-enc-{Guid.NewGuid():N}");

    public EncryptedScrollbackTests()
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
    public void SpillFile_UsesOxsbExtension_ContainsZeroPlaintext_AndWipesKeyAndDeletesOnDispose()
    {
        const string canary = "SUPER_SECRET_TERMINAL_CANARY_TOKEN_987654321";
        var options = new ScrollbackOptions(
            HotRingCapacityLines: 32,
            MaxTotalLines: 1_000,
            SpillBlockLines: 16,
            EnableDiskSpill: true);

        string? spillPath;
        var store = new ScrollbackStore(options, _tempDir);
        try
        {
            for (int i = 0; i < 120; i++)
            {
                store.Push(MakeLine($"{canary}-LINE-{i:D4}"), isWrapped: i % 2 == 0);
            }

            spillPath = store.SpillFilePath;
            Assert.NotNull(spillPath);
            Assert.EndsWith(".oxsb", spillPath, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(spillPath));
            Assert.False(store.IsEncryptionKeyWiped);

            byte[] onDisk = ReadSharedBytes(spillPath);
            Assert.True(onDisk.Length > ScrollbackBlockCipher.BlockOverheadBytes);
            Assert.Equal(-1, onDisk.AsSpan().IndexOf(Encoding.UTF8.GetBytes(canary)));
            Assert.Equal(-1, onDisk.AsSpan().IndexOf(Encoding.Unicode.GetBytes(canary)));
            Assert.Equal(-1, onDisk.AsSpan().IndexOf(Encoding.UTF8.GetBytes("LINE-0000")));
        }
        finally
        {
            store.Dispose();
        }

        Assert.True(store.IsEncryptionKeyWiped);
        Assert.NotNull(spillPath);
        Assert.False(File.Exists(spillPath));
    }

    [Fact]
    public void BrotliAndAesGcm_RoundTripsAcrossLruEvictionCompactionTrimAndPop()
    {
        var options = new ScrollbackOptions(
            HotRingCapacityLines: 32,
            MaxTotalLines: 256,
            SpillBlockLines: 16,
            EnableDiskSpill: true);

        using var store = new ScrollbackStore(options, _tempDir);
        for (int i = 0; i < 1_500; i++)
        {
            store.Push(MakeLine($"ROUNDTRIP-{i:D5}-PAYLOAD-XYZ"), isWrapped: (i % 5) == 0);
        }

        Assert.Equal(256, store.Count);
        Assert.Equal("ROUNDTRIP-01244-PAYLOAD-XYZ", ReadLineText(store.GetLineSpan(0)));
        Assert.Equal("ROUNDTRIP-01350-PAYLOAD-XYZ", ReadLineText(store.GetLineSpan(106)));
        Assert.Equal("ROUNDTRIP-01499-PAYLOAD-XYZ", ReadLineText(store.GetLineSpan(255)));
        Assert.False(store.IsLineWrapped(0));
        Assert.True(store.IsLineWrapped(1));
    }

    [Fact]
    public void TamperingOnDiskOxsbBlock_ThrowsCryptographicException()
    {
        var options = new ScrollbackOptions(
            HotRingCapacityLines: 16,
            MaxTotalLines: 500,
            SpillBlockLines: 8,
            EnableDiskSpill: true);

        using var store = new ScrollbackStore(options, _tempDir);
        for (int i = 0; i < 64; i++)
        {
            store.Push(MakeLine($"TAMPER-CHECK-{i:D4}"), isWrapped: false);
        }

        string spillPath = Assert.IsType<string>(store.SpillFilePath);
        using (var fs = new FileStream(spillPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            Assert.True(fs.Length > ScrollbackBlockCipher.BlockOverheadBytes);
            fs.Seek(ScrollbackBlockCipher.HeaderSize + ScrollbackBlockCipher.NonceSize + 2, SeekOrigin.Begin);
            int original = fs.ReadByte();
            Assert.True(original >= 0);
            fs.Seek(-1, SeekOrigin.Current);
            fs.WriteByte((byte)(original ^ 0x01));
            fs.Flush();
        }

        Assert.ThrowsAny<CryptographicException>(() => store.GetLineSpan(0));
    }

    [Fact]
    public void ScrollbackBlockCipher_FlippingAnyByteOrSwappingMetadata_ThrowsCryptographicException()
    {
        using var cipher = new ScrollbackBlockCipher();
        byte[] plaintext = "compressed-scrollback-block-payload"u8.ToArray();
        byte[] encrypted = cipher.EncryptBlock(blockId: 7, rawLineCount: 16, plaintext);

        Assert.Equal(plaintext, cipher.DecryptBlock(7, 16, encrypted));
        Assert.ThrowsAny<CryptographicException>(() => cipher.DecryptBlock(8, 16, encrypted));
        Assert.ThrowsAny<CryptographicException>(() => cipher.DecryptBlock(7, 15, encrypted));

        for (int i = 0; i < encrypted.Length; i++)
        {
            byte[] mutated = (byte[])encrypted.Clone();
            mutated[i] ^= 0x01;
            Assert.ThrowsAny<CryptographicException>(() => cipher.DecryptBlock(7, 16, mutated));
        }

        cipher.Dispose();
        Assert.True(cipher.IsKeyWiped);
        Assert.Throws<ObjectDisposedException>(() => cipher.EncryptBlock(1, 1, plaintext));
        Assert.Throws<ObjectDisposedException>(() => cipher.DecryptBlock(7, 16, encrypted));
    }

    [Fact]
    public async Task ScrollbackBlockCipher_ConcurrentEncryptBlock_ProducesUniqueNoncesAndDecryptsCleanly()
    {
        using var cipher = new ScrollbackBlockCipher();
        const int workers = 8;
        const int perWorker = 64;

        Task<(long BlockId, byte[] Plaintext, byte[] Encrypted)[]>[] tasks = Enumerable.Range(0, workers)
            .Select(worker => Task.Run(() =>
            {
                var results = new (long BlockId, byte[] Plaintext, byte[] Encrypted)[perWorker];
                for (int i = 0; i < perWorker; i++)
                {
                    long blockId = ((long)worker * perWorker) + i;
                    byte[] payload = Encoding.UTF8.GetBytes($"concurrent-block-{blockId}");
                    results[i] = (blockId, payload, cipher.EncryptBlock(blockId, 16, payload));
                }

                return results;
            }))
            .ToArray();

        (long BlockId, byte[] Plaintext, byte[] Encrypted)[][] allResults = await Task.WhenAll(tasks);
        var uniqueNonces = new HashSet<string>(StringComparer.Ordinal);

        foreach ((long blockId, byte[] payload, byte[] encrypted) in allResults.SelectMany(batch => batch))
        {
            string nonceHex = Convert.ToHexString(
                encrypted.AsSpan(ScrollbackBlockCipher.HeaderSize, ScrollbackBlockCipher.NonceSize));
            Assert.True(uniqueNonces.Add(nonceHex), $"Duplicate AES-GCM nonce detected: {nonceHex}.");
            Assert.Equal(payload, cipher.DecryptBlock(blockId, 16, encrypted));
        }

        Assert.Equal(workers * perWorker, uniqueNonces.Count);
    }

    [Fact]
    public void OrphanCleaner_DeletesUnlockedOxsb_SkipsLockedOxsb_AndPreservesUnrelatedFiles()
    {
        string orphan1 = Path.Combine(_tempDir, "omnixterm-scrollback-stale1.oxsb");
        string orphan2 = Path.Combine(_tempDir, "omnixterm-scrollback-stale2.oxsb");
        string unrelated = Path.Combine(_tempDir, "keep-me.txt");
        string similarExt = Path.Combine(_tempDir, "archive.oxsb.keep");
        File.WriteAllBytes(orphan1, [1, 2, 3]);
        File.WriteAllBytes(orphan2, [4, 5, 6]);
        File.WriteAllText(unrelated, "unrelated");
        File.WriteAllText(similarExt, "keep");

        var options = new ScrollbackOptions(
            HotRingCapacityLines: 8,
            MaxTotalLines: 100,
            SpillBlockLines: 4,
            EnableDiskSpill: true);

        using var activeStore = new ScrollbackStore(options, _tempDir);
        for (int i = 0; i < 20; i++)
        {
            activeStore.Push(MakeLine($"ACTIVE-{i:D3}"), isWrapped: false);
        }

        string activePath = Assert.IsType<string>(activeStore.SpillFilePath);
        int deleted = ScrollbackOrphanCleaner.CleanupOrphanFiles(_tempDir);

        Assert.Equal(2, deleted);
        Assert.False(File.Exists(orphan1));
        Assert.False(File.Exists(orphan2));
        Assert.True(File.Exists(activePath));
        Assert.True(File.Exists(unrelated));
        Assert.True(File.Exists(similarExt));
        Assert.Equal(0, ScrollbackOrphanCleaner.CleanupOrphanFiles(Path.Combine(_tempDir, "missing-dir")));
    }

    [Fact]
    public void WindowsUserOnlyAclProtector_SetsProtectedCurrentUserOnlyDaclOnDirectoryAndOxsbFile()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        AssertWindowsUserOnlyAcls();
    }

    [Fact]
    public void AppInitializeScrollbackSecurity_RegistersProtectorAndCleansOrphansInRuntimeDirectory()
    {
        string portableBase = Path.Combine(_tempDir, "portable-app");
        Directory.CreateDirectory(portableBase);
        File.WriteAllText(Path.Combine(portableBase, PortableRuntimePaths.PortableMarkerFileName), string.Empty);

        var paths = PortableRuntimePaths.Resolve(portableBase);
        Directory.CreateDirectory(paths.ScrollbackDirectory);
        string staleFile = Path.Combine(paths.ScrollbackDirectory, "omnixterm-scrollback-crash.oxsb");
        File.WriteAllBytes(staleFile, [9, 8, 7]);

        string previousDefaultDir = ScrollbackSecurityDefaults.GetDefaultSpillDirectory();
        try
        {
            App.InitializeScrollbackSecurity(paths);

            Assert.False(File.Exists(staleFile));
            if (OperatingSystem.IsWindows())
            {
                Assert.IsType<WindowsUserOnlyAclProtector>(ScrollbackSecurityDefaults.CurrentAclProtector);
            }
        }
        finally
        {
            ScrollbackSecurityDefaults.SetDefaultSpillDirectory(previousDefaultDir);
        }
    }

    [SupportedOSPlatform("windows")]
    private void AssertWindowsUserOnlyAcls()
    {
        string aclDir = Path.Combine(_tempDir, "acl-spill");
        var protector = new WindowsUserOnlyAclProtector();
        var options = new ScrollbackOptions(
            HotRingCapacityLines: 8,
            MaxTotalLines: 100,
            SpillBlockLines: 4,
            EnableDiskSpill: true);

        SecurityIdentifier currentUserSid = WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException("Current Windows user SID unavailable.");

        using var store = new ScrollbackStore(options, aclDir, protector);
        for (int i = 0; i < 20; i++)
        {
            store.Push(MakeLine($"ACL-{i:D3}"), isWrapped: false);
        }

        string spillPath = Assert.IsType<string>(store.SpillFilePath);
        DirectorySecurity dirSecurity = new DirectoryInfo(aclDir).GetAccessControl();
        FileSecurity fileSecurity = new FileInfo(spillPath).GetAccessControl();

        AssertProtectedCurrentUserOnlyRules(dirSecurity, currentUserSid);
        AssertProtectedCurrentUserOnlyRules(fileSecurity, currentUserSid);
    }

    [SupportedOSPlatform("windows")]
    private static void AssertProtectedCurrentUserOnlyRules(FileSystemSecurity security, SecurityIdentifier expectedSid)
    {
        Assert.True(security.AreAccessRulesProtected);
        AuthorizationRuleCollection rules = security.GetAccessRules(
            includeExplicit: true,
            includeInherited: true,
            typeof(SecurityIdentifier));

        FileSystemAccessRule rule = Assert.Single(rules.Cast<FileSystemAccessRule>());
        Assert.Equal(expectedSid, rule.IdentityReference);
        Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
        Assert.Equal(FileSystemRights.FullControl, rule.FileSystemRights);
    }

    private static byte[] ReadSharedBytes(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[fs.Length];
        fs.ReadExactly(buffer);
        return buffer;
    }

    private static TerminalCell[] MakeLine(string text)
    {
        var cells = new TerminalCell[text.Length];
        for (int i = 0; i < text.Length; i++)
        {
            cells[i] = new TerminalCell(text[i], 0u, 0u, CellAttributes.None, 1);
        }

        return cells;
    }

    private static string ReadLineText(ReadOnlySpan<TerminalCell> cells)
    {
        var sb = new StringBuilder(cells.Length);
        for (int i = 0; i < cells.Length; i++)
        {
            if ((cells[i].Attributes & CellAttributes.WideContinuation) == 0)
            {
                sb.Append((char)cells[i].Rune);
            }
        }

        return sb.ToString();
    }
}
