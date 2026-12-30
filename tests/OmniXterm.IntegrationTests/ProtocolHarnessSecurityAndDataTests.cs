using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace OmniXterm.IntegrationTests;

[Trait("Category", "Docker")]
public sealed partial class ProtocolHarnessSecurityAndDataTests
{
    private const string HarnessHost = "127.0.0.1";
    private static readonly TimeSpan IoTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Vsftpd_PassivePort_AcceptsHostTcpConnection()
    {
        using CancellationTokenSource cts = new(IoTimeout);
        using TcpClient control = await ConnectAsync(2121, cts.Token);
        await using NetworkStream stream = control.GetStream();
        using StreamReader reader = new(stream, Encoding.ASCII, leaveOpen: true);
        using StreamWriter writer = new(stream, Encoding.ASCII, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };

        Assert.StartsWith("220 ", await ReadRequiredLineAsync(reader, cts.Token), StringComparison.Ordinal);

        await writer.WriteLineAsync("USER testuser");
        Assert.StartsWith("331 ", await ReadRequiredLineAsync(reader, cts.Token), StringComparison.Ordinal);

        await writer.WriteLineAsync("PASS TEST_ONLY_pass123");
        Assert.StartsWith("230 ", await ReadRequiredLineAsync(reader, cts.Token), StringComparison.Ordinal);

        await writer.WriteLineAsync("PASV");
        string pasvReply = await ReadRequiredLineAsync(reader, cts.Token);
        Assert.StartsWith("227 ", pasvReply, StringComparison.Ordinal);

        int passivePort = ParsePassivePort(pasvReply);
        Assert.InRange(passivePort, 21100, 21110);

        using TcpClient dataClient = await ConnectAsync(passivePort, cts.Token);
        Assert.True(dataClient.Connected, $"Expected passive data port {passivePort} to accept TCP connection.");

        await writer.WriteLineAsync("QUIT");
        Assert.StartsWith("221 ", await ReadRequiredLineAsync(reader, cts.Token), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Vsftpd_RejectsInvalidCredentials()
    {
        using CancellationTokenSource cts = new(IoTimeout);
        using TcpClient client = await ConnectAsync(2121, cts.Token);
        await using NetworkStream stream = client.GetStream();
        using StreamReader reader = new(stream, Encoding.ASCII, leaveOpen: true);
        using StreamWriter writer = new(stream, Encoding.ASCII, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };

        Assert.StartsWith("220 ", await ReadRequiredLineAsync(reader, cts.Token), StringComparison.Ordinal);

        await writer.WriteLineAsync("USER testuser");
        Assert.StartsWith("331 ", await ReadRequiredLineAsync(reader, cts.Token), StringComparison.Ordinal);

        await writer.WriteLineAsync("PASS INVALID_WRONG_SECRET");
        string passReply = await ReadRequiredLineAsync(reader, cts.Token);
        Assert.StartsWith("530 ", passReply, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TigerVnc_VncAuthSelection_Returns16ByteChallenge()
    {
        using CancellationTokenSource cts = new(IoTimeout);
        using TcpClient client = await ConnectAsync(5901, cts.Token);
        await using NetworkStream stream = client.GetStream();

        byte[] versionBytes = new byte[12];
        await ReadExactAsync(stream, versionBytes, cts.Token);
        Assert.Equal("RFB 003.008\n", Encoding.ASCII.GetString(versionBytes));

        await stream.WriteAsync(versionBytes, cts.Token);
        await stream.FlushAsync(cts.Token);

        byte[] countBuffer = new byte[1];
        await ReadExactAsync(stream, countBuffer, cts.Token);
        Assert.True(countBuffer[0] > 0);

        byte[] securityTypes = new byte[countBuffer[0]];
        await ReadExactAsync(stream, securityTypes, cts.Token);
        Assert.Contains((byte)2, securityTypes);

        await stream.WriteAsync(new byte[] { 2 }, cts.Token);
        await stream.FlushAsync(cts.Token);

        byte[] challenge = new byte[16];
        await ReadExactAsync(stream, challenge, cts.Token);
        Assert.Contains(challenge, b => b != 0);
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
