using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Protocols.Local.Security;
using OmniXterm.Terminal.Core.Buffer;
using OmniXterm.Terminal.Core.Parsing;
using OmniXterm.Terminal.Core.Scrollback;
using Xunit;

namespace OmniXterm.UnitTests.Scrollback;

public sealed class M2R3EncryptedScrollbackQaTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"oxsb-m2r3-qa-{Guid.NewGuid():N}");

    public M2R3EncryptedScrollbackQaTests()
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
    [InlineData("header-magic")]
    [InlineData("header-end")]
    [InlineData("nonce-start")]
    [InlineData("ciphertext-start")]
    [InlineData("tag-end")]
    public void TamperingAnyRegionOfOnDiskOxsbFile_ThrowsCryptographicException(string region)
    {
        var options = new ScrollbackOptions(HotRingCapacityLines: 16, MaxTotalLines: 200, SpillBlockLines: 16, EnableDiskSpill: true);

        using var store = new ScrollbackStore(options, _tempDir);
        for (int i = 0; i < 17; i++)
        {
            store.Push(MakePlainLine($"SINGLE-BLOCK-TAMPER-{i:D3}-PAYLOAD"), isWrapped: false);
        }

        Assert.Equal(1, store.SpilledBlockCount);
        string spillPath = Assert.IsType<string>(store.SpillFilePath);

        using (var fs = new FileStream(spillPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            long offset = region switch
            {
                "header-magic" => 0,
                "header-end" => ScrollbackBlockCipher.HeaderSize - 1,
                "nonce-start" => ScrollbackBlockCipher.HeaderSize,
                "ciphertext-start" => ScrollbackBlockCipher.HeaderSize + ScrollbackBlockCipher.NonceSize,
                "tag-end" => fs.Length - 1,
                _ => throw new ArgumentOutOfRangeException(nameof(region)),
            };

            Assert.True(offset >= 0 && offset < fs.Length);
            fs.Seek(offset, SeekOrigin.Begin);
            int original = fs.ReadByte();
            Assert.True(original >= 0);
            fs.Seek(offset, SeekOrigin.Begin);
            fs.WriteByte((byte)(original ^ 0x01));
            fs.Flush();
        }

        Assert.ThrowsAny<CryptographicException>(() => store.GetLineSpan(0));
    }

    [Fact]
    public void SeparateSessionsAndCipherInstances_UseDistinctEphemeralKeysAndRandomNonces()
    {
        using var cipherA = new ScrollbackBlockCipher();
        using var cipherB = new ScrollbackBlockCipher();
        byte[] sample = "identical-compressed-block-bytes"u8.ToArray();

        byte[] encA1 = cipherA.EncryptBlock(blockId: 1, rawLineCount: 8, sample);
        byte[] encA2 = cipherA.EncryptBlock(blockId: 1, rawLineCount: 8, sample);
        byte[] encB1 = cipherB.EncryptBlock(blockId: 1, rawLineCount: 8, sample);

        Assert.NotEqual(encA1, encA2);
        Assert.NotEqual(encA1, encB1);
        Assert.ThrowsAny<CryptographicException>(() => cipherB.DecryptBlock(1, 8, encA1));

        var options = new ScrollbackOptions(HotRingCapacityLines: 16, MaxTotalLines: 200, SpillBlockLines: 16, EnableDiskSpill: true);

        using var storeA = new ScrollbackStore(options, _tempDir);
        using var storeB = new ScrollbackStore(options, _tempDir);
        const string canary = "IDENTICAL_SECRET_PAYLOAD_991122";

        for (int i = 0; i < 40; i++)
        {
            TerminalCell[] line = MakePlainLine($"{canary}-{i:D3}");
            storeA.Push(line, isWrapped: false);
            storeB.Push(line, isWrapped: false);
        }

        byte[] bytesA = ReadSharedBytes(Assert.IsType<string>(storeA.SpillFilePath));
        byte[] bytesB = ReadSharedBytes(Assert.IsType<string>(storeB.SpillFilePath));

        Assert.NotEqual(bytesA, bytesB);
        Assert.Equal(-1, bytesA.AsSpan().IndexOf(Encoding.UTF8.GetBytes(canary)));
        Assert.Equal(-1, bytesB.AsSpan().IndexOf(Encoding.UTF8.GetBytes(canary)));
    }

    [Fact]
    public void RepetitiveTerminalOutput_CompressesAggressivelyWithBrotliAndContainsZeroPlaintextRuns()
    {
        var options = new ScrollbackOptions(HotRingCapacityLines: 32, MaxTotalLines: 2_000, SpillBlockLines: 32, EnableDiskSpill: true);

        using var store = new ScrollbackStore(options, _tempDir);
        string repeated = new('Z', 100);
        for (int i = 0; i < 600; i++)
        {
            store.Push(MakePlainLine(repeated), isWrapped: false);
        }

        string spillPath = Assert.IsType<string>(store.SpillFilePath);
        byte[] onDisk = ReadSharedBytes(spillPath);
        long rawUncompressedEstimate = (long)store.SpilledBlockCount * options.SpillBlockLines * 100 * 16;

        Assert.True(onDisk.Length < rawUncompressedEstimate / 10,
            $"Expected Brotli-compressed encrypted spill < {rawUncompressedEstimate / 10} bytes, got {onDisk.Length}.");
        Assert.Equal(-1, onDisk.AsSpan().IndexOf(Encoding.UTF8.GetBytes("ZZZZZZZZ")));
        Assert.Equal(repeated, ReadLineText(store.GetLineSpan(0)));
    }

    [Fact]
    public void StyledWideAndEmojiCells_RoundTripAcrossSpillLruEvictionCompactionAndTrim()
    {
        var options = new ScrollbackOptions(HotRingCapacityLines: 32, MaxTotalLines: 256, SpillBlockLines: 16, EnableDiskSpill: true);
        string aclDir = Path.Combine(_tempDir, "compact-acl");
        WindowsUserOnlyAclProtector? protector = OperatingSystem.IsWindows() ? new WindowsUserOnlyAclProtector() : null;

        using var store = new ScrollbackStore(options, aclDir, protector);
        for (int i = 0; i < 1_600; i++)
        {
            store.Push(MakeRichStyledLine(i), isWrapped: (i % 3) == 0);
        }

        Assert.Equal(256, store.Count);

        // Read across all spilled blocks twice to exercise LRU cache misses and evictions.
        for (int pass = 0; pass < 2; pass++)
        {
            for (int offset = 0; offset < 256; offset += 16)
            {
                int expectedId = 1_600 - 256 + offset;
                AssertRichStyledLine(store.GetLineSpan(offset), expectedId);
                Assert.Equal((expectedId % 3) == 0, store.IsLineWrapped(offset));
            }
        }

        if (OperatingSystem.IsWindows())
        {
            AssertWindowsFileProtectedForCurrentUser(Assert.IsType<string>(store.SpillFilePath));
        }
    }

    [Fact]
    public void TerminalScreenBufferResizePop_PreservesEncryptedSpilledStylesAndWideChars()
    {
        var options = new ScrollbackOptions(HotRingCapacityLines: 24, MaxTotalLines: 500, SpillBlockLines: 16, EnableDiskSpill: true);

        uint expectedFg = new TerminalColor(42, 180, 240).ToRgba();
        uint expectedBg = new TerminalColor(12, 24, 36).ToRgba();

        using var buffer = new TerminalScreenBuffer(60, 4, options, _tempDir);
        var parser = new VtTerminalParser(buffer);
        for (int i = 0; i < 240; i++)
        {
            string seq = $"\x1b[1;4;38;2;42;180;240;48;2;12;24;36mROW-{i:D4} 漢\x1b[0m\r\n";
            parser.Feed(Encoding.UTF8.GetBytes(seq));
        }

        int blocksBefore = buffer.SpilledBlockCount;
        Assert.True(blocksBefore >= 10);

        buffer.Resize(columns: 60, rows: 160);
        Assert.True(buffer.SpilledBlockCount < blocksBefore);

        ReadOnlySpan<TerminalCell> remainingSpilled = buffer.GetLineSpan(0);
        AssertStyledRow(remainingSpilled, expectedPrefix: "ROW-0000 漢", expectedFg, expectedBg);

        long poppedId = buffer.ScrollbackLines;
        ReadOnlySpan<TerminalCell> poppedViewport = buffer.GetViewportRowSpan(0);
        AssertStyledRow(poppedViewport, expectedPrefix: $"ROW-{poppedId:D4} 漢", expectedFg, expectedBg);
    }

    [Fact]
    public void OrphanCleaner_HandlesExternallyLockedOxsb_Subdirectories_AndUnrelatedFilesCleanly()
    {
        string stale1 = Path.Combine(_tempDir, "stale-one.oxsb");
        string stale2 = Path.Combine(_tempDir, "stale-two.oxsb");
        string lockedExternal = Path.Combine(_tempDir, "externally-locked.oxsb");
        string unrelatedVault = Path.Combine(_tempDir, "vault.oxv");
        string unrelatedBak = Path.Combine(_tempDir, "vault.oxv.bak1");
        string nestedDir = Path.Combine(_tempDir, "nested-folder");

        File.WriteAllBytes(stale1, [1, 2, 3]);
        File.WriteAllBytes(stale2, [4, 5, 6]);
        File.WriteAllBytes(lockedExternal, [7, 8, 9]);
        File.WriteAllText(unrelatedVault, "vault-data");
        File.WriteAllText(unrelatedBak, "bak-data");
        Directory.CreateDirectory(nestedDir);

        var options = new ScrollbackOptions(HotRingCapacityLines: 8, MaxTotalLines: 100, SpillBlockLines: 4, EnableDiskSpill: true);
        using var activeStore = new ScrollbackStore(options, _tempDir);
        for (int i = 0; i < 20; i++)
        {
            activeStore.Push(MakePlainLine($"LIVE-{i:D3}"), isWrapped: false);
        }

        string activePath = Assert.IsType<string>(activeStore.SpillFilePath);
        using var externalLock = new FileStream(lockedExternal, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        int deleted = ScrollbackOrphanCleaner.CleanupOrphanFiles(_tempDir);

        Assert.Equal(2, deleted);
        Assert.False(File.Exists(stale1));
        Assert.False(File.Exists(stale2));
        Assert.True(File.Exists(lockedExternal));
        Assert.True(File.Exists(activePath));
        Assert.True(File.Exists(unrelatedVault));
        Assert.True(File.Exists(unrelatedBak));
        Assert.True(Directory.Exists(nestedDir));
        Assert.Equal("LIVE-000", ReadLineText(activeStore.GetLineSpan(0)));
    }

    private static TerminalCell[] MakeRichStyledLine(int lineId)
    {
        uint fg = new TerminalColor((byte)(lineId % 251), (byte)((lineId * 3) % 251), 200).ToRgba();
        uint bg = new TerminalColor(15, (byte)((lineId * 5) % 251), 60).ToRgba();
        CellAttributes attrs = CellAttributes.Bold | CellAttributes.Italic | CellAttributes.Underline | CellAttributes.Hyperlink;

        string tag = $"ID-{lineId:D5}-";
        var cells = new List<TerminalCell>(tag.Length + 4);
        foreach (char ch in tag)
        {
            cells.Add(new TerminalCell(ch, fg, bg, attrs, 1));
        }

        cells.Add(new TerminalCell('漢', fg, bg, attrs, 2));
        cells.Add(new TerminalCell(0, fg, bg, attrs | CellAttributes.WideContinuation, 0));
        cells.Add(new TerminalCell(0x1F680, fg, bg, CellAttributes.Strikethrough, 2));
        cells.Add(new TerminalCell(0, fg, bg, CellAttributes.Strikethrough | CellAttributes.WideContinuation, 0));
        return cells.ToArray();
    }

    private static void AssertRichStyledLine(ReadOnlySpan<TerminalCell> actual, int lineId)
    {
        TerminalCell[] expected = MakeRichStyledLine(lineId);
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], actual[i]);
        }
    }

    private static void AssertStyledRow(
        ReadOnlySpan<TerminalCell> row,
        string expectedPrefix,
        uint expectedFg,
        uint expectedBg)
    {
        Assert.StartsWith(expectedPrefix, ReadLineText(row));
        Assert.Equal(expectedFg, row[0].ForegroundRgba);
        Assert.Equal(expectedBg, row[0].BackgroundRgba);
        Assert.True(row[0].Attributes.HasFlag(CellAttributes.Bold));
        Assert.True(row[0].Attributes.HasFlag(CellAttributes.Underline));
        Assert.Equal('漢', row[9].Rune);
        Assert.Equal(2, row[9].Width);
        Assert.True(row[10].Attributes.HasFlag(CellAttributes.WideContinuation));
    }

    [SupportedOSPlatform("windows")]
    private static void AssertWindowsFileProtectedForCurrentUser(string filePath)
    {
        SecurityIdentifier sid = WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException("Current Windows user SID unavailable.");
        FileSecurity security = new FileInfo(filePath).GetAccessControl();
        Assert.True(security.AreAccessRulesProtected);

        FileSystemAccessRule rule = Assert.Single(
            security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>());
        Assert.Equal(sid, rule.IdentityReference);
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

    private static TerminalCell[] MakePlainLine(string text)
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
            if ((cells[i].Attributes & CellAttributes.WideContinuation) != 0)
            {
                continue;
            }

            int rune = cells[i].Rune;
            sb.Append(rune == 0 ? " " : rune <= 0xFFFF ? ((char)rune).ToString() : char.ConvertFromUtf32(rune));
        }

        return sb.ToString();
    }
}
