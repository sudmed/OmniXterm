using System.Diagnostics;
using System.Text;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Parsing;
using Xunit;
using Xunit.Abstractions;

namespace OmniXterm.UnitTests.Parsing;

[Collection("SerialPerformanceBenchmarks")]
public sealed class VtParserFuzzAndBenchmarkTests(ITestOutputHelper output)
{
    private static readonly byte[] InterestingBytes =
    [
        0x00, 0x07, 0x08, 0x09, 0x0A, 0x0D, 0x0E, 0x0F,
        0x18, 0x1A, 0x1B, 0x1F, 0x20, 0x2F, 0x30, 0x39,
        0x3A, 0x3B, 0x3C, 0x3F, 0x40, 0x50, 0x58, 0x5B,
        0x5C, 0x5D, 0x5E, 0x5F, 0x6D, 0x7E, 0x7F, 0x80,
        0x90, 0x9B, 0x9C, 0x9D, 0x9E, 0x9F, 0xC0, 0xC3,
        0xE0, 0xED, 0xF0, 0xF4, 0xFE, 0xFF,
    ];

    [Fact]
    public void Fuzz_TenThousandAdversarialMalformedStreams_ZeroUnhandledExceptions()
    {
        CountingTerminalSink sink = new();
        VtTerminalParser parser = new(sink, maxOscPayloadBytes: 2048);
        Random rng = new(2026_1231);
        const int streamCount = 10_000;
        long totalBytes = 0;
        byte[] stream = new byte[512];

        for (int i = 0; i < streamCount; i++)
        {
            int len = FillAdversarialStream(rng, stream, useInterestingBytes: (i & 1) == 0);
            FeedInRandomChunks(parser, rng, stream.AsSpan(0, len));
            totalBytes += len;
            if ((i & 127) == 0)
            {
                parser.Reset();
            }
        }

        parser.Reset();
        output.WriteLine($"Fuzz passed: {streamCount:N0} adversarial malformed streams ({totalBytes:N0} bytes), 0 unhandled exceptions.");
        Assert.Equal(VtParserState.Ground, parser.State);
        Assert.True(sink.RuneCount >= 0);
    }

    private static int FillAdversarialStream(Random rng, byte[] buffer, bool useInterestingBytes)
    {
        int len = rng.Next(0, buffer.Length + 1);
        if (useInterestingBytes)
        {
            for (int j = 0; j < len; j++)
            {
                buffer[j] = InterestingBytes[rng.Next(InterestingBytes.Length)];
            }
        }
        else
        {
            rng.NextBytes(buffer.AsSpan(0, len));
        }

        return len;
    }

    private static void FeedInRandomChunks(VtTerminalParser parser, Random rng, ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            parser.Feed(ReadOnlySpan<byte>.Empty);
            return;
        }

        int offset = 0;
        while (offset < data.Length)
        {
            int step = rng.Next(1, Math.Min(32, data.Length - offset) + 1);
            parser.Feed(data.Slice(offset, step));
            offset += step;
        }
    }

    [Fact]
    public void Benchmark_FiftyMegabyteAnsiStream_ThroughputExceeds150MegabytesPerSecond()
    {
        CountingTerminalSink sink = new();
        VtTerminalParser parser = new(sink);

        byte[] chunk = BuildMixedAnsiChunk(65_536);
        const long targetBytes = 50L * 1024 * 1024;
        int iterations = (int)(targetBytes / chunk.Length);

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
            long startTs = Stopwatch.GetTimestamp();
            for (int i = 0; i < iterations; i++)
            {
                parser.Feed(chunk);
            }

            TimeSpan elapsed = Stopwatch.GetElapsedTime(startTs);
            long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;

            Assert.Equal(0, allocDelta);

            double mbPerSecond = megabytes / elapsed.TotalSeconds;
            if (mbPerSecond > bestMbPerSecond)
            {
                bestMbPerSecond = mbPerSecond;
                bestElapsed = elapsed;
            }
        }

        output.WriteLine(
            $"Benchmark (best of 3): {megabytes:F1} MB in {bestElapsed.TotalMilliseconds:F1} ms => {bestMbPerSecond:F1} MB/s (alloc delta: 0 B, runes: {sink.RuneCount:N0}).");

        Assert.True(
            bestMbPerSecond >= 150.0,
            $"Expected >= 150 MB/s on 50 MB ANSI stream (best of 3), measured {bestMbPerSecond:F1} MB/s ({bestElapsed.TotalMilliseconds:F1} ms).");
        Assert.True(sink.RuneCount > 0);
    }

    private static byte[] BuildMixedAnsiChunk(int targetSize)
    {
        byte[] sample = Encoding.UTF8.GetBytes(
            "\x1b[38;5;39m2026-12-31 12:00:00.125\x1b[0m \x1b[1;32m[INFO]\x1b[0m " +
            "session=prod-eu-west-01 host=10.20.30.40 user=deploy latency=0.85ms bytes=65536 " +
            "\x1b[38;2;255;180;40mstatus=200\x1b[0m\r\n" +
            "\x1b[38;5;208m2026-12-31 12:00:01.412\x1b[0m \x1b[1;33m[WARN]\x1b[0m " +
            "worker=pool-07 retry=1 upstream=db-primary.internal:5432 queue_depth=12 " +
            "\x1b[4mtimeout=5000ms\x1b[24m\r\n");

        byte[] chunk = new byte[targetSize];
        int offset = 0;
        while (offset < targetSize)
        {
            int copy = Math.Min(sample.Length, targetSize - offset);
            sample.AsSpan(0, copy).CopyTo(chunk.AsSpan(offset));
            offset += copy;
        }

        return chunk;
    }
}
