using System.Diagnostics;
using System.Text;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Parsing;
using Xunit;

namespace OmniXterm.UnitTests.Parsing;

[Collection("SerialPerformanceBenchmarks")]
public sealed class VtParserOscDcsAndRobustnessTests
{
    [Fact]
    public void Feed_Osc0_2_7_8_52_WithBelStAndUtf8Continuation9C_DispatchesProperly()
    {
        RecordingTerminalSink sink = new();
        VtTerminalParser parser = new(sink);
        List<string> titles = [];
        List<string> cwds = [];
        List<string> clipboards = [];
        List<TerminalHyperlink?> links = [];

        parser.TitleChanged += titles.Add;
        parser.WorkingDirectoryChanged += cwds.Add;
        parser.ClipboardWriteRequested += clipboards.Add;
        parser.HyperlinkChanged += links.Add;

        // OSC 0 with BEL, OSC 2 with ESC \ and Cyrillic 'М' (0xD0 0x9C) + 'Ü' (0xC3 0x9C)
        parser.Feed(Encoding.UTF8.GetBytes("\x1b]0;Title BEL\x07"));
        parser.Feed(Encoding.UTF8.GetBytes("\x1b]2;Москва Ü\x1b\\"));

        // OSC 7 with 8-bit ST (0x9C)
        byte[] osc7 = [.. Encoding.UTF8.GetBytes("\x1b]7;file://srv/var/log"), 0x9C];
        parser.Feed(osc7);

        // OSC 8 hyperlink open, SGR reset inside link, then close
        parser.Feed("\x1b]8;id=doc1;https://example.com/docs\x07\x1b[0mClick\x1b]8;;\x1b\\"u8);

        // OSC 52 write (base64 "hello"), read query '?' (ignored), invalid base64 (ignored)
        parser.Feed("\x1b]52;c;aGVsbG8=\x07"u8);
        parser.Feed("\x1b]52;c;?\x07"u8);
        parser.Feed("\x1b]52;c;%%%not-base64%%%\x07"u8);

        Assert.Equal(["Title BEL", "Москва Ü"], titles);
        Assert.Equal(["file://srv/var/log"], cwds);
        Assert.Equal(["hello"], clipboards);
        Assert.Equal(2, links.Count);
        Assert.Equal(new TerminalHyperlink("doc1", "https://example.com/docs"), links[0]);
        Assert.Null(links[1]);
        Assert.False(parser.CurrentStyle.Attributes.HasFlag(CellAttributes.Hyperlink));
        Assert.Equal("Click", sink.GetText());
    }

    [Fact]
    public void Feed_OversizedOscAndDcsSosPmApc_BoundedMemoryAndRecoversToGround()
    {
        RecordingTerminalSink sink = new();
        VtTerminalParser parser = new(sink, maxOscPayloadBytes: 1024);
        int titleCount = 0;
        parser.TitleChanged += _ => titleCount++;

        byte[] hugeOsc = new byte[4096];
        Array.Fill(hugeOsc, (byte)'A');
        parser.Feed("\x1b]0;"u8);
        parser.Feed(hugeOsc);
        parser.Feed("\x07"u8);

        parser.Feed("\x1bP1$r0m\x1b\\"u8);
        parser.Feed("\x1bXsos-payload\x1b\\"u8);
        parser.Feed("\x1b^pm-payload\x1b\\"u8);
        parser.Feed("\x1b_apc-payload"u8);
        parser.Feed([0x9C]);
        parser.Feed("READY"u8);

        Assert.Equal(0, titleCount);
        Assert.Equal("READY", sink.GetText());
        Assert.Equal(VtParserState.Ground, parser.State);
    }

    [Fact]
    public void Feed_TenThousandMalformedRandomStreams_ZeroUnhandledExceptions()
    {
        CountingTerminalSink sink = new();
        VtTerminalParser parser = new(sink, maxOscPayloadBytes: 2048);
        Random rng = new(42_007);
        byte[] buffer = new byte[256];

        for (int i = 0; i < 10_000; i++)
        {
            int len = rng.Next(1, buffer.Length + 1);
            rng.NextBytes(buffer.AsSpan(0, len));

            // Inject realistic VT control triggers to stress every parser state transition
            if ((i & 3) == 0 && len >= 4)
            {
                buffer[0] = VtControlBytes.Esc;
                buffer[1] = (i % 12) switch
                {
                    0 => (byte)'[',
                    4 => (byte)']',
                    8 => (byte)'P',
                    _ => (byte)'_',
                };
            }

            parser.Feed(buffer.AsSpan(0, len));
            if ((i & 63) == 0)
            {
                parser.Reset();
            }
        }

        parser.Reset();
        Assert.Equal(VtParserState.Ground, parser.State);
        Assert.True(sink.RuneCount >= 0);
    }

    [Fact]
    public void Feed_FiftyMegabyteAnsiStream_Exceeds150MegabytesPerSecondWithZeroChunkAllocations()
    {
        CountingTerminalSink sink = new();
        VtTerminalParser parser = new(sink);

        byte[] chunk = BuildRealisticAnsiChunk(65_536);
        const int targetBytes = 50 * 1024 * 1024;
        int iterations = targetBytes / chunk.Length;

        // Warmup JIT
        for (int i = 0; i < 16; i++)
        {
            parser.Feed(chunk);
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        double megabytes = (double)(iterations * (long)chunk.Length) / (1024.0 * 1024.0);
        double bestMbPerSecond = 0.0;
        TimeSpan bestElapsed = TimeSpan.MaxValue;

        for (int pass = 0; pass < 3; pass++)
        {
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            long startTimestamp = Stopwatch.GetTimestamp();
            for (int i = 0; i < iterations; i++)
            {
                parser.Feed(chunk);
            }

            TimeSpan elapsed = Stopwatch.GetElapsedTime(startTimestamp);
            long allocAfter = GC.GetAllocatedBytesForCurrentThread();

            Assert.Equal(0, allocAfter - allocBefore);

            double mbPerSecond = megabytes / elapsed.TotalSeconds;
            if (mbPerSecond > bestMbPerSecond)
            {
                bestMbPerSecond = mbPerSecond;
                bestElapsed = elapsed;
            }
        }

        Assert.True(
            bestMbPerSecond >= 150.0,
            $"Expected >= 150 MB/s (best of 3), measured {bestMbPerSecond:F1} MB/s ({bestElapsed.TotalMilliseconds:F1} ms for {megabytes:F1} MB).");
        Assert.True(sink.RuneCount > 0);
    }

    private static byte[] BuildRealisticAnsiChunk(int targetSize)
    {
        byte[] sampleLine = Encoding.UTF8.GetBytes(
            "\x1b[38;5;39m2026-12-31 12:00:00\x1b[0m \x1b[1;32m[INFO]\x1b[0m " +
            "worker-04 processed request id=9c97bc79 status=200 latency=1.42ms bytes=4096 " +
            "\x1b[38;2;255;165;0mupstream=10.0.4.12:8080\x1b[0m\r\n");

        byte[] chunk = new byte[targetSize];
        int offset = 0;
        while (offset < targetSize)
        {
            int copy = Math.Min(sampleLine.Length, targetSize - offset);
            sampleLine.AsSpan(0, copy).CopyTo(chunk.AsSpan(offset));
            offset += copy;
        }

        return chunk;
    }
}
