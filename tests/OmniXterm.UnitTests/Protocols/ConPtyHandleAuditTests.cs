using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Protocols.Local.ConPty;
using Xunit;
using Xunit.Abstractions;

namespace OmniXterm.UnitTests.Protocols;

[Collection("ConPtyLive")]
public sealed class ConPtyHandleAuditTests(ITestOutputHelper output)
{
    private static readonly TimeSpan IoTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task HandleLeakAudit_TwelveConPtyCycles_ReportsZeroHandleGrowth()
    {
        var factory = new ConPtySessionFactory();
        for (int w = 0; w < 5; w++)
        {
            await RunCycleAsync(factory);
        }

        await Task.Delay(250);
        ForceFullGc();
        (int baselineHandles, int baselineThreads) = SnapshotProcessCounts();

        const int cycles = 12;
        for (int i = 0; i < cycles; i++)
        {
            await RunCycleAsync(factory);
        }

        await Task.Delay(250);
        ForceFullGc();
        (int finalHandles, int finalThreads) = SnapshotProcessCounts();
        int delta = finalHandles - baselineHandles;

        output.WriteLine(
            $"[HandleAudit] {cycles} ConPTY cycles: baseline={baselineHandles} (threads={baselineThreads}), final={finalHandles} (threads={finalThreads}), delta={delta}");

        Assert.True(
            delta <= 6,
            $"Win32 handle leak detected across {cycles} cycles: baseline={baselineHandles}, final={finalHandles}, delta={delta}");
    }

    [Fact]
    public async Task FailedLaunch_InvalidExecutableAndWorkingDir_NoHandleLeak()
    {
        var factory = new ConPtySessionFactory();
        for (int w = 0; w < 2; w++)
        {
            await using IPtySession warm = factory.Create(new PtyOptions(@"C:\NonExistent\qa_missing.exe"));
            await Assert.ThrowsAsync<Win32Exception>(() => warm.StartAsync(80, 24));
        }

        await Task.Delay(200);
        ForceFullGc();
        (int baselineHandles, _) = SnapshotProcessCounts();

        for (int i = 0; i < 12; i++)
        {
            await using IPtySession badExe = factory.Create(new PtyOptions(@"C:\NonExistent\qa_missing.exe"));
            await Assert.ThrowsAsync<Win32Exception>(() => badExe.StartAsync(80, 24));
            Assert.False(badExe.IsRunning);
        }

        await using IPtySession badDir = factory.Create(new PtyOptions("cmd.exe", WorkingDirectory: @"C:\NonExistent\NoSuchDir_QA"));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => badDir.StartAsync(80, 24));

        await Task.Delay(200);
        ForceFullGc();
        (int finalHandles, _) = SnapshotProcessCounts();
        int delta = finalHandles - baselineHandles;

        output.WriteLine($"[HandleAudit] 13 failed launches: baseline={baselineHandles}, final={finalHandles}, delta={delta}");
        Assert.True(delta <= 6, $"Failed launch leaked handles: baseline={baselineHandles}, final={finalHandles}, delta={delta}");
    }

    private static async Task RunCycleAsync(IPtySessionFactory factory)
    {
        await using IPtySession session = factory.Create(new PtyOptions("cmd.exe"));
        var acc = new ConPtyOutputBuffer(session);
        await session.StartAsync(80, 24);
        await ConPtyOutputBuffer.SendLineAsync(session, "echo QA_^CYCLE_OK");
        Assert.True(await acc.WaitForAsync("QA_CYCLE_OK", IoTimeout), $"Output:\n{acc.Snapshot()}");
        await session.ResizeAsync(120, 40);
        await session.WriteAsync(new byte[] { 0x03 });
    }

    private static (int Handles, int Threads) SnapshotProcessCounts()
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
}

internal sealed class ConPtyOutputBuffer
{
    private readonly object _gate = new();
    private readonly StringBuilder _sb = new();

    public ConPtyOutputBuffer(IPtySession session)
    {
        session.DataReceived += data =>
        {
            string chunk = Encoding.UTF8.GetString(data.Span);
            lock (_gate)
            {
                _sb.Append(chunk);
            }
        };
    }

    public static ValueTask SendLineAsync(IPtySession session, string text) =>
        session.WriteAsync(Encoding.UTF8.GetBytes(text + "\r\n"));

    public string Snapshot()
    {
        lock (_gate)
        {
            return _sb.ToString();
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
}
