using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Health;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class M305HostHealthSecurityFixesQaTests
{
    private const string BaseSample = """
        ---OXH:UNAME---
        Linux 6.6.15-amd64
        ---OXH:STAT---
        cpu  1000 100 400 8000 500 0 0 0 0 0
        cpu0 1000 100 400 8000 500 0 0 0 0 0
        ---OXH:MEM---
        MemTotal:        8388608 kB
        MemAvailable:    6291456 kB
        ---OXH:LOAD---
        0.50 0.40 0.30 1/120 333
        ---OXH:UPTIME---
        10000.00 9000.00
        ---OXH:DF---
        Filesystem 1024-blocks Used Available Capacity Mounted on
        /dev/vda1 10485760 2097152 8388608 20% /
        ---OXH:END---
        """;

    [Theory]
    [InlineData("cpu  18446744073709551615 1 0 0 0 0 0 0")]
    [InlineData("cpu  9223372036854775807 9223372036854775807 9223372036854775807 100 0 0 0 0")]
    [InlineData("cpu  99999999999999999999999999999 0 0 100 0 0 0 0")]
    [InlineData("cpu  -100 200 300 400 0 0 0 0")]
    public void Parse_OverflowOrNegativeProcStat_NeverThrows_AndReturnsUnsupported(string craftedCpuLine)
    {
        string payload = BaseSample.Replace(
            "cpu  1000 100 400 8000 500 0 0 0 0 0",
            craftedCpuLine,
            StringComparison.Ordinal);

        bool ok = HostHealthProbeParser.TryParse(
            new SshExecResult(0, payload, string.Empty),
            DateTimeOffset.UtcNow,
            10.0,
            "s-ovf-qa",
            "192.0.2.40",
            null,
            null,
            out HostHealthSnapshot snap,
            out HostHealthSampleState? next);

        Assert.False(ok);
        Assert.Null(next);
        Assert.Equal(HostHealthState.Unsupported, snap.State);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(-42.5)]
    public void Parse_NonFiniteOrNegativeLatencyAndUptime_ClampsCleanlyToFiniteNonNegative(double craftedLatency)
    {
        string payload = BaseSample
            .Replace("0.50 0.40 0.30 1/120 333", "-Infinity NaN Infinity 1/120 333", StringComparison.Ordinal)
            .Replace("10000.00 9000.00", "NaN 9000.00", StringComparison.Ordinal);

        bool ok = HostHealthProbeParser.TryParse(
            new SshExecResult(0, payload, string.Empty),
            DateTimeOffset.UtcNow,
            craftedLatency,
            "s-finite-qa",
            "192.0.2.41",
            null,
            null,
            out HostHealthSnapshot snap,
            out _);

        Assert.True(ok);
        Assert.True(double.IsFinite(snap.LatencyMs) && snap.LatencyMs >= 0.0);
        Assert.True(double.IsFinite(snap.Load1m) && snap.Load1m >= 0.0);
        Assert.True(double.IsFinite(snap.Load5m) && snap.Load5m >= 0.0);
        Assert.True(double.IsFinite(snap.Load15m) && snap.Load15m >= 0.0);
        Assert.True(double.IsFinite(snap.CpuPercent) && snap.CpuPercent is >= 0.0 and <= 100.0);
        Assert.True(snap.Uptime >= TimeSpan.Zero);
    }

    [Fact]
    public async Task Monitor_ParallelRefreshAndDisposeRace_CompletesCleanlyAndGuardsPostDisposeCalls()
    {
        for (int round = 0; round < 5; round++)
        {
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var transport = new SlowRaceTransport(async ct =>
            {
                entered.TrySetResult(true);
                await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
                return new SshExecResult(0, BaseSample, string.Empty);
            });

            var monitor = new SshHostHealthMonitor($"s-race-{round}", "192.0.2.42", transport);
            Task r1 = monitor.RefreshNowAsync();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Task r2 = monitor.RefreshNowAsync();

            await monitor.DisposeAsync();
            await Task.WhenAll(r1, r2).WaitAsync(TimeSpan.FromSeconds(2));
            await monitor.DisposeAsync();

            int countAtDispose = transport.ExecCount;
            await Assert.ThrowsAsync<ObjectDisposedException>(() => monitor.RefreshNowAsync());
            await Assert.ThrowsAsync<ObjectDisposedException>(() => monitor.StartAsync(TimeSpan.FromSeconds(2)));
            Assert.False(monitor.IsEnabled);
            Assert.Equal(countAtDispose, transport.ExecCount);
        }
    }

    private sealed class SlowRaceTransport(Func<CancellationToken, Task<SshExecResult>> handler) : ISshTransport
    {
        private int _execCount;

        public string SessionId { get; } = $"qa-race-{Guid.NewGuid():N}";
        public bool IsConnected => true;
        public bool IsRunning => true;
        public int? ProcessId => null;
        public int? ExitCode => null;
        public int ExecCount => Volatile.Read(ref _execCount);

        public event Action<ReadOnlyMemory<byte>>? DataReceived { add { } remove { } }
        public event Action<int>? Exited { add { } remove { } }
        public event Action<bool, string?>? ConnectionStateChanged { add { } remove { } }

        public Task ConnectAsync(
            SshConnectionOptions options,
            Func<HostKeyChallenge, Task<HostKeyDecision>> hostKeyVerifier,
            Func<string, string, bool, Task<string?>> interactivePrompt,
            CancellationToken ct = default) => Task.CompletedTask;

        public Task StartAsync(int columns, int rows, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default) => ValueTask.CompletedTask;
        public Task ResizeAsync(int columns, int rows, CancellationToken ct = default) => Task.CompletedTask;
        public Task TerminateAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<ISftpClient> OpenSftpAsync(CancellationToken ct = default) => throw new NotSupportedException();

        public Task<SshExecResult> ExecuteCommandAsync(
            string command,
            TimeSpan timeout,
            int maxOutputBytes = 65_536,
            CancellationToken ct = default)
        {
            Interlocked.Increment(ref _execCount);
            return handler(ct);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
