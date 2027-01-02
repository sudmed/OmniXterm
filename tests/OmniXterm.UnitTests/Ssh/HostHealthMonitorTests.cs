using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;
using OmniXterm.Core.Config;
using OmniXterm.Protocols.Ssh.Health;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class HostHealthMonitorTests
{
    private const string ValidSample = """
        ---OXH:UNAME---
        Linux 6.6.10
        ---OXH:HOSTNAME---
        app-01
        ---OXH:OS---
        PRETTY_NAME="Ubuntu 24.04 LTS"
        ---OXH:STAT---
        cpu  1000 0 500 8500 0 0 0 0
        cpu0 500 0 250 4250 0 0 0 0
        cpu1 500 0 250 4250 0 0 0 0
        ---OXH:MEM---
        MemTotal:        4194304 kB
        MemAvailable:    3145728 kB
        ---OXH:LOAD---
        0.20 0.15 0.10 1/100 99
        ---OXH:UPTIME---
        86400.00 170000.00
        ---OXH:NET---
        Inter-|   Receive |  Transmit
         face |bytes packets errs drop fifo frame compressed multicast|bytes packets errs drop fifo colls carrier compressed
          eth0:  1000 1 0 0 0 0 0 0 2000 2 0 0 0 0 0 0
        ---OXH:DF---
        Filesystem 1024-blocks Used Available Capacity Mounted on
        /dev/vda1 10485760 2097152 8388608 20% /
        ---OXH:END---
        """;

    [Fact]
    public async Task Monitor_IsStrictlyOptIn_ExecutesZeroProbesUntilStarted()
    {
        var transport = new StubExecSshTransport(_ => Task.FromResult(new SshExecResult(0, ValidSample, string.Empty)));
        await using var monitor = new SshHostHealthMonitor("s-1", "app-01", transport);

        Assert.False(monitor.IsEnabled);
        Assert.Null(monitor.LatestSnapshot);
        Assert.Equal(0, transport.ExecCount);
    }

    [Fact]
    public async Task Monitor_EnforcesDisableHostHealthProbesPolicy_EmitsDisabledWithZeroExecTraffic()
    {
        var policy = new PolicyService(new EnterprisePolicy(DisableHostHealthProbes: true));
        var transport = new StubExecSshTransport(_ => Task.FromResult(new SshExecResult(0, ValidSample, string.Empty)));
        await using var monitor = new SshHostHealthMonitor("s-pol", "app-01", transport, policy);

        var states = new List<HostHealthState>();
        monitor.SnapshotUpdated += s => states.Add(s.State);

        await monitor.StartAsync(TimeSpan.FromSeconds(2));
        await monitor.RefreshNowAsync();

        Assert.False(monitor.IsEnabled);
        Assert.Equal(0, transport.ExecCount);
        Assert.NotNull(monitor.LatestSnapshot);
        Assert.Equal(HostHealthState.Disabled, monitor.LatestSnapshot.State);
        Assert.Contains("Enterprise Policy", monitor.LatestSnapshot.StatusDetail, StringComparison.OrdinalIgnoreCase);
        Assert.All(states, s => Assert.Equal(HostHealthState.Disabled, s));
    }

    [Fact]
    public void PolicyService_LoadsDisableHostHealthProbesFromPolicyJson()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ox-m305-pol-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "policy.json"), """{"DisableHostHealthProbes": true}""");
            var service = new PolicyService(dir);
            Assert.True(service.Current.DisableHostHealthProbes);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Monitor_EnforcesHardTimeoutAndOutputByteCapOnEveryProbe()
    {
        TimeSpan observedTimeout = default;
        int observedMaxBytes = 0;
        string observedCommand = string.Empty;

        var transport = new StubExecSshTransport((cmd, timeout, maxBytes, _) =>
        {
            observedCommand = cmd;
            observedTimeout = timeout;
            observedMaxBytes = maxBytes;
            return Task.FromResult(new SshExecResult(0, ValidSample, string.Empty));
        });

        // Attempt to pass oversize timeout (30s) and oversize byte cap (10 MiB); monitor MUST clamp both!
        await using var monitor = new SshHostHealthMonitor(
            "s-cap",
            "app-01",
            transport,
            probeTimeout: TimeSpan.FromSeconds(30),
            maxOutputBytes: 10 * 1024 * 1024);

        await monitor.RefreshNowAsync();

        Assert.Equal(HostHealthProbeCommand.ReadOnlyPosixProbe, observedCommand);
        Assert.True(observedTimeout <= TimeSpan.FromSeconds(2));
        Assert.True(observedMaxBytes <= 65_536);
        Assert.DoesNotContain("sudo", observedCommand, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Monitor_UnsupportedHost_StopsPollingWithoutRetrySpam_UntilExplicitRefresh()
    {
        var tcsUnsupported = new TaskCompletionSource<HostHealthSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new StubExecSshTransport(_ =>
            Task.FromResult(new SshExecResult(0, "% Invalid input detected at '^' marker.", string.Empty)));

        await using var monitor = new SshHostHealthMonitor("s-cisco", "cisco-core", transport);
        monitor.SnapshotUpdated += s =>
        {
            if (s.State == HostHealthState.Unsupported)
            {
                tcsUnsupported.TrySetResult(s);
            }
        };

        await monitor.StartAsync(TimeSpan.FromSeconds(2));
        HostHealthSnapshot snap = await tcsUnsupported.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(HostHealthState.Unsupported, snap.State);

        await Task.Delay(250);
        Assert.False(monitor.IsEnabled);
        Assert.Equal(1, transport.ExecCount);

        // Explicit user refresh IS allowed to probe once more.
        await monitor.RefreshNowAsync();
        Assert.Equal(2, transport.ExecCount);
        Assert.Equal(HostHealthState.Unsupported, monitor.LatestSnapshot?.State);
    }

    [Fact]
    public async Task Monitor_HangingProbe_CancelsAtTimeoutAndDegradesCleanlyToUnsupported()
    {
        var transport = new StubExecSshTransport(async (_, _, _, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            return new SshExecResult(0, ValidSample, string.Empty);
        });

        await using var monitor = new SshHostHealthMonitor(
            "s-timeout",
            "slow-box",
            transport,
            probeTimeout: TimeSpan.FromMilliseconds(120));

        await monitor.RefreshNowAsync();

        Assert.NotNull(monitor.LatestSnapshot);
        Assert.Equal(HostHealthState.Unsupported, monitor.LatestSnapshot.State);
        Assert.Contains("timed out", monitor.LatestSnapshot.StatusDetail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Monitor_StopsCleanlyOnSshDisconnect_WithZeroFurtherProbes()
    {
        var healthyTcs = new TaskCompletionSource<HostHealthSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnectedTcs = new TaskCompletionSource<HostHealthSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new StubExecSshTransport(_ => Task.FromResult(new SshExecResult(0, ValidSample, string.Empty)));

        await using var monitor = new SshHostHealthMonitor("s-disc", "app-01", transport);
        monitor.SnapshotUpdated += s =>
        {
            if (s.State == HostHealthState.Healthy)
            {
                healthyTcs.TrySetResult(s);
            }
            else if (s.State == HostHealthState.Disconnected)
            {
                disconnectedTcs.TrySetResult(s);
            }
        };

        await monitor.StartAsync(TimeSpan.FromSeconds(2));
        _ = await healthyTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(monitor.IsEnabled);

        transport.SimulateDisconnect("Network dropped");
        HostHealthSnapshot disc = await disconnectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(HostHealthState.Disconnected, disc.State);
        Assert.False(monitor.IsEnabled);
        int countAtDisconnect = transport.ExecCount;
        await Task.Delay(150);
        Assert.Equal(countAtDisconnect, transport.ExecCount);
    }

    [Fact]
    public async Task Monitor_ConcurrentRefreshAndDispose_CompletesWithoutObjectDisposedException()
    {
        var probeEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new StubExecSshTransport(async (_, _, _, ct) =>
        {
            probeEntered.TrySetResult(true);
            await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            return new SshExecResult(0, ValidSample, string.Empty);
        });

        var monitor = new SshHostHealthMonitor("s-race", "app-01", transport);
        Task refreshTask = Task.Run(() => monitor.RefreshNowAsync());
        await probeEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        // Concurrently dispose while RefreshNowAsync is in-flight — must NOT throw ObjectDisposedException.
        await monitor.DisposeAsync();
        await refreshTask.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.False(monitor.IsEnabled);
    }

    private sealed class StubExecSshTransport : ISshTransport
    {
        private readonly Func<string, TimeSpan, int, CancellationToken, Task<SshExecResult>> _handler;
        private int _execCount;

        public StubExecSshTransport(Func<string, Task<SshExecResult>> simpleHandler)
            : this((cmd, _, _, _) => simpleHandler(cmd))
        {
        }

        public StubExecSshTransport(Func<string, TimeSpan, int, CancellationToken, Task<SshExecResult>> handler)
        {
            _handler = handler;
        }

        public string SessionId { get; } = $"stub-{Guid.NewGuid():N}";

        public bool IsConnected { get; private set; } = true;

        public bool IsRunning => IsConnected;

        public int? ProcessId => null;

        public int? ExitCode => null;

        public int ExecCount => Volatile.Read(ref _execCount);

        public event Action<ReadOnlyMemory<byte>>? DataReceived
        {
            add { }
            remove { }
        }

        public event Action<int>? Exited
        {
            add { }
            remove { }
        }

        public event Action<bool, string?>? ConnectionStateChanged;

        public void SimulateDisconnect(string reason)
        {
            IsConnected = false;
            ConnectionStateChanged?.Invoke(false, reason);
        }

        public Task ConnectAsync(
            SshConnectionOptions options,
            Func<HostKeyChallenge, Task<HostKeyDecision>> hostKeyVerifier,
            Func<string, string, bool, Task<string?>> interactivePrompt,
            CancellationToken ct = default) => Task.CompletedTask;

        public Task StartAsync(int columns, int rows, CancellationToken ct = default) => Task.CompletedTask;

        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default) => ValueTask.CompletedTask;

        public Task ResizeAsync(int columns, int rows, CancellationToken ct = default) => Task.CompletedTask;

        public Task TerminateAsync(CancellationToken ct = default)
        {
            SimulateDisconnect("Terminated");
            return Task.CompletedTask;
        }

        public Task<ISftpClient> OpenSftpAsync(CancellationToken ct = default) =>
            throw new NotSupportedException("SFTP not used in health monitor unit tests.");

        public Task<SshExecResult> ExecuteCommandAsync(
            string command,
            TimeSpan timeout,
            int maxOutputBytes = 65_536,
            CancellationToken ct = default)
        {
            Interlocked.Increment(ref _execCount);
            return _handler(command, timeout, maxOutputBytes, ct);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
