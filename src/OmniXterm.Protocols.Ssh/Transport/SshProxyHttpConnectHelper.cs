using System.Globalization;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Protocols;

namespace OmniXterm.Protocols.Ssh.Transport;

internal static class SshProxyHttpConnectHelper
{
    private const int MaxHttpHeaderBytes = 16_384;

    public static async Task HandshakeHttpConnectAsync(
        Socket socket,
        SshProxyOptions proxy,
        string targetHost,
        int targetPort,
        CancellationToken ct)
    {
        ValidateHttpConnectTargetHost(targetHost);
        byte[] requestBytes = BuildConnectRequestBytes(proxy, targetHost, targetPort);
        try
        {
            await SendAllAsync(socket, requestBytes, ct).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(requestBytes);
        }

        string responseHeader = await ReadHttpHeaderAsync(socket, ct).ConfigureAwait(false);
        string statusLine = responseHeader.Split("\r\n", 2, StringSplitOptions.None)[0];
        string[] parts = statusLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2
            || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int statusCode)
            || statusCode is < 200 or >= 300)
        {
            throw new IOException($"HTTP CONNECT proxy failed: {statusLine}");
        }
    }

    internal static void ValidateHttpConnectTargetHost(string targetHost)
    {
        if (string.IsNullOrWhiteSpace(targetHost))
        {
            throw new ArgumentException("HTTP CONNECT target host cannot be empty.", nameof(targetHost));
        }

        foreach (char c in targetHost)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                throw new ArgumentException(
                    "HTTP CONNECT target host contains invalid control or whitespace characters.",
                    nameof(targetHost));
            }
        }
    }

    private static byte[] BuildConnectRequestBytes(SshProxyOptions proxy, string targetHost, int targetPort)
    {
        string authority = targetHost.Contains(':') && !targetHost.StartsWith('[')
            ? $"[{targetHost}]:{targetPort.ToString(CultureInfo.InvariantCulture)}"
            : $"{targetHost}:{targetPort.ToString(CultureInfo.InvariantCulture)}";

        var sb = new StringBuilder();
        sb.Append("CONNECT ").Append(authority).Append(" HTTP/1.1\r\n");
        sb.Append("Host: ").Append(authority).Append("\r\n");

        if (!string.IsNullOrEmpty(proxy.Username))
        {
            byte[] credBytes = Encoding.UTF8.GetBytes($"{proxy.Username}:{proxy.Password ?? string.Empty}");
            try
            {
                string encoded = Convert.ToBase64String(credBytes);
                sb.Append("Proxy-Authorization: Basic ").Append(encoded).Append("\r\n");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(credBytes);
            }
        }

        sb.Append("\r\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    public static async Task SendAllAsync(Socket socket, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        int offset = 0;
        while (offset < data.Length)
        {
            int sent = await socket.SendAsync(data[offset..], SocketFlags.None, ct).ConfigureAwait(false);
            if (sent <= 0)
            {
                throw new IOException("Proxy connection closed unexpectedly during write.");
            }

            offset += sent;
        }
    }

    public static async Task<byte[]> ReadExactAsync(Socket socket, int count, CancellationToken ct)
    {
        byte[] buffer = new byte[count];
        int offset = 0;
        while (offset < count)
        {
            int read = await socket.ReceiveAsync(buffer.AsMemory(offset, count - offset), SocketFlags.None, ct)
                .ConfigureAwait(false);
            if (read == 0)
            {
                throw new IOException("Proxy connection closed unexpectedly during handshake.");
            }

            offset += read;
        }

        return buffer;
    }

    private static async Task<string> ReadHttpHeaderAsync(Socket socket, CancellationToken ct)
    {
        byte[] single = new byte[1];
        var buffer = new List<byte>(256);
        while (buffer.Count < MaxHttpHeaderBytes)
        {
            int read = await socket.ReceiveAsync(single, SocketFlags.None, ct).ConfigureAwait(false);
            if (read == 0)
            {
                throw new IOException("HTTP CONNECT proxy closed connection before completing headers.");
            }

            buffer.Add(single[0]);
            int n = buffer.Count;
            if (n >= 4 && buffer[n - 4] == '\r' && buffer[n - 3] == '\n' && buffer[n - 2] == '\r' && buffer[n - 1] == '\n')
            {
                return Encoding.ASCII.GetString(buffer.ToArray());
            }
        }

        throw new IOException("HTTP CONNECT proxy response headers exceeded maximum allowed size.");
    }
}
