using System.Diagnostics;
using System.Net.Sockets;
using System.Text;

namespace OmniXterm.Protocols.Ssh.Transport;

/// <summary>
/// Bridges any full-duplex <see cref="Stream"/> pair (such as an in-memory SSH direct-tcpip channel
/// or a ProxyCommand process stdin/stdout) to a connected <see cref="Socket"/> via an ephemeral
/// private Unix Domain Socketpair (zero TCP listener ports on 127.0.0.1 or 0.0.0.0).
/// </summary>
internal sealed class SocketPairStreamBridge : IAsyncDisposable
{
    private const int PumpBufferSize = 32_768;

    private readonly Stream _readStream;
    private readonly Stream _writeStream;
    private readonly bool _disposeStreams;
    private readonly Socket _serverSocket;
    private readonly CancellationTokenSource _pumpCts = new();
    private readonly Task _pumpTask;
    private int _disposed;

    private SocketPairStreamBridge(
        Stream readStream,
        Stream writeStream,
        bool disposeStreams,
        Socket clientSocket,
        Socket serverSocket)
    {
        _readStream = readStream;
        _writeStream = writeStream;
        _disposeStreams = disposeStreams;
        ClientSocket = clientSocket;
        _serverSocket = serverSocket;
        _pumpTask = RunBidirectionalPumpAsync();
    }

    public Socket ClientSocket { get; }

    public static Task<SocketPairStreamBridge> CreateAsync(
        Stream duplexStream,
        bool disposeStream = true,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(duplexStream);
        return CreateAsync(duplexStream, duplexStream, disposeStream, ct);
    }

    public static async Task<SocketPairStreamBridge> CreateAsync(
        Stream readStream,
        Stream writeStream,
        bool disposeStreams = true,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(readStream);
        ArgumentNullException.ThrowIfNull(writeStream);

        (Socket client, Socket server) = await CreateEphemeralUnixSocketPairAsync(ct).ConfigureAwait(false);
        return new SocketPairStreamBridge(readStream, writeStream, disposeStreams, client, server);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            await _pumpCts.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException ex)
        {
            Debug.WriteLine($"SocketPairStreamBridge CTS already disposed: {ex.Message}");
        }

        TryShutdownAndDispose(_serverSocket);
        TryShutdownAndDispose(ClientSocket);

        if (_disposeStreams)
        {
            await DisposeStreamSafelyAsync(_readStream).ConfigureAwait(false);
            if (!ReferenceEquals(_writeStream, _readStream))
            {
                await DisposeStreamSafelyAsync(_writeStream).ConfigureAwait(false);
            }
        }

        try
        {
            await _pumpTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"SocketPairStreamBridge pump exited during teardown: {ex.Message}");
        }

        _pumpCts.Dispose();
    }

    private static async Task<(Socket Client, Socket Server)> CreateEphemeralUnixSocketPairAsync(CancellationToken ct)
    {
        DirectoryInfo tempDir = Directory.CreateTempSubdirectory("ox");
        string socketDir = tempDir.FullName;
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                socketDir,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        string socketPath = Path.Combine(socketDir, "s.sock");
        if (Encoding.UTF8.GetByteCount(socketPath) > 107)
        {
            TryDeleteDirectory(socketDir);
            throw new PathTooLongException($"Ephemeral Unix domain socket path exceeds 107 UTF-8 bytes: '{socketPath}'.");
        }

        var endpoint = new UnixDomainSocketEndPoint(socketPath);
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        Socket? client = null;
        Socket? server = null;

        try
        {
            listener.Bind(endpoint);
            listener.Listen(1);

            Task<Socket> acceptTask = listener.AcceptAsync(ct).AsTask();
            client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await client.ConnectAsync(endpoint, ct).ConfigureAwait(false);
            server = await acceptTask.ConfigureAwait(false);
            return (client, server);
        }
        catch
        {
            client?.Dispose();
            server?.Dispose();
            throw;
        }
        finally
        {
            TryDeleteFile(socketPath);
            TryDeleteDirectory(socketDir);
        }
    }

    private async Task RunBidirectionalPumpAsync()
    {
        Task inbound = PumpStreamToSocketAsync();
        Task outbound = PumpSocketToStreamAsync();
        await Task.WhenAll(inbound, outbound).ConfigureAwait(false);
    }

    private async Task PumpStreamToSocketAsync()
    {
        byte[] buffer = new byte[PumpBufferSize];
        try
        {
            while (!_pumpCts.IsCancellationRequested)
            {
                int read = await _readStream.ReadAsync(buffer, _pumpCts.Token).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                int sent = 0;
                while (sent < read)
                {
                    int n = await _serverSocket
                        .SendAsync(buffer.AsMemory(sent, read - sent), SocketFlags.None, _pumpCts.Token)
                        .ConfigureAwait(false);
                    if (n <= 0)
                    {
                        return;
                    }

                    sent += n;
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or IOException or SocketException)
        {
            Debug.WriteLine($"SocketPairStreamBridge inbound pump stopped: {ex.Message}");
        }
        finally
        {
            TryShutdownSend(_serverSocket);
        }
    }

    private async Task PumpSocketToStreamAsync()
    {
        byte[] buffer = new byte[PumpBufferSize];
        try
        {
            while (!_pumpCts.IsCancellationRequested)
            {
                int read = await _serverSocket.ReceiveAsync(buffer, SocketFlags.None, _pumpCts.Token)
                    .ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                await _writeStream.WriteAsync(buffer.AsMemory(0, read), _pumpCts.Token).ConfigureAwait(false);
                await _writeStream.FlushAsync(_pumpCts.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or IOException or SocketException)
        {
            Debug.WriteLine($"SocketPairStreamBridge outbound pump stopped: {ex.Message}");
        }
    }

    private static void TryShutdownSend(Socket socket)
    {
        try
        {
            socket.Shutdown(SocketShutdown.Send);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or SocketException)
        {
            Debug.WriteLine($"Ignoring socket shutdown error: {ex.Message}");
        }
    }

    private static void TryShutdownAndDispose(Socket socket)
    {
        try
        {
            if (socket.Connected)
            {
                socket.Shutdown(SocketShutdown.Both);
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException or SocketException)
        {
            Debug.WriteLine($"Ignoring socket shutdown on dispose: {ex.Message}");
        }

        socket.Dispose();
    }

    private static async Task DisposeStreamSafelyAsync(Stream stream)
    {
        try
        {
            await stream.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Ignoring bridge stream dispose error: {ex.Message}");
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException ex)
        {
            Debug.WriteLine($"Failed deleting ephemeral UDS socket file '{path}': {ex.Message}");
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException ex)
        {
            Debug.WriteLine($"Failed deleting ephemeral UDS directory '{path}': {ex.Message}");
        }
    }
}
