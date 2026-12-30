using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace OmniXterm.IntegrationTests;

[Trait("Category", "Docker")]
public sealed partial class ProtocolHarnessTests
{
    private const string HarnessHost = "127.0.0.1";
    private static readonly TimeSpan IoTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task OpenSshTarget_AcceptsSsh2Handshake()
    {
        string banner = await ReadSshBannerAsync(2222);
        Assert.StartsWith("SSH-2.0-OpenSSH_", banner, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OpenSshBastion_AcceptsSsh2Handshake()
    {
        string banner = await ReadSshBannerAsync(2223);
        Assert.StartsWith("SSH-2.0-OpenSSH_", banner, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Vsftpd_AcceptsFtpLoginAndPassiveMode()
    {
        using CancellationTokenSource cts = new(IoTimeout);
        using TcpClient client = await ConnectAsync(2121, cts.Token);
        await using NetworkStream stream = client.GetStream();
        using StreamReader reader = new(stream, Encoding.ASCII, leaveOpen: true);
        using StreamWriter writer = new(stream, Encoding.ASCII, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };

        string greeting = await ReadRequiredLineAsync(reader, cts.Token);
        Assert.StartsWith("220 ", greeting, StringComparison.Ordinal);

        await writer.WriteLineAsync("USER testuser");
        string userReply = await ReadRequiredLineAsync(reader, cts.Token);
        Assert.StartsWith("331 ", userReply, StringComparison.Ordinal);

        await writer.WriteLineAsync("PASS TEST_ONLY_pass123");
        string passReply = await ReadRequiredLineAsync(reader, cts.Token);
        Assert.StartsWith("230 ", passReply, StringComparison.Ordinal);

        await writer.WriteLineAsync("PASV");
        string pasvReply = await ReadRequiredLineAsync(reader, cts.Token);
        Assert.StartsWith("227 ", pasvReply, StringComparison.Ordinal);

        int passivePort = ParsePassivePort(pasvReply);
        Assert.InRange(passivePort, 21100, 21110);

        await writer.WriteLineAsync("QUIT");
        string quitReply = await ReadRequiredLineAsync(reader, cts.Token);
        Assert.StartsWith("221 ", quitReply, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Vsftpd_AcceptsExplicitFtpsUpgrade()
    {
        using CancellationTokenSource cts = new(IoTimeout);
        using TcpClient client = await ConnectAsync(2121, cts.Token);
        await using NetworkStream stream = client.GetStream();
        using StreamReader reader = new(stream, Encoding.ASCII, leaveOpen: true);
        using StreamWriter writer = new(stream, Encoding.ASCII, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };

        string greeting = await ReadRequiredLineAsync(reader, cts.Token);
        Assert.StartsWith("220 ", greeting, StringComparison.Ordinal);

        await writer.WriteLineAsync("AUTH TLS");
        string authReply = await ReadRequiredLineAsync(reader, cts.Token);
        Assert.StartsWith("234 ", authReply, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Telnetd_NegotiatesIacProtocol()
    {
        using CancellationTokenSource cts = new(IoTimeout);
        using TcpClient client = await ConnectAsync(2323, cts.Token);
        await using NetworkStream stream = client.GetStream();

        byte[] buffer = new byte[256];
        int bytesRead = await stream.ReadAsync(buffer, cts.Token);

        Assert.True(bytesRead > 0, "Expected initial Telnet IAC negotiation bytes from telnetd.");
        Assert.Contains((byte)0xFF, buffer.AsSpan(0, bytesRead).ToArray());
    }

    [Fact]
    public async Task TigerVnc_OffersRfb38AndVncAuth()
    {
        using CancellationTokenSource cts = new(IoTimeout);
        using TcpClient client = await ConnectAsync(5901, cts.Token);
        await using NetworkStream stream = client.GetStream();

        byte[] versionBytes = new byte[12];
        await ReadExactAsync(stream, versionBytes, cts.Token);
        string serverVersion = Encoding.ASCII.GetString(versionBytes);
        Assert.Equal("RFB 003.008\n", serverVersion);

        await stream.WriteAsync(versionBytes, cts.Token);
        await stream.FlushAsync(cts.Token);

        byte[] countBuffer = new byte[1];
        await ReadExactAsync(stream, countBuffer, cts.Token);
        int securityTypeCount = countBuffer[0];
        Assert.True(securityTypeCount > 0, "TigerVNC must advertise at least one RFB security type.");

        byte[] securityTypes = new byte[securityTypeCount];
        await ReadExactAsync(stream, securityTypes, cts.Token);
        Assert.Contains((byte)2, securityTypes);
    }

    private static async Task<string> ReadSshBannerAsync(int port)
    {
        using CancellationTokenSource cts = new(IoTimeout);
        using TcpClient client = await ConnectAsync(port, cts.Token);
        await using NetworkStream stream = client.GetStream();
        using StreamReader reader = new(stream, Encoding.ASCII, leaveOpen: true);

        string banner = await ReadRequiredLineAsync(reader, cts.Token);
        byte[] clientBanner = Encoding.ASCII.GetBytes("SSH-2.0-OmniXterm_Test\r\n");
        await stream.WriteAsync(clientBanner, cts.Token);
        await stream.FlushAsync(cts.Token);
        return banner;
    }

    private static async Task<TcpClient> ConnectAsync(int port, CancellationToken cancellationToken)
    {
        TcpClient client = new();
        try
        {
            await client.ConnectAsync(HarnessHost, port, cancellationToken);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static async Task<string> ReadRequiredLineAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        string? line = await reader.ReadLineAsync(cancellationToken);
        Assert.NotNull(line);
        return line;
    }

    private static async Task ReadExactAsync(NetworkStream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), cancellationToken);
            Assert.True(read > 0, "Unexpected end of stream during protocol handshake.");
            offset += read;
        }
    }

    private static int ParsePassivePort(string pasvReply)
    {
        Match match = PasvTupleRegex().Match(pasvReply);
        Assert.True(match.Success, $"Unexpected PASV response format: '{pasvReply}'.");
        int high = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        int low = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        return (high * 256) + low;
    }

    [GeneratedRegex(@"\(\d+,\d+,\d+,\d+,(\d+),(\d+)\)", RegexOptions.CultureInvariant)]
    private static partial Regex PasvTupleRegex();
}
