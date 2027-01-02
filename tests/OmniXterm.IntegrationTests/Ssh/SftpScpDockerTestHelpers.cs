using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh;
using OmniXterm.Protocols.Ssh.Pool;
using Xunit;

namespace OmniXterm.IntegrationTests.Ssh;

internal static class SftpScpDockerTestHelpers
{
    public const string HarnessHost = "127.0.0.1";
    public const int TargetSshPort = 2222;
    public const int BastionSshPort = 2223;
    public const string TestUsername = "testuser";
    public const string TestPassword = "TEST_ONLY_pass123";

    public static SshConnectionOptions CreatePasswordOptions(string host, int port, string knownHostsPath) => new(
        Host: host,
        Port: port,
        Username: TestUsername,
        Password: TestPassword,
        PrivateKeyBytes: null,
        PrivateKeyPassphrase: null,
        UseAgent: false,
        ForwardAgent: false,
        ForwardX11: false,
        X11Display: null,
        AllowLegacyCrypto: false,
        KeepAliveSeconds: 30,
        KnownHostsPath: knownHostsPath);

    public static async Task<ISshMultiplexedTransport> ConnectMultiplexedAsync(
        SshConnectionPool pool,
        string host,
        int port,
        string knownHostsPath,
        Action? onInteractivePrompt = null)
    {
        var factory = new SshNetTransportFactory(pool);
        var transport = Assert.IsAssignableFrom<ISshMultiplexedTransport>(factory.Create());
        await transport.ConnectAsync(
            CreatePasswordOptions(host, port, knownHostsPath),
            _ => Task.FromResult(HostKeyDecision.AcceptAndSave),
            (_, _, _) =>
            {
                onInteractivePrompt?.Invoke();
                return Task.FromResult<string?>(null);
            });
        Assert.True(transport.IsConnected);
        return transport;
    }

    public static async Task<ShellProbeSession> StartInteractiveShellAsync(ISshMultiplexedTransport transport)
    {
        var probe = new ShellProbeSession(transport);
        await transport.StartAsync(100, 30);
        Assert.True(transport.IsRunning);
        _ = await probe.SendEchoAndMeasureAsync($"READY_{Guid.NewGuid():N}", TimeSpan.FromSeconds(15));
        return probe;
    }

    public static async Task<byte[]> WriteDeterministicFileAsync(string filePath, long totalBytes)
    {
        const int chunkSize = 1024 * 1024;
        byte[] chunk = new byte[chunkSize];
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        await using var fs = new FileStream(
            filePath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: chunkSize,
            useAsync: true);

        long remaining = totalBytes;
        uint blockIndex = 0;
        while (remaining > 0)
        {
            int toWrite = (int)Math.Min(chunkSize, remaining);
            FillDeterministicChunk(chunk.AsSpan(0, toWrite), blockIndex++);
            sha.AppendData(chunk, 0, toWrite);
            await fs.WriteAsync(chunk.AsMemory(0, toWrite));
            remaining -= toWrite;
        }

        await fs.FlushAsync();
        return sha.GetHashAndReset();
    }

    public static async Task<byte[]> StreamRemoteSha256Async(ISftpClient sftp, string remotePath)
    {
        byte[] buffer = new byte[256 * 1024];
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        await using Stream stream = await sftp.OpenReadAsync(remotePath);
        int read;
        while ((read = await stream.ReadAsync(buffer)) > 0)
        {
            sha.AppendData(buffer, 0, read);
        }

        return sha.GetHashAndReset();
    }

    public static async Task<byte[]> ComputeLocalFileSha256Async(string path)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 256 * 1024, true);
        return await SHA256.HashDataAsync(fs);
    }

    public static async Task TryCleanupRemoteAsync(ISftpClient sftp, string remotePath)
    {
        try
        {
            if (await sftp.ExistsAsync(remotePath))
            {
                await sftp.DeleteAsync(remotePath, recursive: true);
            }
        }
        catch (Exception)
        {
            // Best-effort cleanup on remote harness.
        }
    }

    public static string CreateTempDir(string prefix)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ox-m303-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
            // Ignore transient cleanup locks.
        }
    }

    private static void FillDeterministicChunk(Span<byte> span, uint seed)
    {
        uint x = seed * 2654435761u + 0x9E3779B9u;
        for (int i = 0; i < span.Length; i++)
        {
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            span[i] = (byte)x;
        }
    }

    internal sealed class ShellProbeSession
    {
        private readonly ISshMultiplexedTransport _transport;
        private readonly StringBuilder _buffer = new();
        private readonly object _gate = new();

        public ShellProbeSession(ISshMultiplexedTransport transport)
        {
            _transport = transport;
            _transport.DataReceived += OnData;
        }

        public async Task<TimeSpan> SendEchoAndMeasureAsync(string token, TimeSpan timeout)
        {
            var sw = Stopwatch.StartNew();
            await _transport.WriteAsync(Encoding.UTF8.GetBytes($"echo {token}\n"));

            while (sw.Elapsed < timeout)
            {
                lock (_gate)
                {
                    if (_buffer.ToString().Contains(token, StringComparison.Ordinal))
                    {
                        return sw.Elapsed;
                    }
                }

                await Task.Delay(15);
            }

            throw new TimeoutException($"Timed out waiting for shell token '{token}' after {timeout}.");
        }

        private void OnData(ReadOnlyMemory<byte> chunk)
        {
            lock (_gate)
            {
                _buffer.Append(Encoding.UTF8.GetString(chunk.Span));
            }
        }
    }

    internal sealed class SyncProgress(Action<long> onReport) : IProgress<long>
    {
        public void Report(long value) => onReport(value);
    }
}
