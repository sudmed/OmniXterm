using System.Text;
using System.Text.RegularExpressions;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;
using OmniXterm.Core.Config;
using OmniXterm.Protocols.Ssh.Health;
using OmniXterm.Protocols.Ssh.Transport;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class M305HostHealthQaTests
{
    private const string MinimalLinuxSample = """
        ---OXH:UNAME---
        Linux 6.8.12-generic
        ---OXH:STAT---
        cpu  2000 100 500 7400 0 0 0 0
        cpu0 2000 100 500 7400 0 0 0 0
        ---OXH:MEM---
        MemTotal:        4194304 kB
        MemAvailable:    3145728 kB
        ---OXH:LOAD---
        0.15 0.12 0.08 1/90 412
        ---OXH:UPTIME---
        3600.00 3500.00
        ---OXH:DF---
        Filesystem 1024-blocks Used Available Capacity Mounted on
        devtmpfs 102400 0 102400 0% /dev
        tmpfs 102400 1024 101376 1% /run
        /dev/nvme0n1p1 52428800 10485760 41943040 20% /
        ---OXH:END---
        """;

    [Fact]
    public void ProbeCommand_IsStrictlyReadOnly_NoPrivilegeEscalationOrFileWrites()
    {
        string cmd = HostHealthProbeCommand.ReadOnlyPosixProbe;

        Assert.False(string.IsNullOrWhiteSpace(cmd));
        string[] forbiddenTokens =
        [
            "sudo", " su ", "rm ", "chmod ", "chown ", "mktemp",
            "curl ", "wget ", "tee ", "dd ", ">>", "eval ", "kill ", "reboot",
        ];
        foreach (string token in forbiddenTokens)
        {
            Assert.DoesNotContain(token, cmd, StringComparison.OrdinalIgnoreCase);
        }

        // Only stderr suppression to /dev/null is acceptable; any other '>' write redirection is forbidden.
        Assert.DoesNotMatch(new Regex(@"(?<![0-9])>(?!\s*/dev/null)", RegexOptions.CultureInvariant), cmd);
        Assert.DoesNotMatch(new Regex(@"2>(?!\s*/dev/null)", RegexOptions.CultureInvariant), cmd);
    }

    [Fact]
    public void Parse_ZeroAndNegativeElapsedTime_AndLarge64BitCounters_ProduceFiniteNonNegativeMetrics()
    {
        DateTimeOffset t1 = new(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);
        long hugeRx = long.MaxValue - 500_000;
        long hugeTx = long.MaxValue - 250_000;
        string sample = BuildNetSample(hugeRx + 100_000, hugeTx + 50_000);

        var prev = new HostHealthSampleState(
            CpuTotalTicks: 10_000,
            CpuIdleTicks: 7_400,
            CapturedUtc: t1,
            NetworkCounters: new Dictionary<string, NetworkCounterSample>(StringComparer.Ordinal)
            {
                ["eth0"] = new(RxBytes: hugeRx, TxBytes: hugeTx),
            });

        // Clock skew backward (t2 < t1) and identical timestamp (t2 == t1) must yield finite non-negative rates.
        foreach (DateTimeOffset ts in new[] { t1, t1.AddSeconds(-5) })
        {
            bool ok = HostHealthProbeParser.TryParse(
                new SshExecResult(0, sample, string.Empty),
                ts,
                5.0,
                "s-skew",
                "192.0.2.10",
                null,
                prev,
                out HostHealthSnapshot snap,
                out _);

            Assert.True(ok);
            Assert.False(double.IsNaN(snap.CpuPercent) || double.IsInfinity(snap.CpuPercent));
            Assert.InRange(snap.CpuPercent, 0.0, 100.0);
            Assert.Equal(0.0, snap.NetworkRxBytesPerSecond);
            Assert.Equal(0.0, snap.NetworkTxBytesPerSecond);
        }

        // Normal positive elapsed interval with 64-bit counters computes accurate throughput without overflow.
        bool okForward = HostHealthProbeParser.TryParse(
            new SshExecResult(0, sample, string.Empty),
            t1.AddSeconds(2),
            5.0,
            "s-64",
            "192.0.2.10",
            null,
            prev,
            out HostHealthSnapshot snapFwd,
            out _);

        Assert.True(okForward);
        Assert.Equal(50_000.0, snapFwd.NetworkRxBytesPerSecond, 1);
        Assert.Equal(25_000.0, snapFwd.NetworkTxBytesPerSecond, 1);
    }

    [Fact]
    public void Parse_MissingOptionalSections_StillParsesCoreHealth_AndExcludesPseudoFilesystems()
    {
        bool ok = HostHealthProbeParser.TryParse(
            new SshExecResult(0, MinimalLinuxSample, string.Empty),
            DateTimeOffset.UtcNow,
            9.5,
            "s-min",
            "192.0.2.11",
            ["edge"],
            null,
            out HostHealthSnapshot snap,
            out HostHealthSampleState? next);

        Assert.True(ok);
        Assert.NotNull(next);
        Assert.Equal(HostHealthState.Healthy, snap.State);
        Assert.Equal(1, snap.CpuCoreCount);
        Assert.Single(snap.Mounts);
        Assert.Equal("/", snap.Mounts[0].MountPoint);
        Assert.Equal(20.0, snap.Mounts[0].UsagePercent);
        Assert.Equal(0.0, snap.NetworkRxBytesPerSecond);
    }

    [Theory]
    [InlineData(0, "FreeBSD 14.1-RELEASE\n", "")]
    [InlineData(0, "Darwin 23.5.0\n", "")]
    [InlineData(0, "error: unknown command: sh\r\n", "")]
    [InlineData(0, "bad command name sh (line 1 column 1)\r\n", "")]
    [InlineData(127, "", "sh: not found")]
    public void Parse_NonLinuxAppliancesAndBsd_TransitionGracefullyToUnsupported(
        int exitCode,
        string stdout,
        string stderr)
    {
        bool ok = HostHealthProbeParser.TryParse(
            new SshExecResult(exitCode, stdout, stderr),
            DateTimeOffset.UtcNow,
            18.0,
            "s-appliance",
            "192.0.2.12",
            null,
            null,
            out HostHealthSnapshot snap,
            out HostHealthSampleState? next);

        Assert.False(ok);
        Assert.Null(next);
        Assert.Equal(HostHealthState.Unsupported, snap.State);
        Assert.False(string.IsNullOrWhiteSpace(snap.StatusDetail));
    }

    [Fact]
    public void Parse_OversizedFloodTruncated_NeverThrows_AndDecodeUtf8TrimsPartialSequences()
    {
        string garbageFlood = new('X', 65_536);
        bool okGarbage = HostHealthProbeParser.TryParse(
            new SshExecResult(0, garbageFlood, string.Empty, Truncated: true),
            DateTimeOffset.UtcNow,
            15.0,
            "s-flood",
            "192.0.2.13",
            null,
            null,
            out HostHealthSnapshot snapGarbage,
            out _);

        Assert.False(okGarbage);
        Assert.Equal(HostHealthState.Unsupported, snapGarbage.State);

        Assert.Equal(string.Empty, BoundedSshExecChannel.DecodeUtf8Trimmed([], wasTruncated: true));
        Assert.Equal("ok", BoundedSshExecChannel.DecodeUtf8Trimmed([.. Encoding.UTF8.GetBytes("ok"), 0xC3], wasTruncated: true));
        Assert.Equal("hi", BoundedSshExecChannel.DecodeUtf8Trimmed([.. Encoding.UTF8.GetBytes("hi"), 0xF0, 0x9F, 0x98], wasTruncated: true));
        Assert.Equal("ok€", BoundedSshExecChannel.DecodeUtf8Trimmed(Encoding.UTF8.GetBytes("ok€"), wasTruncated: false));
    }

    [Fact]
    public async Task Monitor_NeverWritesToInteractivePty_AndStopAsyncHaltsPollingCleanly()
    {
        var firstHealthy = new TaskCompletionSource<HostHealthSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new RecordingExecTransport((_, _, _, _) =>
            Task.FromResult(new SshExecResult(0, MinimalLinuxSample, string.Empty)));

        await using var monitor = new SshHostHealthMonitor("s-pty", "192.0.2.20", transport);
        monitor.SnapshotUpdated += s =>
        {
            if (s.State == HostHealthState.Healthy)
            {
                firstHealthy.TrySetResult(s);
            }
        };

        await monitor.StartAsync(TimeSpan.FromSeconds(2));
        _ = await firstHealthy.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // Idempotent second StartAsync must not break or clear state.
        await monitor.StartAsync(TimeSpan.FromSeconds(2));
        Assert.True(monitor.IsEnabled);

        await monitor.StopAsync();
        Assert.False(monitor.IsEnabled);
        Assert.Equal(0, transport.PtyWriteCount);

        int countAfterStop = transport.ExecCount;
        await Task.Delay(150);
        Assert.Equal(countAfterStop, transport.ExecCount);
    }

    [Fact]
    public async Task Monitor_ExecException_DegradesCleanlyWithoutCrashingBackgroundLoop()
    {
        var transport = new RecordingExecTransport((_, _, _, _) =>
            Task.FromException<SshExecResult>(new IOException("Simulated channel failure")));

        await using var monitor = new SshHostHealthMonitor("s-err", "192.0.2.21", transport);
        await monitor.RefreshNowAsync();

        Assert.NotNull(monitor.LatestSnapshot);
        Assert.Equal(HostHealthState.Unsupported, monitor.LatestSnapshot.State);
        Assert.Equal(0, transport.PtyWriteCount);
    }

    [Fact]
    public async Task MonitorFactory_EnforcesEnterprisePolicyAcrossCreatedMonitors()
    {
        var blockedPolicy = new PolicyService(new EnterprisePolicy(DisableHostHealthProbes: true));
        var factory = new SshHostHealthMonitorFactory(blockedPolicy);
        var transport = new RecordingExecTransport((_, _, _, _) =>
            Task.FromResult(new SshExecResult(0, MinimalLinuxSample, string.Empty)));

        await using IHostHealthMonitor monitor = factory.Create("s-fac", "192.0.2.22", transport, ["prod"]);
        await monitor.StartAsync(TimeSpan.FromSeconds(2));
        await monitor.RefreshNowAsync();

        Assert.False(monitor.IsEnabled);
        Assert.Equal(0, transport.ExecCount);
        Assert.Equal(0, transport.PtyWriteCount);
        Assert.Equal(HostHealthState.Disabled, monitor.LatestSnapshot?.State);
    }

    private static string BuildNetSample(long rxBytes, long txBytes) => $"""
        ---OXH:UNAME---
        Linux 6.8.12-generic
        ---OXH:STAT---
        cpu  2500 100 700 7700 0 0 0 0
        cpu0 2500 100 700 7700 0 0 0 0
        ---OXH:MEM---
        MemTotal:        4194304 kB
        MemAvailable:    3145728 kB
        ---OXH:LOAD---
        0.25 0.20 0.15 1/90 420
        ---OXH:UPTIME---
        3605.00 3505.00
        ---OXH:NET---
        Inter-|   Receive |  Transmit
         face |bytes packets errs drop fifo frame compressed multicast|bytes packets errs drop fifo colls carrier compressed
          eth0: {rxBytes} 100 0 0 0 0 0 0 {txBytes} 100 0 0 0 0 0 0
        ---OXH:DF---
        Filesystem 1024-blocks Used Available Capacity Mounted on
        /dev/vda1 52428800 10485760 41943040 20% /
        ---OXH:END---
        """;

    private sealed class RecordingExecTransport(
        Func<string, TimeSpan, int, CancellationToken, Task<SshExecResult>> handler) : ISshTransport
    {
        private int _execCount;
        private int _ptyWriteCount;

        public string SessionId { get; } = $"qa-stub-{Guid.NewGuid():N}";
        public bool IsConnected { get; private set; } = true;
        public bool IsRunning => IsConnected;
        public int? ProcessId => null;
        public int? ExitCode => null;
        public int ExecCount => Volatile.Read(ref _execCount);
        public int PtyWriteCount => Volatile.Read(ref _ptyWriteCount);

        public event Action<ReadOnlyMemory<byte>>? DataReceived { add { } remove { } }
        public event Action<int>? Exited { add { } remove { } }
        public event Action<bool, string?>? ConnectionStateChanged { add { } remove { } }

        public Task ConnectAsync(
            SshConnectionOptions options,
            Func<HostKeyChallenge, Task<HostKeyDecision>> hostKeyVerifier,
            Func<string, string, bool, Task<string?>> interactivePrompt,
            CancellationToken ct = default) => Task.CompletedTask;

        public Task StartAsync(int columns, int rows, CancellationToken ct = default) => Task.CompletedTask;

        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _ptyWriteCount);
            return ValueTask.CompletedTask;
        }

        public Task ResizeAsync(int columns, int rows, CancellationToken ct = default) => Task.CompletedTask;

        public Task TerminateAsync(CancellationToken ct = default)
        {
            IsConnected = false;
            return Task.CompletedTask;
        }

        public Task<ISftpClient> OpenSftpAsync(CancellationToken ct = default) =>
            throw new NotSupportedException("SFTP is not used in QA health unit tests.");

        public Task<SshExecResult> ExecuteCommandAsync(
            string command,
            TimeSpan timeout,
            int maxOutputBytes = 65_536,
            CancellationToken ct = default)
        {
            Interlocked.Increment(ref _execCount);
            return handler(command, timeout, maxOutputBytes, ct);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
