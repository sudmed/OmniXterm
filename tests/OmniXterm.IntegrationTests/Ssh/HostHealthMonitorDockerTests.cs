using System.Diagnostics;
using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;
using OmniXterm.Protocols.Ssh.Health;
using OmniXterm.Protocols.Ssh.Pool;
using Xunit;
using static OmniXterm.IntegrationTests.Ssh.SftpScpDockerTestHelpers;

namespace OmniXterm.IntegrationTests.Ssh;

[Trait("Category", "Docker")]
public sealed class HostHealthMonitorDockerTests
{
    [Fact]
    public async Task OptIn_HostHealthMonitor_RunsTwoConsecutiveProbes_OverMultiplexedSsh_WithZeroPtyInjection()
    {
        string tempDir = CreateTempDir("m305-health-mux");
        try
        {
            await using var pool = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15));
            await using ISshMultiplexedTransport transport = await ConnectMultiplexedAsync(
                pool, HarnessHost, TargetSshPort, Path.Combine(tempDir, "known_hosts"));

            var ptyStreamLog = new StringBuilder();
            object ptyGate = new();
            transport.DataReceived += chunk =>
            {
                lock (ptyGate)
                {
                    ptyStreamLog.Append(Encoding.UTF8.GetString(chunk.Span));
                }
            };

            ShellProbeSession shell = await StartInteractiveShellAsync(transport);
            Assert.Equal(1, pool.ActiveSessionCount);

            await using var monitor = new SshHostHealthMonitor("docker-health-1", "openssh-target", transport, tags: ["docker"]);
            Assert.False(monitor.IsEnabled);
            Assert.Null(monitor.LatestSnapshot);

            List<HostHealthSnapshot> snapshots = await CollectTwoHealthySnapshotsAsync(monitor);
            AssertValidLinuxSnapshot(snapshots[0]);
            AssertValidLinuxSnapshot(snapshots[1]);
            Assert.True(snapshots[1].CapturedUtc > snapshots[0].CapturedUtc);
            Assert.Equal(1, pool.ActiveSessionCount);

            await monitor.StopAsync();
            Assert.False(monitor.IsEnabled);

            string token = $"HEALTH_SHELL_OK_{Guid.NewGuid():N}";
            _ = await shell.SendEchoAndMeasureAsync(token, TimeSpan.FromSeconds(10));
            string fullPtyText;
            lock (ptyGate)
            {
                fullPtyText = ptyStreamLog.ToString();
            }

            Assert.Contains(token, fullPtyText, StringComparison.Ordinal);
            Assert.DoesNotContain("---OXH:STAT---", fullPtyText, StringComparison.Ordinal);
            Assert.DoesNotContain("---OXH:UNAME---", fullPtyText, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task BoundedSshExecChannel_Enforces64KiBCap_And_2sTimeout_WithoutBreakingConcurrentShell()
    {
        string tempDir = CreateTempDir("m305-bounded-exec");
        try
        {
            await using var pool = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15));
            await using ISshMultiplexedTransport transport = await ConnectMultiplexedAsync(
                pool, HarnessHost, TargetSshPort, Path.Combine(tempDir, "known_hosts"));
            ShellProbeSession shell = await StartInteractiveShellAsync(transport);

            // 1) Enforce <= 64 KiB cap on a 200 KiB stdout flood without breaking the concurrent PTY shell.
            SshExecResult flood = await transport.ExecuteCommandAsync(
                "head -c 200000 /dev/zero | tr '\\0' 'A'",
                timeout: TimeSpan.FromSeconds(5),
                maxOutputBytes: 65_536);

            Assert.True(flood.Truncated);
            int floodBytes = Encoding.UTF8.GetByteCount(flood.StandardOutput);
            Assert.InRange(floodBytes, 1, 65_536);
            Assert.True(transport.IsConnected);
            Assert.Equal(1, pool.ActiveSessionCount);
            _ = await shell.SendEchoAndMeasureAsync($"AFTER_FLOOD_{Guid.NewGuid():N}", TimeSpan.FromSeconds(10));

            // 2) Enforce <= 2s timeout on `sleep 10` without hanging or breaking the concurrent shell/exec channel.
            var sw = Stopwatch.StartNew();
            Exception? timeoutEx = await Record.ExceptionAsync(() =>
                transport.ExecuteCommandAsync(
                    "sleep 10",
                    timeout: TimeSpan.FromSeconds(2),
                    maxOutputBytes: 65_536));
            sw.Stop();

            Assert.NotNull(timeoutEx);
            Assert.True(
                timeoutEx is OperationCanceledException or TimeoutException,
                $"Expected OperationCanceledException or TimeoutException, got {timeoutEx.GetType().Name}: {timeoutEx.Message}");
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(6), $"Timeout took too long: {sw.Elapsed}");
            Assert.True(transport.IsConnected);
            Assert.Equal(1, pool.ActiveSessionCount);

            _ = await shell.SendEchoAndMeasureAsync($"AFTER_TIMEOUT_{Guid.NewGuid():N}", TimeSpan.FromSeconds(10));
            SshExecResult recovery = await transport.ExecuteCommandAsync(
                "echo EXEC_CHANNEL_RECOVERED",
                timeout: TimeSpan.FromSeconds(5),
                maxOutputBytes: 65_536);
            Assert.Equal(0, recovery.ExitCode);
            Assert.Contains("EXEC_CHANNEL_RECOVERED", recovery.StandardOutput, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task EnterprisePolicy_DisableHostHealthProbes_BlocksAllProbes_AgainstRealOpenSsh()
    {
        string tempDir = CreateTempDir("m305-policy-block");
        try
        {
            await using var pool = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15));
            await using ISshMultiplexedTransport transport = await ConnectMultiplexedAsync(
                pool, HarnessHost, TargetSshPort, Path.Combine(tempDir, "known_hosts"));

            var policy = new FixedPolicyService(new EnterprisePolicy(DisableHostHealthProbes: true));
            await using var monitor = new SshHostHealthMonitor("docker-pol", "openssh-target", transport, policy);

            await monitor.StartAsync(TimeSpan.FromSeconds(2));
            await monitor.RefreshNowAsync();

            Assert.False(monitor.IsEnabled);
            Assert.Equal(HostHealthState.Disabled, monitor.LatestSnapshot?.State);
            Assert.Equal(1, pool.ActiveSessionCount);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task ConsecutiveHealthProbes_ExceedingOpenSshMaxSessions_NeverExhaustsChannelSlots_AlongsideActiveShell()
    {
        const int probeCount = 15;
        string tempDir = CreateTempDir("m305-maxsessions");
        try
        {
            await using var pool = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15));
            await using ISshMultiplexedTransport transport = await ConnectMultiplexedAsync(
                pool, HarnessHost, TargetSshPort, Path.Combine(tempDir, "known_hosts"));
            ShellProbeSession shell = await StartInteractiveShellAsync(transport);

            await using var monitor = new SshHostHealthMonitor("docker-maxsess", "openssh-target", transport, tags: ["docker"]);
            for (int i = 0; i < probeCount; i++)
            {
                await monitor.RefreshNowAsync();
                Assert.NotNull(monitor.LatestSnapshot);
                AssertValidLinuxSnapshot(monitor.LatestSnapshot);
            }

            Assert.Equal(1, pool.ActiveSessionCount);
            Assert.True(transport.IsConnected);
            Assert.True(transport.IsRunning);

            _ = await shell.SendEchoAndMeasureAsync($"AFTER_15_PROBES_{Guid.NewGuid():N}", TimeSpan.FromSeconds(10));
            SshExecResult finalExec = await transport.ExecuteCommandAsync(
                "echo MAXSESSIONS_OK",
                timeout: TimeSpan.FromSeconds(5),
                maxOutputBytes: 65_536);
            Assert.Equal(0, finalExec.ExitCode);
            Assert.Contains("MAXSESSIONS_OK", finalExec.StandardOutput, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    private static async Task<List<HostHealthSnapshot>> CollectTwoHealthySnapshotsAsync(IHostHealthMonitor monitor)
    {
        var collected = new List<HostHealthSnapshot>();
        var twoReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        object gate = new();

        monitor.SnapshotUpdated += snapshot =>
        {
            if (snapshot.State is HostHealthState.Healthy or HostHealthState.Warning or HostHealthState.Critical)
            {
                lock (gate)
                {
                    collected.Add(snapshot);
                    if (collected.Count >= 2)
                    {
                        twoReady.TrySetResult(true);
                    }
                }
            }
        };

        await monitor.StartAsync(TimeSpan.FromSeconds(2));
        _ = await twoReady.Task.WaitAsync(TimeSpan.FromSeconds(12));

        lock (gate)
        {
            return [.. collected];
        }
    }

    private static void AssertValidLinuxSnapshot(HostHealthSnapshot snapshot)
    {
        Assert.Contains(snapshot.State, new[] { HostHealthState.Healthy, HostHealthState.Warning, HostHealthState.Critical });
        Assert.False(double.IsNaN(snapshot.CpuPercent) || double.IsInfinity(snapshot.CpuPercent));
        Assert.InRange(snapshot.CpuPercent, 0.0, 100.0);
        Assert.True(snapshot.MemoryTotalBytes > 0, "Expected positive MemoryTotalBytes.");
        Assert.True(snapshot.MemoryUsedBytes >= 0 && snapshot.MemoryUsedBytes <= snapshot.MemoryTotalBytes);
        Assert.True(snapshot.Uptime > TimeSpan.Zero, "Expected positive Uptime.");
        Assert.True(snapshot.LatencyMs >= 0);
        Assert.Contains("Linux", snapshot.KernelInfo ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(snapshot.Mounts);
        Assert.True(snapshot.NetworkRxBytesPerSecond >= 0);
        Assert.True(snapshot.NetworkTxBytesPerSecond >= 0);
    }

    private sealed class FixedPolicyService(EnterprisePolicy policy) : IPolicyService
    {
        public EnterprisePolicy Current { get; } = policy;

        public Task ReloadAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
}
