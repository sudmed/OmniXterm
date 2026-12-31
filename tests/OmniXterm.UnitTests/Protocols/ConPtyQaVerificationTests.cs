using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Protocols.Local.ConPty;
using Xunit;

namespace OmniXterm.UnitTests.Protocols;

[Collection("ConPtyLive")]
public sealed class ConPtyQaVerificationTests
{
    private static readonly TimeSpan IoTimeout = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData(0, 24)]
    [InlineData(80, 0)]
    [InlineData(-1, 24)]
    [InlineData(80, -1)]
    [InlineData(short.MaxValue + 1, 24)]
    [InlineData(80, short.MaxValue + 1)]
    public async Task StartAsync_InvalidDimensions_ThrowsArgumentOutOfRangeException(int cols, int rows)
    {
        var factory = new ConPtySessionFactory();
        await using IPtySession session = factory.Create(new PtyOptions("cmd.exe"));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.StartAsync(cols, rows));
        Assert.False(session.IsRunning);
        Assert.Null(session.ProcessId);
    }

    [Fact]
    public async Task ResizeAsync_InvalidDimensions_RejectedAndSessionRemainsUsable()
    {
        var factory = new ConPtySessionFactory();
        await using IPtySession session = factory.Create(new PtyOptions("cmd.exe"));
        var acc = new ConPtyOutputBuffer(session);

        await session.StartAsync(80, 24);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.ResizeAsync(0, 24));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.ResizeAsync(80, 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.ResizeAsync(-5, 24));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.ResizeAsync(80, -5));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.ResizeAsync(short.MaxValue + 1, 24));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.ResizeAsync(80, short.MaxValue + 1));

        await session.ResizeAsync(120, 40);
        await session.WriteAsync(ReadOnlyMemory<byte>.Empty);
        await ConPtyOutputBuffer.SendLineAsync(session, "echo STILL_^ALIVE_QA");
        Assert.True(await acc.WaitForAsync("STILL_ALIVE_QA", IoTimeout), $"Output:\n{acc.Snapshot()}");
    }

    [Fact]
    public async Task Lifecycle_BeforeStartAndDoubleStart_ThrowsInvalidOperationException()
    {
        var factory = new ConPtySessionFactory();
        await using IPtySession session = factory.Create(new PtyOptions("cmd.exe"));

        Assert.False(string.IsNullOrWhiteSpace(session.SessionId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.ResizeAsync(80, 24));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await session.WriteAsync(new byte[] { 0x0A }));

        await session.StartAsync(80, 24);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.StartAsync(80, 24));
    }

    [Fact]
    public async Task Lifecycle_DoubleDisposeIdempotent_AndPostDisposeCallsThrow()
    {
        var factory = new ConPtySessionFactory();
        IPtySession session1 = factory.Create(new PtyOptions("cmd.exe"));
        await using IPtySession session2 = factory.Create(new PtyOptions("cmd.exe"));
        Assert.NotEqual(session1.SessionId, session2.SessionId);

        await session1.StartAsync(80, 24);
        await session1.DisposeAsync();
        await session1.DisposeAsync();

        Assert.False(session1.IsRunning);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => session1.StartAsync(80, 24));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => session1.ResizeAsync(100, 30));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await session1.WriteAsync(new byte[] { 0x61 }));
    }

    [Fact]
    public async Task CmdSession_CustomWorkingDirectoryEnvAndNonZeroExitCode_Works()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"OmniXterm QA {Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var options = new PtyOptions(
                "cmd.exe",
                WorkingDirectory: tempDir,
                EnvironmentVariables: new Dictionary<string, string> { ["OMNI_QA_MARKER"] = "QA_ENV_77" },
                Term: "xterm-256color");

            var factory = new ConPtySessionFactory();
            await using IPtySession session = factory.Create(options);
            var acc = new ConPtyOutputBuffer(session);
            var exitedTcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            session.Exited += code => exitedTcs.TrySetResult(code);

            await session.StartAsync(120, 30);
            await ConPtyOutputBuffer.SendLineAsync(session, "echo DIR=%CD% ENV=%OMNI_QA_MARKER% TERM=%TERM%");

            Assert.True(await acc.WaitForAsync("ENV=QA_ENV_77", IoTimeout), $"Output:\n{acc.Snapshot()}");
            Assert.Contains("TERM=xterm-256color", acc.Snapshot(), StringComparison.Ordinal);
            Assert.Contains(Path.GetFileName(tempDir), acc.Snapshot(), StringComparison.OrdinalIgnoreCase);

            await ConPtyOutputBuffer.SendLineAsync(session, "exit 42");
            int exitCode = await exitedTcs.Task.WaitAsync(IoTimeout);
            Assert.Equal(42, exitCode);
            Assert.Equal(42, session.ExitCode);
            Assert.False(session.IsRunning);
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
    public async Task PowerShellSession_ResizeAndCtrlCInterruptsSleep_WorksCleanly()
    {
        var factory = new ConPtySessionFactory();
        await using IPtySession session = factory.Create(new PtyOptions("powershell.exe", "-NoLogo -NoProfile"));
        var acc = new ConPtyOutputBuffer(session);
        var exitedTcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Exited += code => exitedTcs.TrySetResult(code);

        await session.StartAsync(100, 30);
        await ConPtyOutputBuffer.SendLineAsync(session, "Write-Output ('PS_' + 'READY_QA')");
        Assert.True(await acc.WaitForAsync("PS_READY_QA", TimeSpan.FromSeconds(15)), $"Output:\n{acc.Snapshot()}");

        await session.ResizeAsync(120, 40);
        await ConPtyOutputBuffer.SendLineAsync(session, "Write-Output ('PS_' + 'SLEEPING_QA'); Start-Sleep -Seconds 30");
        Assert.True(await acc.WaitForAsync("PS_SLEEPING_QA", TimeSpan.FromSeconds(10)), $"Output:\n{acc.Snapshot()}");

        await Task.Delay(300);
        await session.WriteAsync(new byte[] { 0x03 });
        await Task.Delay(300);

        await ConPtyOutputBuffer.SendLineAsync(session, "Write-Output ('PS_' + 'INTERRUPTED_QA')");
        Assert.True(await acc.WaitForAsync("PS_INTERRUPTED_QA", TimeSpan.FromSeconds(10)), $"Ctrl+C failed:\n{acc.Snapshot()}");

        await ConPtyOutputBuffer.SendLineAsync(session, "exit 0");
        int exitCode = await exitedTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, exitCode);
    }

    [Fact]
    public async Task TerminateAsync_KillsProcessTreeFiresExitedAndIsIdempotent()
    {
        var factory = new ConPtySessionFactory();
        await using IPtySession session = factory.Create(new PtyOptions("cmd.exe", KillProcessTreeOnClose: true));
        var acc = new ConPtyOutputBuffer(session);
        var exitedTcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Exited += code => exitedTcs.TrySetResult(code);

        await session.StartAsync(100, 30);
        await ConPtyOutputBuffer.SendLineAsync(
            session,
            "powershell -NoLogo -NoProfile -Command \"Write-Output ('TERM_PID=' + $PID); Start-Sleep -Seconds 60\"");

        Assert.True(await acc.WaitForRegexAsync(@"TERM_PID=\d+", TimeSpan.FromSeconds(15)), $"Output:\n{acc.Snapshot()}");
        int grandchildPid = int.Parse(
            Regex.Match(acc.Snapshot(), @"TERM_PID=(\d+)").Groups[1].Value,
            CultureInfo.InvariantCulture);

        await session.TerminateAsync();
        await session.TerminateAsync();

        _ = await exitedTcs.Task.WaitAsync(IoTimeout);
        Assert.False(session.IsRunning);
        Assert.NotNull(session.ExitCode);
        Assert.True(await WaitForProcessExitAsync(grandchildPid, TimeSpan.FromSeconds(5)), $"PID {grandchildPid} survived.");
    }

    [Fact]
    public async Task ShortLivedCommand_ExitsCleanlyAndDeliversOutput()
    {
        var factory = new ConPtySessionFactory();
        await using IPtySession session = factory.Create(new PtyOptions("cmd.exe", "/c echo QUICK_EXIT_QA"));
        var acc = new ConPtyOutputBuffer(session);
        var exitedTcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Exited += code => exitedTcs.TrySetResult(code);

        await session.StartAsync(80, 24);
        int exitCode = await exitedTcs.Task.WaitAsync(IoTimeout);

        Assert.Equal(0, exitCode);
        Assert.Equal(0, session.ExitCode);
        Assert.True(await acc.WaitForAsync("QUICK_EXIT_QA", TimeSpan.FromSeconds(3)), $"Output:\n{acc.Snapshot()}");
    }

    [Fact]
    public async Task StartAsync_CreateProcessFailure_DoesNotLeakSecretArguments()
    {
        var factory = new ConPtySessionFactory();
        var options = new PtyOptions(
            @"C:\NonExistent\omnixterm_secret_check.exe",
            Arguments: "--password=SUPER_SECRET_VALUE_999 --token=DO_NOT_LEAK_TOKEN");
        await using IPtySession session = factory.Create(options);

        Win32Exception ex = await Assert.ThrowsAsync<Win32Exception>(() => session.StartAsync(80, 24));

        Assert.DoesNotContain("SUPER_SECRET_VALUE_999", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DO_NOT_LEAK_TOKEN", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("--password", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WriteAsync_CancelledAndTimedTokens_ThrowsOperationCanceledAndKeepsSessionUsable()
    {
        var factory = new ConPtySessionFactory();
        await using IPtySession session = factory.Create(new PtyOptions("cmd.exe"));
        var acc = new ConPtyOutputBuffer(session);

        await session.StartAsync(80, 24);

        using var cancelledCts = new CancellationTokenSource();
        cancelledCts.Cancel();
        byte[] blockedPayload = Encoding.UTF8.GetBytes("echo SHOULD_NOT_RUN_1\r\n");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await session.WriteAsync(blockedPayload, cancelledCts.Token));

        using var expiredTimedCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(10));
        await Task.Delay(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await session.WriteAsync(blockedPayload, expiredTimedCts.Token));

        using var healthyTimedCts = new CancellationTokenSource(IoTimeout);
        await session.WriteAsync(Encoding.UTF8.GetBytes("echo WRITE_CANCEL_^RECOVERED\r\n"), healthyTimedCts.Token);
        Assert.True(await acc.WaitForAsync("WRITE_CANCEL_RECOVERED", IoTimeout), $"Output:\n{acc.Snapshot()}");
    }

    private static async Task<bool> WaitForProcessExitAsync(int pid, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using Process proc = Process.GetProcessById(pid);
                if (proc.HasExited)
                {
                    return true;
                }
            }
            catch (ArgumentException)
            {
                return true;
            }

            await Task.Delay(50);
        }

        return false;
    }
}
