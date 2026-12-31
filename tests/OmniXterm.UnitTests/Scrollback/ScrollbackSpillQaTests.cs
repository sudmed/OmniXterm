using System.Text;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Buffer;
using OmniXterm.Terminal.Core.Parsing;
using Xunit;

namespace OmniXterm.UnitTests.Scrollback;

public sealed class ScrollbackSpillQaTests
{
    [Fact]
    public void HighVolumePipeline_OneMillionCapacitySpillsCompressedAndCleansUpOnDispose()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"omnixterm-qa-1m-{Guid.NewGuid():N}");
        string? spillPath;

        try
        {
            var options = new ScrollbackOptions(
                HotRingCapacityLines: 4_096,
                MaxTotalLines: ScrollbackOptions.MaxSupportedLines,
                SpillBlockLines: 256,
                EnableDiskSpill: true);

            const int totalPushedLines = 80_000;
            uint expectedFg = new TerminalColor(120, 220, 80).ToRgba();
            long heapBefore = MeasureCollectedHeap();

            using (var buffer = new TerminalScreenBuffer(80, 24, options, tempDir))
            {
                FeedSyntheticLogStream(new VtTerminalParser(buffer), totalPushedLines);

                spillPath = buffer.SpillFilePath;
                AssertSpillAndHeapBounds(buffer, options, totalPushedLines, heapBefore);
                VerifyRegionsAndAttributes(buffer, totalPushedLines, expectedFg);
            }

            Assert.NotNull(spillPath);
            Assert.False(File.Exists(spillPath));
        }
        finally
        {
            DeleteDirectorySafe(tempDir);
        }
    }

    private static long MeasureCollectedHeap()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        return GC.GetTotalMemory(forceFullCollection: true);
    }

    private static void AssertSpillAndHeapBounds(
        TerminalScreenBuffer buffer,
        ScrollbackOptions options,
        int totalPushedLines,
        long heapBefore)
    {
        string? spillPath = buffer.SpillFilePath;
        Assert.NotNull(spillPath);
        Assert.True(File.Exists(spillPath));
        Assert.True(buffer.SpilledBlockCount >= 250, $"Expected >= 250 spilled blocks, got {buffer.SpilledBlockCount}.");
        Assert.True(buffer.ScrollbackLines >= totalPushedLines - 24);

        long rawEstimatedBytes = (long)buffer.SpilledBlockCount * options.SpillBlockLines * 80 * 16;
        long spillFileBytes = new FileInfo(spillPath).Length;
        Assert.True(
            spillFileBytes > 0 && spillFileBytes < rawEstimatedBytes / 4,
            $"Expected compressed spill << {rawEstimatedBytes} bytes, got {spillFileBytes}.");

        long heapDeltaMb = (MeasureCollectedHeap() - heapBefore) / (1024 * 1024);
        Assert.True(heapDeltaMb < 128, $"Heap delta {heapDeltaMb} MB exceeded 128 MB bound.");
    }

    [Fact]
    public void ScrollbackEviction_AtConfiguredMaxLimit_PreservesContiguousWindowAcrossSpillAndHot()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"omnixterm-qa-evict-{Guid.NewGuid():N}");
        string? spillPath;

        try
        {
            var options = new ScrollbackOptions(
                HotRingCapacityLines: 1_000,
                MaxTotalLines: 12_000,
                SpillBlockLines: 256,
                EnableDiskSpill: true);

            using (var buffer = new TerminalScreenBuffer(64, 10, options, tempDir))
            {
                var parser = new VtTerminalParser(buffer);
                const int pushed = 25_000;
                for (int i = 0; i < pushed; i++)
                {
                    parser.Feed(Encoding.ASCII.GetBytes($"EVICT-{i:D6}\r\n"));
                }

                spillPath = buffer.SpillFilePath;
                Assert.Equal(12_000, buffer.ScrollbackLines);
                Assert.Equal(12_010, buffer.TotalLines);

                // Total lines emitted: 25,000 lines pushed + 1 empty cursor line.
                // 9 lines before the cursor line stay in viewport (rows 0..8), so scrollback holds 24,991 lines before eviction.
                // After evicting oldest to 12,000, line 0 in scrollback is index 25,000 - 9 - 12,000 = 12,991.
                long expectedFirstId = pushed - (buffer.Rows - 1) - options.MaxTotalLines;
                Assert.StartsWith($"EVICT-{expectedFirstId:D6}", ReadLineText(buffer.GetLineSpan(0)));
                Assert.StartsWith($"EVICT-{expectedFirstId + 255:D6}", ReadLineText(buffer.GetLineSpan(255)));
                Assert.StartsWith($"EVICT-{expectedFirstId + 256:D6}", ReadLineText(buffer.GetLineSpan(256)));
                Assert.StartsWith($"EVICT-{expectedFirstId + 11_999:D6}", ReadLineText(buffer.GetLineSpan(11_999)));
                Assert.StartsWith($"EVICT-{pushed - 1:D6}", ReadLineText(buffer.GetViewportRowSpan(buffer.Rows - 2)));
            }

            Assert.NotNull(spillPath);
            Assert.False(File.Exists(spillPath));
        }
        finally
        {
            DeleteDirectorySafe(tempDir);
        }
    }

    [Fact]
    public void CopyLine_HandlesSpilledHotAndViewportWithTruncatedAndFullDestinations()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"omnixterm-qa-copy-{Guid.NewGuid():N}");

        try
        {
            var options = new ScrollbackOptions(
                HotRingCapacityLines: 64,
                MaxTotalLines: 1_000,
                SpillBlockLines: 32,
                EnableDiskSpill: true);

            using var buffer = new TerminalScreenBuffer(32, 4, options, tempDir);
            var parser = new VtTerminalParser(buffer);
            for (int i = 0; i < 200; i++)
            {
                parser.Feed(Encoding.ASCII.GetBytes($"COPYLINE-{i:D4}-PAYLOAD\r\n"));
            }

            var full = new TerminalCell[32];
            var small = new TerminalCell[8];

            int copiedSpilled = buffer.CopyLine(10, full);
            Assert.Equal(buffer.GetLineSpan(10).Length, copiedSpilled);
            Assert.StartsWith("COPYLINE-0010-PAYLOAD", ReadLineText(full.AsSpan(0, copiedSpilled)));

            int copiedTruncated = buffer.CopyLine(10, small);
            Assert.Equal(8, copiedTruncated);
            Assert.Equal("COPYLINE", ReadLineText(small));

            long hotIdx = buffer.ScrollbackLines - 5;
            int copiedHot = buffer.CopyLine(hotIdx, full);
            Assert.Equal(buffer.GetLineSpan(hotIdx).Length, copiedHot);
            Assert.StartsWith($"COPYLINE-{hotIdx:D4}-PAYLOAD", ReadLineText(full.AsSpan(0, copiedHot)));

            long viewportIdx = buffer.ScrollbackLines;
            int copiedViewport = buffer.CopyLine(viewportIdx, full);
            Assert.Equal(buffer.Columns, copiedViewport);
            Assert.Equal(ReadLineText(buffer.GetViewportRowSpan(0)), ReadLineText(full));
        }
        finally
        {
            DeleteDirectorySafe(tempDir);
        }
    }

    private static void FeedSyntheticLogStream(ITerminalParser parser, int totalLines)
    {
        var sb = new StringBuilder(16 * 1024);
        for (int i = 0; i < totalLines; i++)
        {
            if (i % 1000 == 0)
            {
                sb.Append("\x1b[1;38;2;120;220;80m");
                sb.Append($"REC-{i:D6} 中文 OK payload=0123456789abcdef\x1b[0m\r\n");
            }
            else
            {
                sb.Append($"REC-{i:D6} status=OK payload=0123456789abcdef\r\n");
            }

            if (sb.Length >= 12 * 1024)
            {
                parser.Feed(Encoding.UTF8.GetBytes(sb.ToString()));
                sb.Clear();
            }
        }

        if (sb.Length > 0)
        {
            parser.Feed(Encoding.UTF8.GetBytes(sb.ToString()));
        }
    }

    private static void VerifyRegionsAndAttributes(
        TerminalScreenBuffer buffer,
        int totalLines,
        uint expectedFg)
    {
        ReadOnlySpan<TerminalCell> line0 = buffer.GetLineSpan(0);
        Assert.StartsWith("REC-000000 中文", ReadLineText(line0));
        Assert.Equal(expectedFg, line0[0].ForegroundRgba);
        Assert.True(line0[0].Attributes.HasFlag(CellAttributes.Bold));
        Assert.Equal('中', line0[11].Rune);
        Assert.Equal(2, line0[11].Width);
        Assert.True(line0[12].Attributes.HasFlag(CellAttributes.WideContinuation));

        Assert.StartsWith("REC-000255", ReadLineText(buffer.GetLineSpan(255)));
        Assert.StartsWith("REC-000256", ReadLineText(buffer.GetLineSpan(256)));
        Assert.StartsWith("REC-000512", ReadLineText(buffer.GetLineSpan(512)));

        long hotMid = buffer.ScrollbackLines - 500;
        Assert.StartsWith($"REC-{hotMid:D6}", ReadLineText(buffer.GetLineSpan(hotMid)));

        long lastWritten = totalLines - 1;
        Assert.StartsWith($"REC-{lastWritten:D6}", ReadLineText(buffer.GetLineSpan(lastWritten)));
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
            if (rune == 0)
            {
                sb.Append(' ');
            }
            else if (rune <= 0xFFFF)
            {
                sb.Append((char)rune);
            }
            else
            {
                sb.Append(char.ConvertFromUtf32(rune));
            }
        }

        return sb.ToString();
    }

    private static void DeleteDirectorySafe(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
