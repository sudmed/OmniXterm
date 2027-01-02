using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh;
using OmniXterm.Protocols.Ssh.Pool;
using Xunit;

namespace OmniXterm.IntegrationTests.Ssh;

[Trait("Category", "Docker")]
public sealed class SshTransportDockerIntegrationTests
{
    private const string HarnessHost = "127.0.0.1";
    private const int TargetSshPort = 2222;
    private const int BastionSshPort = 2223;
    private const string TestUsername = "testuser";
    private const string TestPassword = "TEST_ONLY_pass123";

    [Fact]
    public async Task DirectSsh_PasswordAuth_Multiplexes_PtyShell_Exec_Sftp_And_DirectTcpip_Over_Single_PoolLease()
    {
        string tempDir = CreateTempDir("multiplex");
        string knownHostsPath = Path.Combine(tempDir, "known_hosts");
        try
        {
            await using var pool = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15));
            var factory = new SshNetTransportFactory(pool);

            SshConnectionOptions options = CreatePasswordOptions(HarnessHost, TargetSshPort, knownHostsPath);

            await using var transport1 = Assert.IsAssignableFrom<ISshMultiplexedTransport>(factory.Create());
            await transport1.ConnectAsync(
                options,
                _ => Task.FromResult(HostKeyDecision.AcceptAndSave),
                (_, _, _) => Task.FromResult<string?>(null));

            Assert.True(transport1.IsConnected);
            Assert.Equal(1, pool.ActiveSessionCount);
            Assert.Equal(1, transport1.ActiveLeaseRefCount);

            // Second transport to same target MUST multiplex on the exact same pooled SSH connection.
            await using var transport2 = Assert.IsAssignableFrom<ISshMultiplexedTransport>(factory.Create());
            await transport2.ConnectAsync(
                options,
                _ => Task.FromResult(HostKeyDecision.AcceptOnce),
                (_, _, _) => Task.FromResult<string?>(null));

            Assert.Equal(1, pool.ActiveSessionCount);
            Assert.Equal(transport1.TransportLeaseKey, transport2.TransportLeaseKey);
            Assert.Equal(2, transport1.ActiveLeaseRefCount);
            Assert.Equal(2, transport2.ActiveLeaseRefCount);

            // 1) Interactive PTY shell + resize + echo command
            var ptyBuffer = new StringBuilder();
            object ptyGate = new();
            transport1.DataReceived += chunk =>
            {
                lock (ptyGate)
                {
                    ptyBuffer.Append(Encoding.UTF8.GetString(chunk.Span));
                }
            };

            await transport1.StartAsync(100, 30);
            Assert.True(transport1.IsRunning);
            await transport1.ResizeAsync(120, 40);
            await transport1.WriteAsync(Encoding.UTF8.GetBytes("echo OMNIXTERM_PTY_$((40+2))_OK\n"));

            string ptyOutput = await WaitForOutputAsync(ptyBuffer, ptyGate, "OMNIXTERM_PTY_42_OK", TimeSpan.FromSeconds(15));
            Assert.Contains("OMNIXTERM_PTY_42_OK", ptyOutput, StringComparison.Ordinal);

            // 2) Multiplexed exec over the same pooled connection
            SshExecResult execResult = await transport1.ExecuteCommandAsync(
                "hostname && echo OMNIXTERM_EXEC_OK",
                TimeSpan.FromSeconds(10));
            Assert.Equal(0, execResult.ExitCode);
            Assert.Contains("openssh-target", execResult.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("OMNIXTERM_EXEC_OK", execResult.StandardOutput, StringComparison.Ordinal);
            Assert.Equal(1, pool.ActiveSessionCount);

            // 3) Multiplexed SFTP channel over the same pooled connection (upload, list, download, delete, teardown & reuse)
            string remoteFile = $"/home/testuser/upload/ox-sftp-{Guid.NewGuid():N}.txt";
            string localUpload = Path.Combine(tempDir, "upload.txt");
            string localDownload = Path.Combine(tempDir, "download.txt");
            string payloadText = $"OmniXterm multiplexed SFTP payload {Guid.NewGuid():N}";
            await File.WriteAllTextAsync(localUpload, payloadText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            await using (ISftpClient sftp = await transport1.OpenSftpAsync())
            {
                Assert.True(sftp.IsConnected);
                Assert.Equal(1, pool.ActiveSessionCount);
                Assert.Equal(3, transport1.ActiveLeaseRefCount);

                string cwd = await sftp.GetWorkingDirectoryAsync();
                Assert.False(string.IsNullOrWhiteSpace(cwd));

                await sftp.UploadFileAsync(localUpload, remoteFile, resumeOffset: 0, progress: null);

                IReadOnlyList<RemoteFileEntry> entries = await sftp.ListDirectoryAsync("/home/testuser/upload");
                string expectedName = Path.GetFileName(remoteFile);
                RemoteFileEntry uploadedEntry = Assert.Single(entries, e => e.Name == expectedName);
                Assert.Equal(Encoding.UTF8.GetByteCount(payloadText), uploadedEntry.SizeBytes);

                await sftp.DownloadFileAsync(remoteFile, localDownload, resumeOffset: 0, progress: null);
                Assert.Equal(payloadText, await File.ReadAllTextAsync(localDownload, Encoding.UTF8));

                await sftp.DeleteAsync(remoteFile, recursive: false);
            }

            // Disposing SFTP must release only its ref-count lease without closing the shared SSH transport.
            Assert.Equal(2, transport1.ActiveLeaseRefCount);
            Assert.True(transport1.IsConnected);
            Assert.Equal(1, pool.ActiveSessionCount);

            // Opening a second SFTP channel on the same connection confirms clean SFTP reuse.
            await using (ISftpClient sftpAgain = await transport1.OpenSftpAsync())
            {
                Assert.True(sftpAgain.IsConnected);
                Assert.False(string.IsNullOrWhiteSpace(await sftpAgain.GetWorkingDirectoryAsync()));
            }

            Assert.Equal(2, transport1.ActiveLeaseRefCount);

            // 4) Multiplexed direct-tcpip channel to internal-only nginx-internal:80
            await using (Stream tcpStream = await transport1.OpenDirectTcpipStreamAsync("nginx-internal", 80))
            {
                byte[] httpReq = Encoding.ASCII.GetBytes("GET / HTTP/1.0\r\nHost: nginx-internal\r\n\r\n");
                await tcpStream.WriteAsync(httpReq);
                await tcpStream.FlushAsync();

                using var reader = new StreamReader(tcpStream, Encoding.ASCII);
                string response = await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Contains("OMNIXTERM_INTERNAL_NGINX_OK", response, StringComparison.Ordinal);
            }

            // Releasing transport2 drops ref-count from 2 to 1 while keeping transport1 alive.
            await transport2.DisposeAsync();
            Assert.Equal(1, transport1.ActiveLeaseRefCount);
            Assert.Equal(1, pool.ActiveSessionCount);
            Assert.True(transport1.IsConnected);

            // Releasing the last lease tears down the pooled session cleanly.
            await transport1.DisposeAsync();
            Assert.Equal(0, pool.ActiveSessionCount);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task DirectSsh_PrivateKeyAuth_With_Ephemeral_Ed25519_Key_Authenticates_Without_Password()
    {
        string tempDir = CreateTempDir("keyauth");
        string knownHostsPath = Path.Combine(tempDir, "known_hosts");
        string keyTag = $"ox-int-{Guid.NewGuid():N}";
        string remoteKeyPath = $"/tmp/{keyTag}";

        try
        {
            byte[] privateKeyBytes;
            await using (var setupPool = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15)))
            await using (var setupTransport = new SshNetTransport(setupPool))
            {
                await setupTransport.ConnectAsync(
                    CreatePasswordOptions(HarnessHost, TargetSshPort, knownHostsPath),
                    _ => Task.FromResult(HostKeyDecision.AcceptAndSave),
                    (_, _, _) => Task.FromResult<string?>(null));

                SshExecResult genResult = await setupTransport.ExecuteCommandAsync(
                    $"ssh-keygen -q -t ed25519 -N \"\" -C \"{keyTag}\" -f \"{remoteKeyPath}\" && cat \"{remoteKeyPath}.pub\" >> /home/testuser/.ssh/authorized_keys && cat \"{remoteKeyPath}\"",
                    TimeSpan.FromSeconds(10));
                Assert.Equal(0, genResult.ExitCode);
                Assert.Contains("BEGIN OPENSSH PRIVATE KEY", genResult.StandardOutput, StringComparison.Ordinal);
                privateKeyBytes = Encoding.ASCII.GetBytes(genResult.StandardOutput);
            }

            try
            {
                await using var keyPool = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15));
                await using var keyTransport = new SshNetTransport(keyPool);

                var keyOptions = new SshConnectionOptions(
                    Host: HarnessHost,
                    Port: TargetSshPort,
                    Username: TestUsername,
                    Password: null,
                    PrivateKeyBytes: privateKeyBytes,
                    PrivateKeyPassphrase: null,
                    UseAgent: false,
                    ForwardAgent: false,
                    ForwardX11: false,
                    X11Display: null,
                    AllowLegacyCrypto: false,
                    KeepAliveSeconds: 30,
                    KnownHostsPath: knownHostsPath);

                await keyTransport.ConnectAsync(
                    keyOptions,
                    _ => Task.FromResult(HostKeyDecision.AcceptOnce),
                    (_, _, _) => Task.FromResult<string?>(null));

                SshExecResult whoami = await keyTransport.ExecuteCommandAsync("whoami", TimeSpan.FromSeconds(10));
                Assert.Equal(0, whoami.ExitCode);
                Assert.Equal(TestUsername, whoami.StandardOutput.Trim());
            }
            finally
            {
                await using var cleanupPool = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15));
                await using var cleanupTransport = new SshNetTransport(cleanupPool);
                await cleanupTransport.ConnectAsync(
                    CreatePasswordOptions(HarnessHost, TargetSshPort, knownHostsPath),
                    _ => Task.FromResult(HostKeyDecision.AcceptOnce),
                    (_, _, _) => Task.FromResult<string?>(null));
                _ = await cleanupTransport.ExecuteCommandAsync(
                    $"rm -f \"{remoteKeyPath}\" \"{remoteKeyPath}.pub\" && (grep -v \"{keyTag}\" /home/testuser/.ssh/authorized_keys || true) > /tmp/ak_{keyTag} && mv /tmp/ak_{keyTag} /home/testuser/.ssh/authorized_keys && chmod 600 /home/testuser/.ssh/authorized_keys",
                    TimeSpan.FromSeconds(10));
            }
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task ProxyJump_BastionToTarget_Routes_Through_InMemory_DirectTcpip_And_Runs_On_Target()
    {
        string tempDir = CreateTempDir("proxyjump");
        string knownHostsPath = Path.Combine(tempDir, "known_hosts");
        try
        {
            await using var pool = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15));
            var factory = new SshNetTransportFactory(pool);

            SshConnectionOptions bastionHop = CreatePasswordOptions(HarnessHost, BastionSshPort, knownHostsPath);
            // "openssh-target" is only resolvable inside Docker from openssh-bastion via direct-tcpip.
            SshConnectionOptions targetOptions = CreatePasswordOptions("openssh-target", 22, knownHostsPath) with
            {
                JumpChain = [bastionHop],
            };

            var verifiedHosts = new List<(string Host, int Port)>();
            await using var transport = Assert.IsAssignableFrom<ISshMultiplexedTransport>(factory.Create());
            await transport.ConnectAsync(
                targetOptions,
                challenge =>
                {
                    verifiedHosts.Add((challenge.Host, challenge.Port));
                    return Task.FromResult(HostKeyDecision.AcceptAndSave);
                },
                (_, _, _) => Task.FromResult<string?>(null));

            Assert.True(transport.IsConnected);
            Assert.Contains(verifiedHosts, h => h.Host == HarnessHost && h.Port == BastionSshPort);
            Assert.Contains(verifiedHosts, h => h.Host == "openssh-target" && h.Port == 22);

            // Confirm command actually executes on openssh-target (not openssh-bastion).
            SshExecResult hostRes = await transport.ExecuteCommandAsync("hostname", TimeSpan.FromSeconds(10));
            Assert.Equal(0, hostRes.ExitCode);
            Assert.Equal("openssh-target", hostRes.StandardOutput.Trim());

            // Confirm interactive PTY shell works end-to-end across ProxyJump.
            var ptyBuffer = new StringBuilder();
            object ptyGate = new();
            transport.DataReceived += chunk =>
            {
                lock (ptyGate)
                {
                    ptyBuffer.Append(Encoding.UTF8.GetString(chunk.Span));
                }
            };

            await transport.StartAsync(90, 28);
            await transport.WriteAsync(Encoding.UTF8.GetBytes("echo PROXYJUMP_PTY_$((20+1))_OK\n"));
            string output = await WaitForOutputAsync(ptyBuffer, ptyGate, "PROXYJUMP_PTY_21_OK", TimeSpan.FromSeconds(15));
            Assert.Contains("PROXYJUMP_PTY_21_OK", output, StringComparison.Ordinal);

            await transport.DisposeAsync();
            Assert.Equal(0, pool.ActiveSessionCount);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task KnownHosts_Tofu_AcceptAndSave_Then_MitmMismatch_And_Revoked_HardBlock_Real_OpenSsh()
    {
        string tempDir = CreateTempDir("knownhosts");
        string knownHostsPath = Path.Combine(tempDir, "known_hosts");
        try
        {
            // Step 1: TOFU unknown host -> AcceptAndSave
            HostKeyChallenge? tofuChallenge = null;
            await using (var pool1 = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15)))
            await using (var t1 = new SshNetTransport(pool1))
            {
                await t1.ConnectAsync(
                    CreatePasswordOptions(HarnessHost, TargetSshPort, knownHostsPath),
                    challenge =>
                    {
                        tofuChallenge = challenge;
                        return Task.FromResult(HostKeyDecision.AcceptAndSave);
                    },
                    (_, _, _) => Task.FromResult<string?>(null));

                Assert.True(t1.IsConnected);
            }

            Assert.NotNull(tofuChallenge);
            Assert.False(tofuChallenge!.IsKeyMismatch);
            Assert.Null(tofuChallenge.ExpectedFingerprint);
            Assert.StartsWith("SHA256:", tofuChallenge.Sha256Fingerprint, StringComparison.Ordinal);
            Assert.True(File.Exists(knownHostsPath));

            string savedLine = (await File.ReadAllLinesAsync(knownHostsPath))
                .First(l => !string.IsNullOrWhiteSpace(l));
            Assert.StartsWith($"[{HarnessHost}]:{TargetSshPort} ", savedLine, StringComparison.Ordinal);

            // Step 2: Subsequent connection matches saved known_hosts without prompting user
            int verifierCallsOnMatched = 0;
            await using (var pool2 = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15)))
            await using (var t2 = new SshNetTransport(pool2))
            {
                await t2.ConnectAsync(
                    CreatePasswordOptions(HarnessHost, TargetSshPort, knownHostsPath),
                    _ =>
                    {
                        Interlocked.Increment(ref verifierCallsOnMatched);
                        return Task.FromResult(HostKeyDecision.Reject);
                    },
                    (_, _, _) => Task.FromResult<string?>(null));

                Assert.True(t2.IsConnected);
                Assert.Equal(0, verifierCallsOnMatched);
            }

            // Step 3: Tamper known_hosts entry to simulate MITM host-key mismatch -> hard block on Reject
            string[] parts = savedLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            Assert.True(parts.Length >= 3);
            string fakeKeyBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("TAMPERED_EXPECTED_HOST_KEY_FOR_MITM_TEST"));
            await File.WriteAllTextAsync(knownHostsPath, $"{parts[0]} {parts[1]} {fakeKeyBase64}\n");

            HostKeyChallenge? mitmChallenge = null;
            await using (var pool3 = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15)))
            await using (var t3 = new SshNetTransport(pool3))
            {
                await Assert.ThrowsAnyAsync<Exception>(() =>
                    t3.ConnectAsync(
                        CreatePasswordOptions(HarnessHost, TargetSshPort, knownHostsPath),
                        challenge =>
                        {
                            mitmChallenge = challenge;
                            return Task.FromResult(HostKeyDecision.Reject);
                        },
                        (_, _, _) => Task.FromResult<string?>(null)));

                Assert.False(t3.IsConnected);
                Assert.Equal(0, pool3.ActiveSessionCount);
            }

            Assert.NotNull(mitmChallenge);
            Assert.True(mitmChallenge!.IsKeyMismatch);
            Assert.NotNull(mitmChallenge.ExpectedFingerprint);
            Assert.NotEqual(mitmChallenge.ExpectedFingerprint, mitmChallenge.Sha256Fingerprint);

            // Step 4: @revoked host key MUST hard-block even if callback returns AcceptOnce
            await File.WriteAllTextAsync(knownHostsPath, $"@revoked {savedLine}\n");
            HostKeyChallenge? revokedChallenge = null;
            await using (var pool4 = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15)))
            await using (var t4 = new SshNetTransport(pool4))
            {
                await Assert.ThrowsAnyAsync<Exception>(() =>
                    t4.ConnectAsync(
                        CreatePasswordOptions(HarnessHost, TargetSshPort, knownHostsPath),
                        challenge =>
                        {
                            revokedChallenge = challenge;
                            return Task.FromResult(HostKeyDecision.AcceptOnce);
                        },
                        (_, _, _) => Task.FromResult<string?>(null)));

                Assert.False(t4.IsConnected);
                Assert.Equal(0, pool4.ActiveSessionCount);
            }

            Assert.NotNull(revokedChallenge);
            Assert.True(revokedChallenge!.IsKeyMismatch);
            Assert.Equal("REVOKED", revokedChallenge.ExpectedFingerprint);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task Socks5Proxy_With_RemoteDns_Routes_First_ProxyJump_Hop_To_Real_Bastion_And_Target()
    {
        string tempDir = CreateTempDir("socks5-jump");
        string knownHostsPath = Path.Combine(tempDir, "known_hosts");
        using var relayCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int proxyPort = ((IPEndPoint)listener.LocalEndpoint).Port;

        byte capturedAtyp = 0;
        string capturedDomain = string.Empty;
        ushort capturedPort = 0;

        Task proxyTask = Task.Run(async () =>
        {
            try
            {
                using TcpClient client = await listener.AcceptTcpClientAsync(relayCts.Token);
                await using NetworkStream clientStream = client.GetStream();

                byte[] greeting = await ReadExactAsync(clientStream, 4, relayCts.Token);
                Assert.Equal(0x05, greeting[0]);
                await clientStream.WriteAsync(new byte[] { 0x05, 0x02 }, relayCts.Token);

                byte[] authHdr = await ReadExactAsync(clientStream, 2, relayCts.Token);
                _ = await ReadExactAsync(clientStream, authHdr[1], relayCts.Token);
                byte[] passLen = await ReadExactAsync(clientStream, 1, relayCts.Token);
                _ = await ReadExactAsync(clientStream, passLen[0], relayCts.Token);
                await clientStream.WriteAsync(new byte[] { 0x01, 0x00 }, relayCts.Token);

                byte[] reqHdr = await ReadExactAsync(clientStream, 4, relayCts.Token);
                capturedAtyp = reqHdr[3];
                byte[] domLen = await ReadExactAsync(clientStream, 1, relayCts.Token);
                capturedDomain = Encoding.UTF8.GetString(await ReadExactAsync(clientStream, domLen[0], relayCts.Token));
                capturedPort = BinaryPrimitives.ReadUInt16BigEndian(await ReadExactAsync(clientStream, 2, relayCts.Token));

                using var upstream = new TcpClient();
                await upstream.ConnectAsync(HarnessHost, BastionSshPort, relayCts.Token);
                await using NetworkStream upstreamStream = upstream.GetStream();

                await clientStream.WriteAsync(new byte[] { 0x05, 0x00, 0x00, 0x01, 127, 0, 0, 1, 0x08, 0xAF }, relayCts.Token);

                Task c2u = clientStream.CopyToAsync(upstreamStream, relayCts.Token);
                Task u2c = upstreamStream.CopyToAsync(clientStream, relayCts.Token);
                await Task.WhenAny(c2u, u2c);
            }
            catch (OperationCanceledException)
            {
                // Expected when test finishes and cancels relay.
            }
            catch (IOException)
            {
                // Expected when SSH transport closes socket on disposal.
            }
        });

        try
        {
            await using var pool = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15));
            await using var transport = new SshNetTransport(pool);

            SshConnectionOptions bastionHop = CreatePasswordOptions("synthetic-bastion.invalid", BastionSshPort, knownHostsPath);
            SshConnectionOptions targetOptions = CreatePasswordOptions("openssh-target", 22, knownHostsPath) with
            {
                JumpChain = [bastionHop],
                NetworkProxy = new SshProxyOptions(
                    SshProxyType.Socks5,
                    "127.0.0.1",
                    proxyPort,
                    Username: "proxyuser",
                    Password: "proxypass-test-only",
                    RemoteDnsResolution: true),
            };

            await transport.ConnectAsync(
                targetOptions,
                _ => Task.FromResult(HostKeyDecision.AcceptOnce),
                (_, _, _) => Task.FromResult<string?>(null));

            SshExecResult res = await transport.ExecuteCommandAsync("hostname", TimeSpan.FromSeconds(10));
            Assert.Equal(0, res.ExitCode);
            Assert.Equal("openssh-target", res.StandardOutput.Trim());

            Assert.Equal((byte)0x03, capturedAtyp);
            Assert.Equal("synthetic-bastion.invalid", capturedDomain);
            Assert.Equal((ushort)BastionSshPort, capturedPort);
        }
        finally
        {
            await relayCts.CancelAsync();
            await proxyTask;
            TryDeleteDir(tempDir);
        }
    }

    private static SshConnectionOptions CreatePasswordOptions(string host, int port, string knownHostsPath) => new(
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

    private static async Task<string> WaitForOutputAsync(
        StringBuilder buffer,
        object gate,
        string expectedToken,
        TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            string snapshot;
            lock (gate)
            {
                snapshot = buffer.ToString();
            }

            if (snapshot.Contains(expectedToken, StringComparison.Ordinal))
            {
                return snapshot;
            }

            await Task.Delay(40);
        }

        lock (gate)
        {
            return buffer.ToString();
        }
    }

    private static async Task<byte[]> ReadExactAsync(Stream stream, int count, CancellationToken ct)
    {
        byte[] buffer = new byte[count];
        int offset = 0;
        while (offset < count)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(offset, count - offset), ct);
            if (n == 0)
            {
                throw new EndOfStreamException();
            }

            offset += n;
        }

        return buffer;
    }

    private static string CreateTempDir(string prefix)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ox-m301-int-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string path)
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
}
