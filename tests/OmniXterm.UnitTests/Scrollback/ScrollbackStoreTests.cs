using System.Text;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Buffer;
using OmniXterm.Terminal.Core.Scrollback;
using Xunit;

namespace OmniXterm.UnitTests.Scrollback;

public sealed class ScrollbackStoreTests
{
    [Fact]
    public void PureHotRing_OverwritesOldestLinesWhenCapacityExceeded()
    {
        var options = new ScrollbackOptions(
            HotRingCapacityLines: 5,
            MaxTotalLines: 5,
            SpillBlockLines: 2,
            EnableDiskSpill: false);

        using var store = new ScrollbackStore(options);
        for (int i = 0; i < 8; i++)
        {
            store.Push(MakeLine($"line-{i}"), isWrapped: i % 2 == 0);
        }

        Assert.Equal(5, store.Count);
        Assert.Equal(0, store.SpilledBlockCount);
        Assert.Null(store.SpillFilePath);
        Assert.Equal("line-3", ReadLineText(store.GetLineSpan(0)));
        Assert.Equal("line-7", ReadLineText(store.GetLineSpan(4)));
        Assert.False(store.IsLineWrapped(0));
        Assert.True(store.IsLineWrapped(1));
    }

    [Fact]
    public void DiskSpill_PreservesCellsAttributesWrappedAndDeletesTempFileOnDispose()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"omnixterm-test-{Guid.NewGuid():N}");
        string? spillPath;

        try
        {
            var options = new ScrollbackOptions(
                HotRingCapacityLines: 64,
                MaxTotalLines: 2_000,
                SpillBlockLines: 32,
                EnableDiskSpill: true);

            using (var store = new ScrollbackStore(options, tempDir))
            {
                uint fg = new TerminalColor(255, 100, 50).ToRgba();
                uint bg = new TerminalColor(10, 20, 30).ToRgba();

                for (int i = 0; i < 300; i++)
                {
                    TerminalCell[] cells = MakeLine($"entry-{i:D4}", fg, bg, CellAttributes.Bold);
                    store.Push(cells, isWrapped: i % 3 == 0);
                }

                spillPath = store.SpillFilePath;
                Assert.Equal(300, store.Count);
                Assert.True(store.SpilledBlockCount > 0);
                Assert.True(store.DiskBytesWritten > 0);
                Assert.NotNull(spillPath);
                Assert.True(File.Exists(spillPath));

                ReadOnlySpan<TerminalCell> diskLine = store.GetLineSpan(5);
                Assert.Equal("entry-0005", ReadLineText(diskLine));
                Assert.Equal(fg, diskLine[0].ForegroundRgba);
                Assert.Equal(bg, diskLine[0].BackgroundRgba);
                Assert.Equal(CellAttributes.Bold, diskLine[0].Attributes);
                Assert.False(store.IsLineWrapped(5));
                Assert.True(store.IsLineWrapped(6));

                ReadOnlySpan<TerminalCell> hotLine = store.GetLineSpan(299);
                Assert.Equal("entry-0299", ReadLineText(hotLine));
            }

            Assert.NotNull(spillPath);
            Assert.False(File.Exists(spillPath));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void DiskSpill_EnforcesMaxTotalLinesByEvictingOldestSpilledLines()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"omnixterm-evict-{Guid.NewGuid():N}");
        try
        {
            var options = new ScrollbackOptions(
                HotRingCapacityLines: 40,
                MaxTotalLines: 120,
                SpillBlockLines: 20,
                EnableDiskSpill: true);

            using var store = new ScrollbackStore(options, tempDir);
            for (int i = 0; i < 250; i++)
            {
                store.Push(MakeLine($"row-{i:D4}"), isWrapped: false);
            }

            Assert.Equal(120, store.Count);
            Assert.Equal("row-0130", ReadLineText(store.GetLineSpan(0)));
            Assert.Equal("row-0200", ReadLineText(store.GetLineSpan(70)));
            Assert.Equal("row-0249", ReadLineText(store.GetLineSpan(119)));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void TwoHundredThousandLines_SpillsToDiskWithBoundedHeapAndAccurateSearch()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"omnixterm-200k-{Guid.NewGuid():N}");
        string? spillPath;

        try
        {
            var options = new ScrollbackOptions(
                HotRingCapacityLines: 4_096,
                MaxTotalLines: 250_000,
                SpillBlockLines: 256,
                EnableDiskSpill: true);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            long heapBefore = GC.GetTotalMemory(forceFullCollection: true);

            using (var buffer = new TerminalScreenBuffer(80, 24, options, tempDir))
            {
                for (int i = 0; i < 200_000; i++)
                {
                    byte[] payload = Encoding.ASCII.GetBytes($"LOG-LINE-{i:D6} status=OK payload=abcdef0123456789");
                    buffer.PutAsciiRun(payload);
                    buffer.ExecuteControl(0x0D);
                    buffer.ExecuteControl(0x0A);
                }

                spillPath = buffer.SpillFilePath;
                Assert.True(buffer.SpilledBlockCount > 500);
                Assert.True(buffer.ScrollbackLines >= 199_970);

                GC.Collect();
                GC.WaitForPendingFinalizers();
                long heapAfter = GC.GetTotalMemory(forceFullCollection: true);
                long heapDeltaMb = (heapAfter - heapBefore) / (1024 * 1024);
                Assert.True(heapDeltaMb < 128, $"Managed heap delta was {heapDeltaMb} MB; expected bounded spill.");

                IReadOnlyList<SearchMatch> earlyMatches = buffer.Search("LOG-LINE-000005", isRegex: false, caseSensitive: true);
                IReadOnlyList<SearchMatch> lateMatches = buffer.Search("LOG-LINE-199995", isRegex: false, caseSensitive: true);

                Assert.Single(earlyMatches);
                Assert.Equal(5, earlyMatches[0].AbsoluteLine);
                Assert.Equal(0, earlyMatches[0].StartColumn);
                Assert.Equal("LOG-LINE-000005".Length, earlyMatches[0].Length);

                Assert.Single(lateMatches);
                Assert.Equal(199_995, lateMatches[0].AbsoluteLine);
                Assert.Equal(0, lateMatches[0].StartColumn);
            }

            Assert.NotNull(spillPath);
            Assert.False(File.Exists(spillPath));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ClearAndDispose_ResetStateAndThrowAfterDispose()
    {
        var options = new ScrollbackOptions(HotRingCapacityLines: 32, MaxTotalLines: 200, SpillBlockLines: 16);
        var store = new ScrollbackStore(options);
        for (int i = 0; i < 100; i++)
        {
            store.Push(MakeLine($"item-{i}"), false);
        }

        Assert.Equal(100, store.Count);
        store.Clear();
        Assert.Equal(0, store.Count);
        Assert.Equal(0, store.SpilledBlockCount);

        store.Push(MakeLine("after-clear"), false);
        Assert.Equal("after-clear", ReadLineText(store.GetLineSpan(0)));

        store.Dispose();
        store.Dispose();
        Assert.Throws<ObjectDisposedException>(() => store.Push(MakeLine("fail"), false));
    }

    private static TerminalCell[] MakeLine(
        string text,
        uint fg = 0u,
        uint bg = 0u,
        CellAttributes attrs = CellAttributes.None)
    {
        var cells = new TerminalCell[text.Length];
        for (int i = 0; i < text.Length; i++)
        {
            cells[i] = new TerminalCell(text[i], fg, bg, attrs, 1);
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
