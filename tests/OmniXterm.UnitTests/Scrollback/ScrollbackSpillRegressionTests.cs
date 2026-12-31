using System.Text;
using System.Text.RegularExpressions;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Buffer;
using OmniXterm.Terminal.Core.Parsing;
using OmniXterm.Terminal.Core.Scrollback;
using Xunit;

namespace OmniXterm.UnitTests.Scrollback;

public sealed class ScrollbackSpillRegressionTests
{
    [Fact]
    public void RollingEviction_CompactsDiskSpillFileToStayBoundedAcrossSustainedWrites()
    {
        string tempDir = CreateTempDir("omnixterm-reg-compact");

        try
        {
            var options = new ScrollbackOptions(
                HotRingCapacityLines: 64,
                MaxTotalLines: 256,
                SpillBlockLines: 32,
                EnableDiskSpill: true);

            using (var store = new ScrollbackStore(options, tempDir))
            {
                for (int i = 0; i < 1_000; i++)
                {
                    store.Push(MakeLine($"CMP-{i:D6}-{(i * 7919) % 99991:D5}-PAYLOAD"), isWrapped: false);
                }

                string spillPath = Assert.IsType<string>(store.SpillFilePath);
                long baselineBytes = new FileInfo(spillPath).Length;
                Assert.True(baselineBytes > 0);

                for (int i = 1_000; i < 21_000; i++)
                {
                    store.Push(MakeLine($"CMP-{i:D6}-{(i * 7919) % 99991:D5}-PAYLOAD"), isWrapped: false);
                }

                long finalBytes = new FileInfo(spillPath).Length;
                long maxAllowedBytes = Math.Max(baselineBytes * 4, 256 * 1024);
                Assert.True(
                    finalBytes <= maxAllowedBytes,
                    $"Expected compacted spill <= {maxAllowedBytes} bytes (baseline {baselineBytes}), got {finalBytes}.");

                Assert.Equal(256, store.Count);
                Assert.StartsWith("CMP-020744-", ReadLineText(store.GetLineSpan(0)));
                Assert.StartsWith("CMP-020844-", ReadLineText(store.GetLineSpan(100)));
                Assert.StartsWith("CMP-020999-", ReadLineText(store.GetLineSpan(255)));
            }

            Assert.Empty(Directory.GetFiles(tempDir));
        }
        finally
        {
            DeleteDirectorySafe(tempDir);
        }
    }

    [Fact]
    public void ResizeReflow_PoppingSpilledBlocks_TruncatesSpillFileAndPreservesIntegrity()
    {
        string tempDir = CreateTempDir("omnixterm-reg-pop");

        try
        {
            var options = new ScrollbackOptions(
                HotRingCapacityLines: 32,
                MaxTotalLines: 1_000,
                SpillBlockLines: 16,
                EnableDiskSpill: true);

            using var buffer = new TerminalScreenBuffer(60, 4, options, tempDir);
            var parser = new VtTerminalParser(buffer);
            FeedTaggedLines(parser, 0, 300);

            string spillPath = Assert.IsType<string>(buffer.SpillFilePath);
            int blocksBefore = buffer.SpilledBlockCount;
            long bytesBefore = new FileInfo(spillPath).Length;
            Assert.True(blocksBefore >= 12, $"Expected >= 12 spilled blocks, got {blocksBefore}.");

            buffer.Resize(columns: 60, rows: 200);

            int blocksAfter = buffer.SpilledBlockCount;
            long bytesAfter = new FileInfo(spillPath).Length;
            Assert.True(blocksAfter < blocksBefore, $"Expected spilled blocks to drop from {blocksBefore}, got {blocksAfter}.");
            Assert.True(bytesAfter < bytesBefore, $"Expected spill file to truncate below {bytesBefore} bytes, got {bytesAfter}.");

            Assert.StartsWith("POP-0000-", ReadLineText(buffer.GetLineSpan(0)));
            long viewportFirstId = buffer.ScrollbackLines;
            Assert.StartsWith($"POP-{viewportFirstId:D4}-", ReadLineText(buffer.GetViewportRowSpan(0)));

            buffer.Resize(columns: 60, rows: 4);
            FeedTaggedLines(parser, 300, 100);
            Assert.StartsWith("POP-0000-", ReadLineText(buffer.GetLineSpan(0)));
            Assert.StartsWith("POP-0399-", ReadLineText(buffer.GetLineSpan(399)));
        }
        finally
        {
            DeleteDirectorySafe(tempDir);
        }
    }

    [Fact]
    public async Task ConcurrentSpillReadsAndWrites_DoNotThrowOrCorruptLines()
    {
        string tempDir = CreateTempDir("omnixterm-reg-conc");

        try
        {
            var options = new ScrollbackOptions(
                HotRingCapacityLines: 64,
                MaxTotalLines: 1_024,
                SpillBlockLines: 32,
                EnableDiskSpill: true);

            using var store = new ScrollbackStore(options, tempDir);
            for (int i = 0; i < 300; i++)
            {
                store.Push(MakeLine($"CONC-{i:D6}-END"), isWrapped: (i & 1) == 0);
            }

            var linePattern = new Regex(@"^CONC-\d{6}-END$", RegexOptions.Compiled);
            using var cts = new CancellationTokenSource();

            Task writer = Task.Run(() =>
            {
                for (int i = 300; i < 3_300; i++)
                {
                    store.Push(MakeLine($"CONC-{i:D6}-END"), isWrapped: (i & 1) == 0);
                }

                cts.Cancel();
            });

            Task[] readers = Enumerable.Range(0, 4)
                .Select(r => Task.Run(() => ReadConcurrently(store, linePattern, r, cts.Token)))
                .ToArray();

            await Task.WhenAll([writer, .. readers]);

            Assert.Equal(1_024, store.Count);
            Assert.StartsWith("CONC-002276-END", ReadLineText(store.GetLineSpan(0)));
            Assert.StartsWith("CONC-003299-END", ReadLineText(store.GetLineSpan(1_023)));
        }
        finally
        {
            DeleteDirectorySafe(tempDir);
        }
    }

    [Theory]
    [InlineData("relative-spill")]
    [InlineData("nested\\relative\\spill")]
    [InlineData("..")]
    [InlineData("../escape")]
    public void UnsafeSpillDirectory_RelativeOrTraversalPath_ThrowsArgumentException(string relativeOrTraversal)
    {
        var options = new ScrollbackOptions(HotRingCapacityLines: 32, MaxTotalLines: 256, SpillBlockLines: 16);

        Assert.Throws<ArgumentException>(() => new ScrollbackStore(options, relativeOrTraversal));
        Assert.Throws<ArgumentException>(() => new TerminalScreenBuffer(40, 4, options, relativeOrTraversal));
    }

    [Fact]
    public void UnsafeSpillDirectory_RootedPathWithParentTraversal_ThrowsArgumentException()
    {
        var options = new ScrollbackOptions(HotRingCapacityLines: 32, MaxTotalLines: 256, SpillBlockLines: 16);
        string rootedTraversal = Path.Combine(Path.GetTempPath(), "omnixterm-safe", "..", "escaped");

        Assert.Throws<ArgumentException>(() => new ScrollbackStore(options, rootedTraversal));
        Assert.Throws<ArgumentException>(() => new TerminalScreenBuffer(40, 4, options, rootedTraversal));
    }

    private static void ReadConcurrently(
        ScrollbackStore store,
        Regex linePattern,
        int readerId,
        CancellationToken token)
    {
        var local = new TerminalCell[64];
        int reads = 0;

        while (!token.IsCancellationRequested || reads < 50)
        {
            long count = store.Count;
            if (count <= 0)
            {
                continue;
            }

            long idx = ((reads * 37L) + (readerId * 13L)) % count;
            int copied = store.CopyLine(idx, local);
            Assert.True(copied > 0, $"Reader {readerId} got empty copy at idx={idx}, count={count}.");

            string text = ReadLineText(local.AsSpan(0, copied));
            Assert.Matches(linePattern, text);
            _ = store.IsLineWrapped(idx);
            reads++;
        }
    }

    private static void FeedTaggedLines(ITerminalParser parser, int startIndex, int count)
    {
        for (int i = startIndex; i < startIndex + count; i++)
        {
            string line = $"POP-{i:D4}-{(i * 7919) % 99991:D5}-PAYLOAD-DATA-XYZ\r\n";
            parser.Feed(Encoding.ASCII.GetBytes(line));
        }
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
            if ((cells[i].Attributes & CellAttributes.WideContinuation) != 0)
            {
                continue;
            }

            sb.Append(cells[i].Rune == 0 ? ' ' : (char)cells[i].Rune);
        }

        return sb.ToString();
    }

    private static string CreateTempDir(string prefix)
        => Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");

    private static void DeleteDirectorySafe(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
