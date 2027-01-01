using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Protocols;

namespace OmniXterm.Protocols.Ssh.Transport;

internal static class SshProxyConnector
{
    public static async Task<Socket> ConnectThroughProxyAsync(
        SshProxyOptions proxy,
        string targetHost,
        int targetPort,
        TimeSpan timeout,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(proxy);
        ArgumentException.ThrowIfNullOrWhiteSpace(proxy.Host);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetHost);

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linkedCts.CancelAfter(timeout > TimeSpan.Zero ? timeout : TimeSpan.FromSeconds(30));
        CancellationToken effectiveCt = linkedCts.Token;

        Socket socket = await ConnectTcpSocketAsync(proxy.Host, proxy.Port, effectiveCt).ConfigureAwait(false);
        try
        {
            switch (proxy.Type)
            {
                case SshProxyType.Socks5:
                    await HandshakeSocks5Async(socket, proxy, targetHost, targetPort, effectiveCt).ConfigureAwait(false);
                    break;
                case SshProxyType.Socks4:
                    await HandshakeSocks4Async(socket, proxy, targetHost, targetPort, effectiveCt).ConfigureAwait(false);
                    break;
                case SshProxyType.HttpConnect:
                    await SshProxyHttpConnectHelper.HandshakeHttpConnectAsync(socket, proxy, targetHost, targetPort, effectiveCt)
                        .ConfigureAwait(false);
                    break;
                default:
                    throw new NotSupportedException($"Unsupported SSH proxy type '{proxy.Type}'.");
            }

            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static async Task<Socket> ConnectTcpSocketAsync(string host, int port, CancellationToken ct)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true,
        };

        try
        {
            await socket.ConnectAsync(host, port, ct).ConfigureAwait(false);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static async Task HandshakeSocks5Async(
        Socket socket,
        SshProxyOptions proxy,
        string targetHost,
        int targetPort,
        CancellationToken ct)
    {
        bool hasCredentials = !string.IsNullOrEmpty(proxy.Username);
        byte[] greeting = hasCredentials ? [0x05, 0x02, 0x00, 0x02] : [0x05, 0x01, 0x00];
        await SshProxyHttpConnectHelper.SendAllAsync(socket, greeting, ct).ConfigureAwait(false);

        byte[] selection = await SshProxyHttpConnectHelper.ReadExactAsync(socket, 2, ct).ConfigureAwait(false);
        if (selection[0] != 0x05)
        {
            throw new IOException($"SOCKS5 proxy returned invalid version 0x{selection[0]:X2}.");
        }

        if (selection[1] == 0x02)
        {
            await AuthenticateSocks5UserPassAsync(socket, proxy, ct).ConfigureAwait(false);
        }
        else if (selection[1] != 0x00)
        {
            throw new IOException($"SOCKS5 proxy rejected authentication methods (code 0x{selection[1]:X2}).");
        }

        byte[] request = await BuildSocks5ConnectRequestAsync(targetHost, targetPort, proxy.RemoteDnsResolution, ct)
            .ConfigureAwait(false);
        await SshProxyHttpConnectHelper.SendAllAsync(socket, request, ct).ConfigureAwait(false);
        await ReadSocks5ReplyAsync(socket, ct).ConfigureAwait(false);
    }

    private static async Task AuthenticateSocks5UserPassAsync(
        Socket socket,
        SshProxyOptions proxy,
        CancellationToken ct)
    {
        byte[] userBytes = Encoding.UTF8.GetBytes(proxy.Username ?? string.Empty);
        byte[] passBytes = Encoding.UTF8.GetBytes(proxy.Password ?? string.Empty);
        if (userBytes.Length > 255 || passBytes.Length > 255)
        {
            throw new InvalidOperationException("SOCKS5 username and password must each be <= 255 UTF-8 bytes.");
        }

        byte[] payload = new byte[3 + userBytes.Length + passBytes.Length];
        payload[0] = 0x01;
        payload[1] = (byte)userBytes.Length;
        userBytes.CopyTo(payload, 2);
        payload[2 + userBytes.Length] = (byte)passBytes.Length;
        passBytes.CopyTo(payload, 3 + userBytes.Length);

        try
        {
            await SshProxyHttpConnectHelper.SendAllAsync(socket, payload, ct).ConfigureAwait(false);
            byte[] reply = await SshProxyHttpConnectHelper.ReadExactAsync(socket, 2, ct).ConfigureAwait(false);
            if (reply[1] != 0x00)
            {
                throw new UnauthorizedAccessException("SOCKS5 proxy authentication failed.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passBytes);
            CryptographicOperations.ZeroMemory(payload);
        }
    }

    private static async Task<byte[]> BuildSocks5ConnectRequestAsync(
        string targetHost,
        int targetPort,
        bool remoteDnsResolution,
        CancellationToken ct)
    {
        using var ms = new MemoryStream(64);
        ms.Write([0x05, 0x01, 0x00]);

        if (IPAddress.TryParse(targetHost, out IPAddress? ip))
        {
            WriteSocks5IpAddress(ms, ip);
        }
        else if (remoteDnsResolution)
        {
            byte[] domainBytes = Encoding.UTF8.GetBytes(targetHost);
            if (domainBytes.Length is 0 or > 255)
            {
                throw new InvalidOperationException($"SOCKS5 domain name '{targetHost}' exceeds 255 bytes.");
            }

            ms.WriteByte(0x03);
            ms.WriteByte((byte)domainBytes.Length);
            ms.Write(domainBytes);
        }
        else
        {
            IPAddress[] addresses = await Dns.GetHostAddressesAsync(targetHost, ct).ConfigureAwait(false);
            if (addresses.Length == 0)
            {
                throw new IOException($"Unable to resolve target host '{targetHost}'.");
            }

            WriteSocks5IpAddress(ms, addresses[0]);
        }

        Span<byte> portBytes = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(portBytes, (ushort)targetPort);
        ms.Write(portBytes);
        return ms.ToArray();
    }

    private static void WriteSocks5IpAddress(Stream ms, IPAddress ip)
    {
        byte[] addrBytes = ip.GetAddressBytes();
        ms.WriteByte(addrBytes.Length == 4 ? (byte)0x01 : (byte)0x04);
        ms.Write(addrBytes);
    }

    private static async Task ReadSocks5ReplyAsync(Socket socket, CancellationToken ct)
    {
        byte[] header = await SshProxyHttpConnectHelper.ReadExactAsync(socket, 4, ct).ConfigureAwait(false);
        if (header[0] != 0x05)
        {
            throw new IOException($"SOCKS5 proxy reply had invalid version 0x{header[0]:X2}.");
        }

        if (header[1] != 0x00)
        {
            throw new IOException($"SOCKS5 proxy CONNECT failed with reply code 0x{header[1]:X2}.");
        }

        int addressBytes = header[3] switch
        {
            0x01 => 4,
            0x04 => 16,
            0x03 => (await SshProxyHttpConnectHelper.ReadExactAsync(socket, 1, ct).ConfigureAwait(false))[0],
            _ => throw new IOException($"SOCKS5 proxy returned unsupported address type 0x{header[3]:X2}."),
        };

        _ = await SshProxyHttpConnectHelper.ReadExactAsync(socket, addressBytes + 2, ct).ConfigureAwait(false);
    }

    private static async Task HandshakeSocks4Async(
        Socket socket,
        SshProxyOptions proxy,
        string targetHost,
        int targetPort,
        CancellationToken ct)
    {
        (byte[] ipv4Bytes, bool useSocks4a) = await ResolveSocks4AddressAsync(targetHost, proxy.RemoteDnsResolution, ct)
            .ConfigureAwait(false);
        byte[] payload = BuildSocks4ConnectRequest(ipv4Bytes, useSocks4a, targetHost, targetPort, proxy.Username);
        await SshProxyHttpConnectHelper.SendAllAsync(socket, payload, ct).ConfigureAwait(false);

        byte[] reply = await SshProxyHttpConnectHelper.ReadExactAsync(socket, 8, ct).ConfigureAwait(false);
        if (reply[1] != 0x5A)
        {
            throw new IOException($"SOCKS4 proxy CONNECT rejected with status 0x{reply[1]:X2}.");
        }
    }

    private static async Task<(byte[] Ipv4Bytes, bool UseSocks4a)> ResolveSocks4AddressAsync(
        string targetHost,
        bool remoteDnsResolution,
        CancellationToken ct)
    {
        if (IPAddress.TryParse(targetHost, out IPAddress? ip) && ip.AddressFamily == AddressFamily.InterNetwork)
        {
            return (ip.GetAddressBytes(), false);
        }

        if (remoteDnsResolution)
        {
            return ([0x00, 0x00, 0x00, 0x01], true);
        }

        IPAddress[] addresses = await Dns.GetHostAddressesAsync(targetHost, AddressFamily.InterNetwork, ct)
            .ConfigureAwait(false);
        if (addresses.Length == 0)
        {
            throw new IOException($"Unable to resolve IPv4 address for '{targetHost}'.");
        }

        return (addresses[0].GetAddressBytes(), false);
    }

    private static byte[] BuildSocks4ConnectRequest(
        byte[] ipv4Bytes,
        bool useSocks4a,
        string targetHost,
        int targetPort,
        string? username)
    {
        byte[] userBytes = Encoding.UTF8.GetBytes(username ?? string.Empty);
        using var ms = new MemoryStream(64);
        ms.Write([0x04, 0x01]);
        Span<byte> portBytes = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(portBytes, (ushort)targetPort);
        ms.Write(portBytes);
        ms.Write(ipv4Bytes);
        ms.Write(userBytes);
        ms.WriteByte(0x00);

        if (useSocks4a)
        {
            ms.Write(Encoding.UTF8.GetBytes(targetHost));
            ms.WriteByte(0x00);
        }

        return ms.ToArray();
    }
}
