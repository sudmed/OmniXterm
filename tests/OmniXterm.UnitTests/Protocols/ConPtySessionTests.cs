using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Protocols.Local.ConPty;
using Xunit;

namespace OmniXterm.UnitTests.Protocols;

[Collection("ConPtyLive")]
public sealed class ConPtySessionTests
{
    private static readonly TimeSpan IoTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task CmdSession_EchoResizeCtrlCAndExit_WorksCleanly()
    {
        var factory = new ConPtySessionFactory();
        await using IPtySession session = factory.Create(new PtyOptions("cmd.exe"));
        var output = new OutputAccumulator(session);
        var exitedTcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Exited += code => exitedTcs.TrySetResult(code);

        await session.StartAsync(80, 24);
        Assert.True(session.IsRunning);
        Assert.NotNull(session.ProcessId);

        await SendLineAsync(session, "echo OMNIXTERM_OK");
        Assert.True(await output.WaitForAsync("OMNIXTERM_OK", IoTimeout), $"Missing echo output:\n{output.Snapshot()}");

        await session.ResizeAsync(120, 40);
        await SendLineAsync(session, "echo RESIZE_OK");
        Assert.True(await output.WaitForAsync("RESIZE_OK", IoTimeout), $"Missing post-resize output:\n{output.Snapshot()}");

        await SendLineAsync(session, "ping -n 30 127.0.0.1");
        Assert.True(await output.WaitForAsync("TTL=", IoTimeout), $"Ping did not start:\n{output.Snapshot()}");

        await session.WriteAsync(new byte[] { 0x03 });
        await Task.Delay(300);
        await SendLineAsync(session, "echo CTRL_C_^OK");
        Assert.True(await output.WaitForAsync("CTRL_C_OK", IoTimeout), $"Ctrl+C did not interrupt ping:\n{output.Snapshot()}");

        await SendLineAsync(session, "exit 0");
        int exitCode = await exitedTcs.Task.WaitAsync(IoTimeout);
        Assert.Equal(0, exitCode);
        Assert.False(session.IsRunning);
        Assert.Equal(0, session.ExitCode);
    }

    [Fact]
    public async Task PowerShellSession_EchoAndExit_WorksCleanly()
    {
        var factory = new ConPtySessionFactory();
        var options = new PtyOptions("powershell.exe", "-NoLogo -NoProfile");
        await using IPtySession session = factory.Create(options);
        var output = new OutputAccumulator(session);
        var exitedTcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Exited += code => exitedTcs.TrySetResult(code);

        await session.StartAsync(100, 30);
        await SendLineAsync(session, "Write-Output 'OMNIXTERM_PS_OK'");
        Assert.True(await output.WaitForAsync("OMNIXTERM_PS_OK", TimeSpan.FromSeconds(15)), $"Output:\n{output.Snapshot()}");

        await SendLineAsync(session, "exit 0");
        int exitCode = await exitedTcs.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(0, exitCode);
    }

    [Fact]
    public async Task KillProcessTreeOnClose_DisposingSessionKillsGrandchildProcess()
    {
        var factory = new ConPtySessionFactory();
        IPtySession session = factory.Create(new PtyOptions("cmd.exe", KillProcessTreeOnClose: true));
        var output = new OutputAccumulator(session);

        int grandchildPid;
        try
        {
            await session.StartAsync(100, 30);
            await SendLineAsync(
                session,
                "powershell -NoLogo -NoProfile -Command \"Write-Output ('GC_PID=' + $PID); Start-Sleep -Seconds 60\"");

            Assert.True(await output.WaitForRegexAsync(@"GC_PID=\d+", TimeSpan.FromSeconds(15)), $"Output:\n{output.Snapshot()}");
            Match match = Regex.Match(output.Snapshot(), @"GC_PID=(\d+)");
            Assert.True(match.Success);
            grandchildPid = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);

            using Process grandchild = Process.GetProcessById(grandchildPid);
            Assert.False(grandchild.HasExited);
        }
        finally
        {
            await session.DisposeAsync();
        }

        bool terminated = await WaitForProcessExitAsync(grandchildPid, TimeSpan.FromSeconds(5));
        Assert.True(terminated, $"Grandchild process {grandchildPid} survived after Job Object close.");
    }

    [Fact]
    public async Task TwentyConPtyCycles_ZeroLeakedWin32Handles()
    {
        var factory = new ConPtySessionFactory();

        for (int w = 0; w < 5; w++)
        {
            await RunSingleCycleAsync(factory);
        }

        await Task.Delay(200);
        ForceFullGc();
        (int baselineHandles, int baselineThreads) = GetCurrentProcessCounts();

        for (int i = 0; i < 20; i++)
        {
            await RunSingleCycleAsync(factory);
        }

        await Task.Delay(200);
        ForceFullGc();
        (int finalHandles, int finalThreads) = GetCurrentProcessCounts();
        int delta = finalHandles - baselineHandles;

        // A leak of even 1 handle/cycle produces delta >= 20; allow small bounded noise from concurrent CLR/xUnit threads.
        Assert.True(
            delta < 10,
            $"Detected leaked Win32 handles across 20 ConPTY cycles: baseline={baselineHandles} (threads={baselineThreads}), final={finalHandles} (threads={finalThreads}), delta={delta}.");
    }

    [Fact]
    public async Task FailedLaunch_InvalidExecutable_ThrowsWithoutLeaking()
    {
        var factory = new ConPtySessionFactory();
        await using IPtySession session = factory.Create(new PtyOptions(@"C:\NonExistent\omnixterm_missing_shell.exe"));

        await Assert.ThrowsAsync<Win32Exception>(() => session.StartAsync(80, 24));
        Assert.False(session.IsRunning);
        Assert.Null(session.ProcessId);
    }

    private static async Task RunSingleCycleAsync(IPtySessionFactory factory)
    {
        await using IPtySession session = factory.Create(new PtyOptions("cmd.exe"));
        var output = new OutputAccumulator(session);

        await session.StartAsync(80, 24);
        await SendLineAsync(session, "echo CYCLE_OK");
        Assert.True(await output.WaitForAsync("CYCLE_OK", IoTimeout), $"Cycle missing echo:\n{output.Snapshot()}");

        await session.ResizeAsync(100, 30);
        await session.WriteAsync(new byte[] { 0x03 });
    }

    private static ValueTask SendLineAsync(IPtySession session, string command)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(command + "\r\n");
        return session.WriteAsync(bytes);
    }

    private static (int Handles, int Threads) GetCurrentProcessCounts()
    {
        using Process current = Process.GetCurrentProcess();
        current.Refresh();
        return (current.HandleCount, current.Threads.Count);
    }

    private static void ForceFullGc()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private static async Task<bool> WaitForProcessExitAsync(int pid, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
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

    private sealed class OutputAccumulator
    {
        private readonly object _lock = new();
        private readonly StringBuilder _buffer = new();

        public OutputAccumulator(IPtySession session)
        {
            session.DataReceived += OnData;
        }

        public string Snapshot()
        {
            lock (_lock)
            {
                return _buffer.ToString();
            }
        }

        public async Task<bool> WaitForAsync(string marker, TimeSpan timeout)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                if (Snapshot().Contains(marker, StringComparison.Ordinal))
                {
                    return true;
                }

                await Task.Delay(25);
            }

            return Snapshot().Contains(marker, StringComparison.Ordinal);
        }

        public async Task<bool> WaitForRegexAsync(string pattern, TimeSpan timeout)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                if (Regex.IsMatch(Snapshot(), pattern))
                {
                    return true;
                }

                await Task.Delay(25);
            }

            return Regex.IsMatch(Snapshot(), pattern);
        }

        private void OnData(ReadOnlyMemory<byte> data)
        {
            string text = Encoding.UTF8.GetString(data.Span);
            lock (_lock)
            {
                _buffer.Append(text);
            }
        }
    }
}
