using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Transport;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Connection;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class SshShellAndExecChannelTests
{
    [Fact]
    public async Task MultiplexedShellChannel_OpenX11AgentPtyShellDataResizeExitAndReject_WorkEndToEnd()
    {
        var session = new FakeSshChannelSession();
        uint localChannel = 0;
        session.OnMessageSent = msg =>
        {
            switch (msg)
            {
                case ChannelOpenMessage open:
                    localChannel = open.LocalChannelNumber;
                    session.EmitOpenConfirmation(new ChannelOpenConfirmationMessage(localChannel, 1024, 1024, 77));
                    break;
                case ChannelRequestMessage req when req.RequestName is "x11-req" or "auth-agent-req@openssh.com" or "pty-req" or "shell":
                    session.EmitChannelSuccess(new ChannelSuccessMessage(localChannel));
                    break;
            }
        };

        await using MultiplexedShellChannel shell = await MultiplexedShellChannel.OpenAsync(
            session, 100, 30, forwardX11: true, forwardAgent: true, CancellationToken.None);
        Assert.True(shell.IsOpen);
        Assert.Null(shell.ExitCode);

        var received = new List<byte>();
        int? closedCode = null;
        shell.DataReceived += chunk => received.AddRange(chunk.ToArray());
        shell.Closed += code => closedCode = code;

        session.EmitChannelData(new ChannelDataMessage(localChannel, new byte[520 * 1024]));
        session.EmitChannelExtendedData(new ChannelExtendedDataMessage(localChannel, 1, Encoding.UTF8.GetBytes("err")));
        Assert.True(received.Count > 520 * 1024);
        Assert.Contains(session.SentMessages, m => m is ChannelWindowAdjustMessage);

        Task writeTask = shell.WriteAsync(new byte[1500]).AsTask();
        await Task.Delay(30);
        session.EmitWindowAdjust(new ChannelWindowAdjustMessage(localChannel, 2048));
        await writeTask.WaitAsync(TimeSpan.FromSeconds(5));
        await shell.ResizeAsync(120, 40);
        Assert.Contains(session.SentMessages, m => m is ChannelRequestMessage r && r.RequestName == "window-change");

        session.EmitChannelRequest(CreateExitStatusRequest(localChannel, 42u));
        Assert.Equal(42, shell.ExitCode);

        session.EmitChannelEof(new ChannelEofMessage(localChannel));
        Assert.False(shell.IsOpen);
        Assert.Equal(42, closedCode);
    }

    [Fact]
    public async Task MultiplexedShellChannel_RejectsPtyOrShellOrOpenFailure()
    {
        var sessionFailOpen = CreateRejectingSession(failOn: "open");
        await Assert.ThrowsAsync<SshException>(() =>
            MultiplexedShellChannel.OpenAsync(sessionFailOpen, 80, 24, false, false, CancellationToken.None));

        var sessionFailPty = CreateRejectingSession(failOn: "pty-req");
        await Assert.ThrowsAsync<SshException>(() =>
            MultiplexedShellChannel.OpenAsync(sessionFailPty, 80, 24, false, false, CancellationToken.None));

        var sessionFailShell = CreateRejectingSession(failOn: "shell");
        await Assert.ThrowsAsync<SshException>(() =>
            MultiplexedShellChannel.OpenAsync(sessionFailShell, 80, 24, false, false, CancellationToken.None));
    }

    [Fact]
    public async Task BoundedSshExecChannel_HappyPathAndMultibyteTruncation_WorkCleanly()
    {
        var s1 = CreateExecSession((session, ch) =>
        {
            session.EmitChannelSuccess(new ChannelSuccessMessage(ch));
            session.EmitChannelData(new ChannelDataMessage(ch, Encoding.UTF8.GetBytes(new string('a', 40_000))));
            session.EmitChannelExtendedData(new ChannelExtendedDataMessage(ch, 1, Encoding.UTF8.GetBytes("warn")));
            session.EmitChannelRequest(CreateExitStatusRequest(ch, 7u));
            session.EmitChannelEof(new ChannelEofMessage(ch));
            session.EmitChannelClose(new ChannelCloseMessage(ch));
        });

        SshExecResult res1 = await BoundedSshExecChannel.ExecuteAsync(s1, "test-cmd", TimeSpan.FromSeconds(5), 65_536, CancellationToken.None);
        Assert.Equal(7, res1.ExitCode);
        Assert.False(res1.Truncated);
        Assert.Equal(40_000, res1.StandardOutput.Length);
        Assert.Equal("warn", res1.StandardError);
        Assert.Contains(s1.SentMessages, m => m is ChannelWindowAdjustMessage);

        var s2 = CreateExecSession((session, ch) =>
        {
            session.EmitChannelSuccess(new ChannelSuccessMessage(ch));
            session.EmitChannelData(new ChannelDataMessage(ch, Encoding.UTF8.GetBytes("AAA€BBB")));
        });

        SshExecResult res2 = await BoundedSshExecChannel.ExecuteAsync(s2, "flood", TimeSpan.FromSeconds(5), 5, CancellationToken.None);
        Assert.True(res2.Truncated);
        Assert.Equal("AAA", res2.StandardOutput);
    }

    [Fact]
    public async Task BoundedSshExecChannel_TimeoutRejectionAndDisconnect_ThrowExpectedExceptions()
    {
        var sTimeout = CreateExecSession((session, ch) => session.EmitChannelSuccess(new ChannelSuccessMessage(ch)));
        await Assert.ThrowsAsync<TimeoutException>(() =>
            BoundedSshExecChannel.ExecuteAsync(sTimeout, "sleep 10", TimeSpan.FromMilliseconds(80), 1024, CancellationToken.None));

        var sRejected = CreateExecSession((session, ch) => session.EmitChannelFailure(new ChannelFailureMessage(ch)));
        await Assert.ThrowsAsync<SshException>(() =>
            BoundedSshExecChannel.ExecuteAsync(sRejected, "rejected", TimeSpan.FromSeconds(5), 1024, CancellationToken.None));

        var sDenied = new FakeSshChannelSession();
        sDenied.OnMessageSent = msg =>
        {
            if (msg is ChannelOpenMessage open)
            {
                sDenied.EmitOpenFailure(new ChannelOpenFailureMessage(open.LocalChannelNumber, "denied", 1));
            }
        };
        await Assert.ThrowsAsync<SshException>(() =>
            BoundedSshExecChannel.ExecuteAsync(sDenied, "denied", TimeSpan.FromSeconds(5), 1024, CancellationToken.None));

        var sDisc = new FakeSshChannelSession();
        sDisc.OnMessageSent = msg =>
        {
            if (msg is ChannelOpenMessage)
            {
                sDisc.EmitDisconnected();
            }
        };
        await Assert.ThrowsAsync<IOException>(() =>
            BoundedSshExecChannel.ExecuteAsync(sDisc, "disc", TimeSpan.FromSeconds(5), 1024, CancellationToken.None));
    }

    private static FakeSshChannelSession CreateRejectingSession(string failOn)
    {
        var session = new FakeSshChannelSession();
        uint ch = 0;
        session.OnMessageSent = msg =>
        {
            if (msg is ChannelOpenMessage open)
            {
                ch = open.LocalChannelNumber;
                if (failOn == "open")
                {
                    session.EmitOpenFailure(new ChannelOpenFailureMessage(ch, "no channels", 4));
                }
                else
                {
                    session.EmitOpenConfirmation(new ChannelOpenConfirmationMessage(ch, 4096, 1024, 1));
                }
            }
            else if (msg is ChannelRequestMessage req)
            {
                if (req.RequestName == failOn)
                {
                    session.EmitChannelFailure(new ChannelFailureMessage(ch));
                }
                else
                {
                    session.EmitChannelSuccess(new ChannelSuccessMessage(ch));
                }
            }
        };

        return session;
    }

    private static FakeSshChannelSession CreateExecSession(Action<FakeSshChannelSession, uint> onExecRequest)
    {
        var session = new FakeSshChannelSession();
        uint ch = 0;
        session.OnMessageSent = msg =>
        {
            if (msg is ChannelOpenMessage open)
            {
                ch = open.LocalChannelNumber;
                session.EmitOpenConfirmation(new ChannelOpenConfirmationMessage(ch, 65536, 32768, 55));
            }
            else if (msg is ChannelRequestMessage req && req.RequestName == "exec")
            {
                onExecRequest(session, ch);
            }
        };

        return session;
    }

    private static ChannelRequestMessage CreateExitStatusRequest(uint localChannel, uint exitCode)
    {
        var req = new ChannelRequestMessage(localChannel, new ExitStatusTestRequestInfo(exitCode));
        byte[] raw = req.GetBytes();
        var decoded = new ChannelRequestMessage();
        decoded.Load(raw, 1, raw.Length - 1);
        return decoded;
    }

    private sealed class ExitStatusTestRequestInfo(uint exitCode) : RequestInfo
    {
        public override string RequestName => "exit-status";

        protected override void SaveData()
        {
            base.SaveData();
            Write(exitCode);
        }
    }
}
