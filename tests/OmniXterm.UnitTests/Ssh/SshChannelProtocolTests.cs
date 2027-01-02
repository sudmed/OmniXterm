using OmniXterm.Protocols.Ssh.Transport;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Connection;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class SshChannelProtocolTests
{
    [Fact]
    public void ChannelOpenAndRequestInfos_RoundTripWireBytes()
    {
        var info = new DirectTcpipChannelOpenInfo("internal.host", 8080, "10.0.0.5", 54321);
        byte[] bytes = info.GetBytes();
        var decoded = new DirectTcpipChannelOpenInfo("placeholder", 1);
        decoded.Load(bytes);

        Assert.Equal("direct-tcpip", decoded.ChannelType);
        Assert.Equal("internal.host", decoded.HostToConnect);
        Assert.Equal(8080u, decoded.PortToConnect);
        Assert.Equal("10.0.0.5", decoded.OriginatorAddress);
        Assert.Equal(54321u, decoded.OriginatorPort);

        Assert.Equal("session", new SessionChannelOpenInfoPayload().ChannelType);
        Assert.Equal("auth-agent-req@openssh.com", new AuthAgentForwardRequestInfo().RequestName);
        Assert.NotEmpty(new X11ForwardRequestInfo(true, "MIT-MAGIC-COOKIE-1", "deadbeef", 2).GetBytes());
        Assert.NotEmpty(new PtyChannelRequestInfo("xterm-256color", 120, 40, 800, 600).GetBytes());
        Assert.Equal("shell", new ShellChannelRequestInfo().RequestName);
        Assert.NotEmpty(new ExecChannelRequestInfo("uname -a").GetBytes());
        Assert.NotEmpty(new WindowChangeChannelRequestInfo(100, 30, 640, 480).GetBytes());
    }

    [Fact]
    public async Task DirectTcpipChannelStream_OpenReadWriteWindowAdjustEofAndClose_WorkEndToEnd()
    {
        var session = new FakeSshChannelSession();
        uint localChannel = 0;
        session.OnMessageSent = msg =>
        {
            if (msg is ChannelOpenMessage open)
            {
                localChannel = open.LocalChannelNumber;
                session.EmitOpenConfirmation(new ChannelOpenConfirmationMessage(localChannel, 1024, 1024, 99));
            }
        };

        await using DirectTcpipChannelStream stream = await DirectTcpipChannelStream.OpenAsync(
            session, "db.local", 5432, CancellationToken.None);
        AssertUnsupportedSeekOperations(stream);
        stream.Flush();
        await stream.FlushAsync();

        await VerifyWindowedWriteAndLargeReadAsync(stream, session, localChannel, 600 * 1024, 0xAB);

        session.EmitChannelEof(new ChannelEofMessage(localChannel));
        Assert.Equal(0, await stream.ReadAsync(new byte[8]));

        session.EmitChannelClose(new ChannelCloseMessage(localChannel));
        await Assert.ThrowsAsync<IOException>(async () => await stream.WriteAsync(new byte[] { 1 }));

        await stream.DisposeAsync();
        Assert.Contains(session.SentMessages, m => m is ChannelCloseMessage);
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await stream.WriteAsync(new byte[] { 1 }));
    }

    [Fact]
    public async Task DirectTcpipChannelStream_OpenFailureDisconnectAndError_PropagateCleanly()
    {
        var sessionFail = new FakeSshChannelSession();
        sessionFail.OnMessageSent = msg =>
        {
            if (msg is ChannelOpenMessage open)
            {
                sessionFail.EmitOpenFailure(new ChannelOpenFailureMessage(open.LocalChannelNumber, "denied", 1));
            }
        };
        await Assert.ThrowsAsync<SshException>(() =>
            DirectTcpipChannelStream.OpenAsync(sessionFail, "blocked.local", 80, CancellationToken.None));

        var sessionDisc = new FakeSshChannelSession();
        sessionDisc.OnMessageSent = msg =>
        {
            if (msg is ChannelOpenMessage)
            {
                sessionDisc.EmitDisconnected();
            }
        };
        await Assert.ThrowsAsync<IOException>(() =>
            DirectTcpipChannelStream.OpenAsync(sessionDisc, "disc.local", 80, CancellationToken.None));

        var sessionErr = new FakeSshChannelSession();
        sessionErr.OnMessageSent = msg =>
        {
            if (msg is ChannelOpenMessage)
            {
                sessionErr.EmitError(new InvalidOperationException("socket reset"));
            }
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DirectTcpipChannelStream.OpenAsync(sessionErr, "err.local", 80, CancellationToken.None));
    }

    [Fact]
    public async Task InboundSshChannelStream_AcceptReadWriteWindowAdjustAndClose_WorkEndToEnd()
    {
        var session = new FakeSshChannelSession();
        var openMsg = new ChannelOpenMessage(42, 1024, 1024, new SessionChannelOpenInfoPayload());
        await using InboundSshChannelStream stream = InboundSshChannelStream.Accept(session, openMsg);

        ChannelOpenConfirmationMessage confirm = Assert.Single(session.SentMessages.OfType<ChannelOpenConfirmationMessage>());
        uint localChannel = confirm.RemoteChannelNumber;
        AssertUnsupportedSeekOperations(stream);
        stream.Flush();
        await stream.FlushAsync();

        await VerifyWindowedWriteAndLargeReadAsync(stream, session, localChannel, 300 * 1024, 0x77);

        session.EmitChannelEof(new ChannelEofMessage(localChannel));
        Assert.Equal(0, await stream.ReadAsync(new byte[4]));

        session.EmitChannelClose(new ChannelCloseMessage(localChannel));
        await Assert.ThrowsAsync<IOException>(async () => await stream.WriteAsync(new byte[] { 9 }));

        session.EmitDisconnected();
        await stream.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await stream.WriteAsync(new byte[] { 9 }));
    }

    [Fact]
    public void InboundSshChannelStream_Accept_WhenConfirmationSendThrows_DisposesAndUnsubscribesEvents()
    {
        var session = new FakeSshChannelSession
        {
            OnMessageSent = msg =>
            {
                if (msg is ChannelOpenConfirmationMessage)
                {
                    throw new IOException("Simulated send failure on open confirmation.");
                }
            },
        };

        var openMsg = new ChannelOpenMessage(42, 1024, 1024, new SessionChannelOpenInfoPayload());
        Assert.Throws<IOException>(() => InboundSshChannelStream.Accept(session, openMsg));
        Assert.False(session.HasActiveEventSubscribers);
    }

    private static void AssertUnsupportedSeekOperations(Stream stream)
    {
        Assert.True(stream.CanRead && stream.CanWrite && !stream.CanSeek);
        Assert.Throws<NotSupportedException>(() => stream.Length);
        Assert.Throws<NotSupportedException>(() => stream.Position);
        Assert.Throws<NotSupportedException>(() => stream.Position = 1);
        Assert.Throws<NotSupportedException>(() => stream.Seek(0, SeekOrigin.Begin));
        Assert.Throws<NotSupportedException>(() => stream.SetLength(1));
    }

    private static async Task VerifyWindowedWriteAndLargeReadAsync(
        Stream stream,
        FakeSshChannelSession session,
        uint localChannel,
        int inboundSize,
        byte marker)
    {
        Task writeTask = stream.WriteAsync(Enumerable.Repeat((byte)0x5A, 1500).ToArray()).AsTask();
        await Task.Delay(30);
        session.EmitWindowAdjust(new ChannelWindowAdjustMessage(localChannel, 4096));
        await writeTask.WaitAsync(TimeSpan.FromSeconds(5));
        stream.Write(Array.Empty<byte>(), 0, 0);

        byte[] inbound = new byte[inboundSize];
        inbound[0] = marker;
        session.EmitChannelData(new ChannelDataMessage(localChannel, inbound));

        byte[] buf = new byte[inboundSize];
        int totalRead = stream.Read(buf, 0, 16);
        Assert.Equal(16, totalRead);
        Assert.Equal(marker, buf[0]);
        while (totalRead < inboundSize)
        {
            int n = await stream.ReadAsync(buf.AsMemory(totalRead));
            if (n == 0)
            {
                break;
            }

            totalRead += n;
        }

        Assert.Equal(inboundSize, totalRead);
        Assert.Contains(session.SentMessages, m => m is ChannelWindowAdjustMessage);
    }
}
