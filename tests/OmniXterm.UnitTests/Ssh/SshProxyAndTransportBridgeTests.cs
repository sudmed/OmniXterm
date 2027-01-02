using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Core.Sessions.OpenSsh;
using OmniXterm.Protocols.Ssh.Transport;
using Renci.SshNet;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class SshProxyAndTransportBridgeTests
{
    [Fact]
    public async Task SshProxyConnector_Socks5_Uses_Remote_Domain_Atyp03_And_Auth_Without_Local_Dns()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int proxyPort = ((IPEndPoint)listener.LocalEndpoint).Port;

        byte capturedAtyp = 0;
        string capturedDomain = string.Empty;
        ushort capturedPort = 0;
        string capturedUser = string.Empty;
        string capturedPass = string.Empty;

        Task serverTask = Task.Run(async () =>
        {
            using TcpClient accepted = await listener.AcceptTcpClientAsync();
            await using NetworkStream stream = accepted.GetStream();

            byte[] greeting = await ReadExactAsync(stream, 4);
            Assert.Equal(0x05, greeting[0]);
            Assert.Contains((byte)0x02, greeting.Skip(2));
            await stream.WriteAsync(new byte[] { 0x05, 0x02 });

            byte[] authHdr = await ReadExactAsync(stream, 2);
            Assert.Equal(0x01, authHdr[0]);
            capturedUser = Encoding.UTF8.GetString(await ReadExactAsync(stream, authHdr[1]));
            int passLen = (await ReadExactAsync(stream, 1))[0];
            capturedPass = Encoding.UTF8.GetString(await ReadExactAsync(stream, passLen));
            await stream.WriteAsync(new byte[] { 0x01, 0x00 });

            byte[] reqHdr = await ReadExactAsync(stream, 4);
            capturedAtyp = reqHdr[3];
            int domainLen = (await ReadExactAsync(stream, 1))[0];
            capturedDomain = Encoding.UTF8.GetString(await ReadExactAsync(stream, domainLen));
            capturedPort = BinaryPrimitives.ReadUInt16BigEndian(await ReadExactAsync(stream, 2));

            await stream.WriteAsync(new byte[] { 0x05, 0x00, 0x00, 0x01, 127, 0, 0, 1, 0x00, 0x16 });
        });

        var proxy = new SshProxyOptions(
            SshProxyType.Socks5,
            "127.0.0.1",
            proxyPort,
            Username: "proxyuser",
            Password: "proxypass-test-only",
            RemoteDnsResolution: true);

        using Socket socket = await SshProxyConnector.ConnectThroughProxyAsync(
            proxy,
            "unresolvable-remote-target.invalid",
            2222,
            TimeSpan.FromSeconds(5),
            CancellationToken.None);

        await serverTask;
        Assert.True(socket.Connected);
        Assert.Equal((byte)0x03, capturedAtyp);
        Assert.Equal("unresolvable-remote-target.invalid", capturedDomain);
        Assert.Equal((ushort)2222, capturedPort);
        Assert.Equal("proxyuser", capturedUser);
        Assert.Equal("proxypass-test-only", capturedPass);
    }

    [Fact]
    public async Task SshProxyConnector_Socks4a_Sends_Remote_Domain_Without_Local_Dns()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int proxyPort = ((IPEndPoint)listener.LocalEndpoint).Port;

        byte[] capturedIp = [];
        string capturedDomain = string.Empty;

        Task serverTask = Task.Run(async () =>
        {
            using TcpClient accepted = await listener.AcceptTcpClientAsync();
            await using NetworkStream stream = accepted.GetStream();

            byte[] header = await ReadExactAsync(stream, 8);
            Assert.Equal(0x04, header[0]);
            Assert.Equal(0x01, header[1]);
            capturedIp = header[4..8];

            _ = await ReadNullTerminatedStringAsync(stream); // user
            capturedDomain = await ReadNullTerminatedStringAsync(stream);
            await stream.WriteAsync(new byte[] { 0x00, 0x5A, 0x00, 0x16, 127, 0, 0, 1 });
        });

        var proxy = new SshProxyOptions(SshProxyType.Socks4, "127.0.0.1", proxyPort, RemoteDnsResolution: true);
        using Socket socket = await SshProxyConnector.ConnectThroughProxyAsync(
            proxy,
            "socks4a-target.invalid",
            22,
            TimeSpan.FromSeconds(5),
            CancellationToken.None);

        await serverTask;
        Assert.Equal(new byte[] { 0, 0, 0, 1 }, capturedIp);
        Assert.Equal("socks4a-target.invalid", capturedDomain);
    }

    [Fact]
    public async Task SshProxyConnector_HttpConnect_Sends_Connect_And_BasicAuth()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int proxyPort = ((IPEndPoint)listener.LocalEndpoint).Port;

        string capturedRequest = string.Empty;
        Task serverTask = Task.Run(async () =>
        {
            using TcpClient accepted = await listener.AcceptTcpClientAsync();
            await using NetworkStream stream = accepted.GetStream();
            byte[] buf = new byte[1024];
            int read = await stream.ReadAsync(buf);
            capturedRequest = Encoding.ASCII.GetString(buf, 0, read);
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n"));
        });

        var proxy = new SshProxyOptions(SshProxyType.HttpConnect, "127.0.0.1", proxyPort, "u1", "p1");
        using Socket socket = await SshProxyConnector.ConnectThroughProxyAsync(
            proxy,
            "http-tunnel.invalid",
            443,
            TimeSpan.FromSeconds(5),
            CancellationToken.None);

        await serverTask;
        Assert.Contains("CONNECT http-tunnel.invalid:443 HTTP/1.1", capturedRequest, StringComparison.Ordinal);
        string expectedAuth = Convert.ToBase64String(Encoding.UTF8.GetBytes("u1:p1"));
        Assert.Contains($"Proxy-Authorization: Basic {expectedAuth}", capturedRequest, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SocketPairStreamBridge_Works_With_SshClient_Over_Ephemeral_Uds_Zero_Tcp_Ports()
    {
        var serverToClient = new Pipe();
        var clientToServer = new Pipe();

        await using var bridge = await SocketPairStreamBridge.CreateAsync(
            readStream: serverToClient.Reader.AsStream(),
            writeStream: clientToServer.Writer.AsStream(),
            disposeStreams: true);

        Assert.Equal(AddressFamily.Unix, bridge.ClientSocket.AddressFamily);

        var connInfo = new ConnectionInfo("virtual-jump-target", 22, "ops", new NoneAuthenticationMethod("ops"))
        {
            Timeout = TimeSpan.FromSeconds(3),
        };

        using SshClient sshClient = SshNetInteropBridge.CreateSshClientWithConnector(
            connInfo,
            _ => Task.FromResult(bridge.ClientSocket));

        Task connectTask = sshClient.ConnectAsync(CancellationToken.None);

        // Read the real SSH-2.0 client banner that SSH.NET writes over our UDS bridge.
        using var reader = new StreamReader(clientToServer.Reader.AsStream(), Encoding.ASCII);
        string? clientBanner = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.NotNull(clientBanner);
        Assert.StartsWith("SSH-2.0-", clientBanner, StringComparison.Ordinal);

        // Close pipe so ConnectAsync finishes cleanly without hanging.
        await serverToClient.Writer.CompleteAsync();
        await clientToServer.Reader.CompleteAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => connectTask.WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task ProxyCommandSession_Enforces_Sha256_Consent_And_Blocks_Shell_Injection()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ox-pc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var trustStore = new LocalTrustProxyCommandStore(Path.Combine(tempDir, "local-trust.json"));
            const string cmd = "ssh -W %h:%p bastion";

            // Unconsented with no callback -> hard block
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                ProxyCommandSession.StartAsync(cmd, "target.internal", 22, "ops", trustStore, null, CancellationToken.None));

            // Declined by callback -> hard block and not saved
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                ProxyCommandSession.StartAsync(cmd, "target.internal", 22, "ops", trustStore, _ => Task.FromResult(false), CancellationToken.None));
            Assert.False(await trustStore.IsTrustedAsync(cmd));

            // Approved by callback -> persisted by SHA-256, then injection characters in host rejected
            await trustStore.TrustAsync(cmd, "target.internal");
            Assert.True(await trustStore.IsTrustedAsync(cmd));
            await Assert.ThrowsAsync<ArgumentException>(() =>
                ProxyCommandSession.StartAsync(cmd, "evil;whoami", 22, "ops", trustStore, null, CancellationToken.None));

            Assert.Throws<ArgumentException>(() => ProxyCommandSession.ValidateTokenValue("-oProxyCommand=evil", "targetHost"));
            Assert.Throws<ArgumentException>(() => ProxyCommandSession.ValidateTokenValue("host with space", "targetHost"));
            Assert.Throws<ArgumentException>(() => ProxyCommandSession.ValidateTokenValue("user\"quote", "username"));

            System.Diagnostics.ProcessStartInfo psi = ProxyCommandSession.BuildStartInfo(
                "ssh -W %h:%p bastion",
                "app.internal",
                2222,
                "ops");
            Assert.Equal("ssh", psi.FileName);
            Assert.Equal(["-W", "app.internal:2222", "bastion"], psi.ArgumentList.ToArray());

            Assert.Throws<ArgumentException>(() => SshProxyHttpConnectHelper.ValidateHttpConnectTargetHost("evil.com\r\nX-Injected: 1"));
            Assert.Throws<ArgumentException>(() => SshProxyHttpConnectHelper.ValidateHttpConnectTargetHost("evil.com extra"));
            Assert.Equal(755, OmniXterm.Protocols.Ssh.Sftp.MultiplexedSftpClient.ConvertUnixMaskToDecimalOctal(0x1ED));
            Assert.Equal(644, OmniXterm.Protocols.Ssh.Sftp.MultiplexedSftpClient.ConvertUnixMaskToDecimalOctal(0x1A4));
            Assert.Equal(6755, OmniXterm.Protocols.Ssh.Sftp.MultiplexedSftpClient.ConvertUnixMaskToDecimalOctal(0xDED));

            // Verify SFTP stream copy preserves exact byte counts without extra bytes or truncation.
            byte[] sftpPayload = Encoding.UTF8.GetBytes($"OmniXterm multiplexed SFTP payload {Guid.NewGuid():N}");
            using var sftpSrc = new MemoryStream(sftpPayload);
            using var sftpDst = new MemoryStream();
            await OmniXterm.Protocols.Ssh.Sftp.MultiplexedSftpClient.CopyWithProgressAsync(
                sftpSrc, sftpDst, initialOffset: 0, progress: null, CancellationToken.None);
            Assert.Equal(sftpPayload.Length, sftpDst.Length);
            Assert.Equal(sftpPayload, sftpDst.ToArray());
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static async Task<byte[]> ReadExactAsync(Stream stream, int count)
    {
        byte[] buffer = new byte[count];
        int offset = 0;
        while (offset < count)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(offset, count - offset));
            if (n == 0)
            {
                throw new EndOfStreamException();
            }

            offset += n;
        }

        return buffer;
    }

    private static async Task<string> ReadNullTerminatedStringAsync(Stream stream)
    {
        var bytes = new List<byte>(32);
        byte[] single = new byte[1];
        while (true)
        {
            int n = await stream.ReadAsync(single);
            if (n == 0 || single[0] == 0)
            {
                break;
            }

            bytes.Add(single[0]);
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }
}
