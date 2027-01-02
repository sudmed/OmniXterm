using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Health;
using OmniXterm.Protocols.Ssh.Transport;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class HostHealthParserTests
{
    private const string DebianSample1 = """
        ---OXH:UNAME---
        Linux 6.1.0-21-amd64
        ---OXH:HOSTNAME---
        prod-web-01
        ---OXH:OS---
        PRETTY_NAME="Debian GNU/Linux 12 (bookworm)"
        ---OXH:STAT---
        cpu  1000 100 400 8000 500 0 0 0 0 0
        cpu0 500 50 200 4000 250 0 0 0 0 0
        cpu1 500 50 200 4000 250 0 0 0 0 0
        ---OXH:MEM---
        MemTotal:        8388608 kB
        MemFree:         2097152 kB
        MemAvailable:    6291456 kB
        Buffers:          262144 kB
        Cached:          3932160 kB
        SwapTotal:       2097152 kB
        SwapFree:        1572864 kB
        ---OXH:LOAD---
        0.42 0.35 0.28 1/240 12345
        ---OXH:UPTIME---
        366125.50 700000.00
        ---OXH:NET---
        Inter-|   Receive                                                |  Transmit
         face |bytes    packets errs drop fifo frame compressed multicast|bytes    packets errs drop fifo colls carrier compressed
            lo: 9999999    1000    0    0    0     0          0         0  9999999    1000    0    0    0     0       0          0
          eth0: 1000000    1200    0    0    0     0          0         0   500000     800    0    0    0     0       0          0
        ens192:2000000     2400    0    0    0     0          0         0  1000000    1600    0    0    0     0       0          0
        ---OXH:DF---
        Filesystem     1024-blocks      Used Available Capacity Mounted on
        tmpfs               819200      1024    818176       1% /run
        /dev/sda1        104857600  41943040  62914560      40% /
        /dev/mapper/vg0-data
                         209715200 104857600 104857600      50% /mnt/app data
        ---OXH:END---
        """;

    private const string DebianSample2 = """
        ---OXH:UNAME---
        Linux 6.1.0-21-amd64
        ---OXH:HOSTNAME---
        prod-web-01
        ---OXH:OS---
        PRETTY_NAME="Debian GNU/Linux 12 (bookworm)"
        ---OXH:STAT---
        cpu  1600 100 600 8150 550 0 0 0 0 0
        cpu0 800 50 300 4075 275 0 0 0 0 0
        cpu1 800 50 300 4075 275 0 0 0 0 0
        ---OXH:MEM---
        MemTotal:        8388608 kB
        MemAvailable:    6291456 kB
        SwapTotal:       2097152 kB
        SwapFree:        1572864 kB
        ---OXH:LOAD---
        1.25 0.80 0.50 2/241 12399
        ---OXH:UPTIME---
        366130.50 700005.00
        ---OXH:NET---
        Inter-|   Receive                                                |  Transmit
         face |bytes    packets errs drop fifo frame compressed multicast|bytes    packets errs drop fifo colls carrier compressed
            lo: 50000000   5000    0    0    0     0          0         0 50000000    5000    0    0    0     0       0          0
          eth0: 1050000    1300    0    0    0     0          0         0   525000     850    0    0    0     0       0          0
        ens192:2100000     2500    0    0    0     0          0         0  1050000    1650    0    0    0     0       0          0
        ---OXH:DF---
        Filesystem     1024-blocks      Used Available Capacity Mounted on
        /dev/sda1        104857600  41943040  62914560      40% /
        ---OXH:END---
        """;

    private const string AlpineBusyBoxSample = """
        ---OXH:UNAME---
        Linux 6.6.32-0-lts
        ---OXH:HOSTNAME---
        alpine-edge
        ---OXH:OS---
        PRETTY_NAME="Alpine Linux v3.20"
        ---OXH:STAT---
        cpu  200 0 100 700
        cpu0 200 0 100 700
        ---OXH:MEM---
        MemTotal:        1048576 kB
        MemFree:          262144 kB
        Buffers:           65536 kB
        Cached:           196608 kB
        SwapTotal:             0 kB
        SwapFree:              0 kB
        ---OXH:LOAD---
        0.10 0.05 0.01 1/32 55
        ---OXH:UPTIME---
        1200.00 1100.00
        ---OXH:NET---
        Inter-|   Receive |  Transmit
         face |bytes packets errs drop fifo frame compressed multicast|bytes packets errs drop fifo colls carrier compressed
            lo:    100 1 0 0 0 0 0 0 100 1 0 0 0 0 0 0
          eth0:  10240 10 0 0 0 0 0 0 20480 20 0 0 0 0 0 0
        ---OXH:DF---
        Filesystem           1K-blocks      Used Available Use% Mounted on
        overlay               20971520  18874368   2097152  90% /
        tmpfs                   524288         0    524288   0% /dev/shm
        ---OXH:END---
        """;

    [Fact]
    public void Parse_DebianSamples_ComputesCpuAndNetworkDeltasAndMountsAccurately()
    {
        DateTimeOffset t1 = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);
        DateTimeOffset t2 = t1.AddSeconds(5);

        bool ok1 = HostHealthProbeParser.TryParse(
            new SshExecResult(0, DebianSample1, string.Empty),
            t1,
            14.2,
            "s-1",
            "prod-web-01",
            ["prod", "web"],
            previousSample: null,
            out HostHealthSnapshot snap1,
            out HostHealthSampleState? sample1);

        Assert.True(ok1);
        Assert.NotNull(sample1);
        Assert.Equal(HostHealthState.Healthy, snap1.State);
        Assert.Equal(0.0, snap1.CpuPercent);
        Assert.Equal(2, snap1.CpuCoreCount);
        Assert.Equal("prod-web-01", snap1.Hostname);
        Assert.Equal("Debian GNU/Linux 12 (bookworm)", snap1.OsPrettyName);
        Assert.Equal("Linux 6.1.0-21-amd64", snap1.KernelInfo);
        Assert.Equal(2L * 1024 * 1024 * 1024, snap1.MemoryUsedBytes);
        Assert.Equal(8L * 1024 * 1024 * 1024, snap1.MemoryTotalBytes);
        Assert.Equal(512L * 1024 * 1024, snap1.SwapUsedBytes);
        Assert.Equal(0.42, snap1.Load1m, 2);
        Assert.Equal(TimeSpan.FromSeconds(366125.50), snap1.Uptime);
        Assert.Equal(2, snap1.Mounts.Count);
        Assert.Equal("/", snap1.Mounts[0].MountPoint);
        Assert.Equal(40.0, snap1.Mounts[0].UsagePercent);
        Assert.Equal("/mnt/app data", snap1.Mounts[1].MountPoint);
        Assert.Equal(50.0, snap1.Mounts[1].UsagePercent);
        Assert.Equal(0.0, snap1.NetworkRxBytesPerSecond);
        Assert.Equal(0.0, snap1.NetworkTxBytesPerSecond);
        Assert.DoesNotContain(snap1.NetworkInterfaces!, i => i.InterfaceName == "lo");

        bool ok2 = HostHealthProbeParser.TryParse(
            new SshExecResult(0, DebianSample2, string.Empty),
            t2,
            11.4,
            "s-1",
            "prod-web-01",
            ["prod", "web"],
            previousSample: sample1,
            out HostHealthSnapshot snap2,
            out HostHealthSampleState? sample2);

        Assert.True(ok2);
        Assert.NotNull(sample2);
        // Sample1 total=10000 idle=8500; Sample2 total=11000 idle=8700 -> deltaTotal=1000, deltaIdle=200 => 80.0%
        Assert.Equal(80.0, snap2.CpuPercent, 1);
        Assert.Equal(HostHealthState.Healthy, snap2.State);
        // Net delta over 5s: eth0 rx +50000 (10000/s) tx +25000 (5000/s); ens192 rx +100000 (20000/s) tx +50000 (10000/s)
        // Total RX = 30000 B/s, Total TX = 15000 B/s (lo excluded)
        Assert.Equal(30_000.0, snap2.NetworkRxBytesPerSecond, 1);
        Assert.Equal(15_000.0, snap2.NetworkTxBytesPerSecond, 1);
    }

    [Fact]
    public void Parse_AlpineBusyBox_FallsBackMemoryAndPreservesOverlayRootWarning()
    {
        DateTimeOffset now = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);
        bool ok = HostHealthProbeParser.TryParse(
            new SshExecResult(0, AlpineBusyBoxSample, string.Empty),
            now,
            8.0,
            "s-alpine",
            "alpine-edge",
            null,
            null,
            out HostHealthSnapshot snap,
            out _);

        Assert.True(ok);
        Assert.Equal(HostHealthState.Warning, snap.State);
        Assert.Equal("Alpine Linux v3.20", snap.OsPrettyName);
        Assert.Equal(512L * 1024 * 1024, snap.MemoryUsedBytes);
        Assert.Single(snap.Mounts);
        Assert.Equal("/", snap.Mounts[0].MountPoint);
        Assert.Equal(90.0, snap.Mounts[0].UsagePercent);
    }

    [Fact]
    public void Parse_CounterWrap_ClampsCpuAndNetworkDeltasToZero()
    {
        DateTimeOffset t1 = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);
        DateTimeOffset t2 = t1.AddSeconds(5);

        var wrappedPrevious = new HostHealthSampleState(
            CpuTotalTicks: 999_999,
            CpuIdleTicks: 900_000,
            CapturedUtc: t1,
            NetworkCounters: new Dictionary<string, NetworkCounterSample>(StringComparer.Ordinal)
            {
                ["eth0"] = new(RxBytes: 9_999_999, TxBytes: 9_999_999),
            });

        bool ok = HostHealthProbeParser.TryParse(
            new SshExecResult(0, DebianSample1, string.Empty),
            t2,
            10.0,
            "s-wrap",
            "wrap-host",
            null,
            wrappedPrevious,
            out HostHealthSnapshot snap,
            out _);

        Assert.True(ok);
        Assert.Equal(0.0, snap.CpuPercent);
        Assert.Equal(0.0, snap.NetworkRxBytesPerSecond);
        Assert.Equal(0.0, snap.NetworkTxBytesPerSecond);
    }

    [Theory]
    [InlineData(0, "% Invalid input detected at '^' marker.\r\n", "")]
    [InlineData(1, "syntax error, expecting <command>.", "")]
    [InlineData(1, "'sh' is not recognized as an internal or external command", "")]
    [InlineData(42, "", "")]
    [InlineData(1, "", "cat: /proc/stat: Permission denied")]
    [InlineData(0, "", "")]
    [InlineData(0, "---OXH:STAT---\ncpu malformed\n---OXH:MEM---\nMemTotal: 0 kB\n", "")]
    public void Parse_NonLinuxOrMalformedOutput_TransitionsGracefullyToUnsupported(
        int exitCode,
        string stdout,
        string stderr)
    {
        bool ok = HostHealthProbeParser.TryParse(
            new SshExecResult(exitCode, stdout, stderr),
            DateTimeOffset.UtcNow,
            25.0,
            "s-cisco",
            "core-switch-01",
            null,
            null,
            out HostHealthSnapshot snap,
            out HostHealthSampleState? nextSample);

        Assert.False(ok);
        Assert.Null(nextSample);
        Assert.Equal(HostHealthState.Unsupported, snap.State);
        Assert.False(string.IsNullOrWhiteSpace(snap.StatusDetail));
    }

    [Fact]
    public void Parse_TruncatedAt64KiB_SucceedsWhenCoreSectionsPresentAndTrimsIncompleteUtf8()
    {
        bool ok = HostHealthProbeParser.TryParse(
            new SshExecResult(0, DebianSample1, string.Empty, Truncated: true),
            DateTimeOffset.UtcNow,
            9.0,
            "s-trunc",
            "big-host",
            null,
            null,
            out HostHealthSnapshot snap,
            out _);

        Assert.True(ok);
        Assert.Equal(HostHealthState.Healthy, snap.State);
        Assert.Contains("64 KiB", snap.StatusDetail, StringComparison.Ordinal);

        // Verify incomplete trailing multi-byte UTF-8 sequence is stripped cleanly on truncation.
        byte[] raw = [.. Encoding.UTF8.GetBytes("hello "), 0xE2, 0x82]; // incomplete '€' (3-byte sequence cut at 2 bytes)
        string decoded = BoundedSshExecChannel.DecodeUtf8Trimmed(raw, wasTruncated: true);
        Assert.Equal("hello ", decoded);
    }

    [Fact]
    public void Parse_CriticalThreshold_ClassifiesSnapshotAsCritical()
    {
        string criticalMem = DebianSample1.Replace("MemAvailable:    6291456 kB", "MemAvailable:     200000 kB", StringComparison.Ordinal);
        bool ok = HostHealthProbeParser.TryParse(
            new SshExecResult(0, criticalMem, string.Empty),
            DateTimeOffset.UtcNow,
            12.0,
            "s-crit",
            "db-01",
            null,
            null,
            out HostHealthSnapshot snap,
            out _);

        Assert.True(ok);
        Assert.Equal(HostHealthState.Critical, snap.State);
    }

    [Fact]
    public void Parse_CraftedHugeCpuCounters_OverflowHandledGracefullyAsUnsupported()
    {
        string overflowStat = DebianSample1.Replace(
            "cpu  1000 100 400 8000 500 0 0 0 0 0",
            $"cpu  {ulong.MaxValue} 100 400 {ulong.MaxValue} 500 0 0 0 0 0",
            StringComparison.Ordinal);

        bool ok = HostHealthProbeParser.TryParse(
            new SshExecResult(0, overflowStat, string.Empty), DateTimeOffset.UtcNow, 10.0,
            "s-ovf", "crafted-host", null, null, out HostHealthSnapshot snap, out HostHealthSampleState? nextSample);

        Assert.False(ok);
        Assert.Null(nextSample);
        Assert.Equal(HostHealthState.Unsupported, snap.State);
    }

    [Fact]
    public void Parse_NonFiniteLoadAndLatencyValues_ClampedToZero()
    {
        string craftedLoad = DebianSample1.Replace(
            "0.42 0.35 0.28 1/240 12345", "NaN Infinity -Infinity 1/240 12345", StringComparison.Ordinal);

        bool ok = HostHealthProbeParser.TryParse(
            new SshExecResult(0, craftedLoad, string.Empty), DateTimeOffset.UtcNow, double.PositiveInfinity,
            "s-nan", "crafted-host", null, null, out HostHealthSnapshot snap, out _);

        Assert.True(ok);
        Assert.Equal(0.0, snap.Load1m);
        Assert.Equal(0.0, snap.Load5m);
        Assert.Equal(0.0, snap.Load15m);
        Assert.Equal(0.0, snap.LatencyMs);
        Assert.True(double.IsFinite(snap.NetworkRxBytesPerSecond));
        Assert.True(double.IsFinite(snap.NetworkTxBytesPerSecond));
    }
}
