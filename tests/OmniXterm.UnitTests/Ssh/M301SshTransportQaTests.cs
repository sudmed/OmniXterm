using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Sessions.OpenSsh;
using OmniXterm.Protocols.Ssh;
using OmniXterm.Protocols.Ssh.Auth;
using OmniXterm.Protocols.Ssh.Crypto;
using OmniXterm.Protocols.Ssh.KnownHosts;
using OmniXterm.Protocols.Ssh.Pool;
using OmniXterm.Protocols.Ssh.Reconnect;
using OmniXterm.Protocols.Ssh.Transport;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Security;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class M301SshTransportQaTests
{
    [Fact]
    public void SshConnectionPool_ComputeLeaseKey_Normalizes_Host_And_Isolates_Security_Options()
    {
        SshConnectionOptions baseOpt = CreateOptions("  SRV01.Example.Test ", 22, "ops");
        SshConnectionOptions sameHostDifferentCase = CreateOptions("srv01.example.test", 22, "ops");

        Assert.Equal(
            SshConnectionPool.ComputeLeaseKey(baseOpt),
            SshConnectionPool.ComputeLeaseKey(sameHostDifferentCase));

        SshConnectionOptions diffUser = baseOpt with { Username = "admin" };
        SshConnectionOptions diffPort = baseOpt with { Port = 2222 };
        SshConnectionOptions legacyCrypto = baseOpt with { AllowLegacyCrypto = true };
        SshConnectionOptions withAgent = baseOpt with { UseAgent = true };
        SshConnectionOptions withKeyA = baseOpt with { PrivateKeyBytes = Encoding.UTF8.GetBytes("synthetic-key-A") };
        SshConnectionOptions withKeyB = baseOpt with { PrivateKeyBytes = Encoding.UTF8.GetBytes("synthetic-key-B") };
        SshConnectionOptions withProxy = baseOpt with { NetworkProxy = new SshProxyOptions(SshProxyType.Socks5, "192.0.2.1", 1080) };
        SshConnectionOptions withProxyCmd = baseOpt with { ProxyCommand = "ssh -W %h:%p bastion" };
        SshConnectionOptions withJump = baseOpt with { JumpChain = [CreateOptions("192.0.2.2", 22, "jump")] };

        var keys = new HashSet<string>(StringComparer.Ordinal)
        {
            SshConnectionPool.ComputeLeaseKey(baseOpt),
            SshConnectionPool.ComputeLeaseKey(diffUser),
            SshConnectionPool.ComputeLeaseKey(diffPort),
            SshConnectionPool.ComputeLeaseKey(legacyCrypto),
            SshConnectionPool.ComputeLeaseKey(withAgent),
            SshConnectionPool.ComputeLeaseKey(withKeyA),
            SshConnectionPool.ComputeLeaseKey(withKeyB),
            SshConnectionPool.ComputeLeaseKey(withProxy),
            SshConnectionPool.ComputeLeaseKey(withProxyCmd),
            SshConnectionPool.ComputeLeaseKey(withJump),
        };

        Assert.Equal(10, keys.Count);
    }

    [Fact]
    public async Task SshConnectionPool_ValidateJumpChain_Detects_Indirect_Cycles_And_DefaultPort_Aliases()
    {
        await using var pool = new SshConnectionPool();

        // Indirect cycle: hop1 -> hop2 -> hop1
        SshConnectionOptions hop1 = CreateOptions("192.0.2.10", 22, "ops");
        SshConnectionOptions hop2 = CreateOptions("192.0.2.11", 22, "ops");
        SshConnectionOptions hop1AliasPort0 = CreateOptions("192.0.2.10", 0, "ops");
        SshConnectionOptions target = CreateOptions("192.0.2.12", 22, "ops") with
        {
            JumpChain = [hop1, hop2, hop1AliasPort0],
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            pool.AcquireLeaseAsync(
                target,
                _ => Task.FromResult(HostKeyDecision.Reject),
                (_, _, _) => Task.FromResult<string?>(null),
                null,
                forceNewConnection: false,
                CancellationToken.None));

        Assert.Equal(0, pool.ActiveSessionCount);
    }

    [Fact]
    public async Task SshConnectionPool_Concurrent_Failed_Acquires_DoNot_Leak_Or_Deadlock_And_Dispose_Is_Idempotent()
    {
        // Bind and immediately close a loopback port to get a deterministic connection-refused port.
        int closedPort;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            closedPort = ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        await using var pool = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(2));
        SshConnectionOptions unreachable = CreateOptions("127.0.0.1", closedPort, "ops");

        Task[] attempts = Enumerable.Range(0, 6)
            .Select(_ => Assert.ThrowsAnyAsync<Exception>(() =>
                pool.AcquireLeaseAsync(
                    unreachable,
                    _ => Task.FromResult(HostKeyDecision.Reject),
                    (_, _, _) => Task.FromResult<string?>(null),
                    null,
                    forceNewConnection: false,
                    CancellationToken.None)))
            .ToArray();

        await Task.WhenAll(attempts);
        Assert.Equal(0, pool.ActiveSessionCount);

        await pool.DisposeAsync();
        await pool.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            pool.AcquireLeaseAsync(
                unreachable,
                _ => Task.FromResult(HostKeyDecision.Reject),
                (_, _, _) => Task.FromResult<string?>(null),
                null,
                forceNewConnection: false,
                CancellationToken.None));
    }

    [Fact]
    public async Task SshNetTransport_Guards_Disconnected_And_Disposed_Multiplexing_Calls()
    {
        await using var pool = new SshConnectionPool();
        Assert.Throws<ArgumentNullException>(() => new SshNetTransportFactory(null!));

        var factory = new SshNetTransportFactory(pool);
        ISshTransport created = factory.Create();
        ISshMultiplexedTransport transport = Assert.IsAssignableFrom<ISshMultiplexedTransport>(created);

        Assert.False(transport.IsConnected);
        Assert.False(transport.IsRunning);
        Assert.Null(transport.TransportLeaseKey);
        Assert.Equal(0, transport.ActiveLeaseRefCount);

        // X11 and auth-agent hooks must be subscribable on ISshMultiplexedTransport.
        Func<SshChannelOpenContext, Stream, CancellationToken, Task> noopHook = (_, _, _) => Task.CompletedTask;
        transport.X11ChannelOpened += noopHook;
        transport.AgentChannelOpened += noopHook;
        transport.X11ChannelOpened -= noopHook;
        transport.AgentChannelOpened -= noopHook;

        await Assert.ThrowsAsync<InvalidOperationException>(() => transport.StartAsync(80, 24));
        await Assert.ThrowsAsync<IOException>(() => transport.OpenSftpAsync());
        await Assert.ThrowsAsync<IOException>(() => transport.ExecuteCommandAsync("id", TimeSpan.FromSeconds(2)));
        await Assert.ThrowsAsync<IOException>(() => transport.OpenDirectTcpipStreamAsync("192.0.2.5", 80));

        await transport.DisposeAsync();
        await transport.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            transport.ConnectAsync(
                CreateOptions("192.0.2.5", 22, "ops"),
                _ => Task.FromResult(HostKeyDecision.Reject),
                (_, _, _) => Task.FromResult<string?>(null)));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => transport.StartAsync(80, 24));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => transport.OpenSftpAsync());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => transport.ExecuteCommandAsync("id", TimeSpan.FromSeconds(2)));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => transport.OpenDirectTcpipStreamAsync("192.0.2.5", 80));
    }

    [Fact]
    public async Task SshNetTransport_Reconnect_ManualRetryNow_Interrupts_Backoff_And_Exhausts_MaxAttempts()
    {
        await using var pool = new SshConnectionPool();
        // Long 10s initial backoff, maxAttempts=1 -> RetryReconnectNowAsync must interrupt wait immediately.
        var policy = new SshReconnectPolicy(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), maxAttempts: 1);
        await using var transport = new SshNetTransport(pool, policy);

        var reconnectingTcs = new TaskCompletionSource<SshReconnectEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failedTcs = new TaskCompletionSource<SshReconnectEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        int hardDisconnectCount = 0;

        transport.HardDisconnected += _ => Interlocked.Increment(ref hardDisconnectCount);
        transport.ReconnectStateChanged += args =>
        {
            if (args.State == SshReconnectState.Reconnecting)
            {
                reconnectingTcs.TrySetResult(args);
            }
            else if (args.State == SshReconnectState.Failed)
            {
                failedTcs.TrySetResult(args);
            }
        };

        transport.HandleUnexpectedDisconnect("TCP reset");
        SshReconnectEventArgs reconArgs = await reconnectingTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(1, reconArgs.Attempt);
        Assert.Equal(TimeSpan.FromSeconds(10), reconArgs.NextDelay);
        Assert.Equal(1, Volatile.Read(ref hardDisconnectCount));

        // Manual retry interrupts the 10s delay immediately; attempt 1 fails (no options) -> attempt 2 exceeds maxAttempts=1 -> Failed.
        await transport.RetryReconnectNowAsync();
        SshReconnectEventArgs failedArgs = await failedTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(SshReconnectState.Failed, failedArgs.State);
    }

    [Fact]
    public async Task SshNetTransport_Intentional_Terminate_Suppresses_HardDisconnect_And_Reconnect()
    {
        await using var pool = new SshConnectionPool();
        var policy = new SshReconnectPolicy(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), maxAttempts: 3);
        await using var transport = new SshNetTransport(pool, policy);

        int hardDisconnectCount = 0;
        int exitedCount = 0;
        var states = new List<SshReconnectState>();

        transport.HardDisconnected += _ => Interlocked.Increment(ref hardDisconnectCount);
        transport.Exited += _ => Interlocked.Increment(ref exitedCount);
        transport.ReconnectStateChanged += args => states.Add(args.State);

        await transport.TerminateAsync();
        transport.HandleUnexpectedDisconnect("Late socket close after terminate");

        Assert.Equal(0, hardDisconnectCount);
        Assert.Equal(1, exitedCount);
        Assert.Empty(states);
    }

    [Fact]
    public void SshCryptoPolicy_AllowLegacyCrypto_Prioritizes_Modern_Before_Legacy_Algorithms()
    {
        var info = new ConnectionInfo("192.0.2.20", 22, "ops", new NoneAuthenticationMethod("ops"));
        SshCryptoPolicy.Apply(info, allowLegacyCrypto: true);

        List<string> kexOrder = info.KeyExchangeAlgorithms.Keys.ToList();
        List<string> hostKeyOrder = info.HostKeyAlgorithms.Keys.ToList();
        List<string> cipherOrder = info.Encryptions.Keys.ToList();
        List<string> hmacOrder = info.HmacAlgorithms.Keys.ToList();

        Assert.True(kexOrder.IndexOf("curve25519-sha256") < kexOrder.IndexOf("diffie-hellman-group14-sha1"));
        Assert.True(hostKeyOrder.IndexOf("ssh-ed25519") < hostKeyOrder.IndexOf("ssh-rsa"));
        Assert.True(cipherOrder.IndexOf("chacha20-poly1305@openssh.com") < cipherOrder.IndexOf("aes128-cbc"));
        Assert.True(cipherOrder.IndexOf("aes256-gcm@openssh.com") < cipherOrder.IndexOf("3des-cbc"));
        Assert.True(hmacOrder.IndexOf("hmac-sha2-256-etm@openssh.com") < hmacOrder.IndexOf("hmac-sha1"));
    }

    [Theory]
    [InlineData("192.0.2.1", 22, 20)]
    [InlineData("short.test", 2222, 20)]
    [InlineData("a-fifty-five-byte-hostname-for-sha1-padding-edge.test", 22, 20)]
    [InlineData("a-fifty-six-byte-hostname-for-sha1-padding-boundary.test", 22, 20)]
    [InlineData("long-salt-and-long-hostname-crossing-64-byte-hmac-block-boundary.example.test", 2200, 80)]
    public void KnownHostsHostMatcher_HashedEntries_Match_System_HmacSha1_Across_Block_Boundaries(
        string host,
        int port,
        int saltLength)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(saltLength);
        string canonical = KnownHostsHostMatcher.FormatCanonicalHost(host, port);
        byte[] expectedMac = HMACSHA1.HashData(salt, Encoding.UTF8.GetBytes(canonical));
        string hashedEntry = $"|1|{Convert.ToBase64String(salt)}|{Convert.ToBase64String(expectedMac)}";

        Assert.True(KnownHostsHostMatcher.MatchesPatternList(hashedEntry, host, port));
        Assert.False(KnownHostsHostMatcher.MatchesPatternList(hashedEntry, host, port == 22 ? 2222 : 22));
    }

    [Fact]
    public async Task KnownHostsStore_Handles_RsaSha2_Normalization_Comments_CertAuthority_Wildcards_And_Dedup()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ox-kh-qa-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string khPath = Path.Combine(tempDir, "known_hosts");
            byte[] rsaBlob = Encoding.UTF8.GetBytes("synthetic-rsa-host-key-blob");
            byte[] otherRsaBlob = Encoding.UTF8.GetBytes("different-rsa-host-key-blob");
            byte[] caBlob = Encoding.UTF8.GetBytes("synthetic-ca-key-blob");

            await File.WriteAllTextAsync(
                khPath,
                string.Join(
                    '\n',
                    "# comment line should be ignored",
                    string.Empty,
                    "malformed-line-without-key",
                    "192.0.2.30 ssh-ed25519 !!!invalid-base64!!!",
                    $"@cert-authority *.example.test ssh-ed25519 {Convert.ToBase64String(caBlob)}",
                    $"192.0.2.31,app?.example.test ssh-rsa {Convert.ToBase64String(rsaBlob)}",
                    string.Empty));

            var store = new KnownHostsStore(khPath);

            // rsa-sha2-512 / rsa-sha2-256 normalize to ssh-rsa when key blob matches
            KnownHostCheckResult rsa512 = await store.VerifyAsync("192.0.2.31", 22, "rsa-sha2-512", rsaBlob);
            Assert.Equal(KnownHostStatus.Matched, rsa512.Status);

            KnownHostCheckResult rsa256Wildcard = await store.VerifyAsync("app7.example.test", 22, "rsa-sha2-256", rsaBlob);
            Assert.Equal(KnownHostStatus.Matched, rsa256Wildcard.Status);

            // Different RSA key triggers MITM mismatch
            KnownHostCheckResult rsaMismatch = await store.VerifyAsync("192.0.2.31", 22, "rsa-sha2-512", otherRsaBlob);
            Assert.Equal(KnownHostStatus.Mismatch, rsaMismatch.Status);
            Assert.Equal(KnownHostsStore.ComputeSha256Fingerprint(rsaBlob), rsaMismatch.ExpectedFingerprint);

            // @cert-authority does not cause false mismatch for unrelated host in *.example.test
            KnownHostCheckResult unknownHost = await store.VerifyAsync("new-host.example.test", 22, "ssh-ed25519", otherRsaBlob);
            Assert.Equal(KnownHostStatus.Unknown, unknownHost.Status);

            // Saving same host key twice does not duplicate the entry
            byte[] edKey = Encoding.UTF8.GetBytes("synthetic-ed25519-key");
            await store.SaveHostKeyAsync("192.0.2.32", 2222, "ssh-ed25519", edKey);
            await store.SaveHostKeyAsync("192.0.2.32", 2222, "ssh-ed25519", edKey);
            string[] savedLines = await File.ReadAllLinesAsync(khPath);
            Assert.Equal(1, savedLines.Count(l => l.StartsWith("[192.0.2.32]:2222 ssh-ed25519 ", StringComparison.Ordinal)));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void SshAuthenticationBuilder_MultiPrompt_And_EchoedPrompt_And_UserCancel_Behaviors()
    {
        var receivedPrompts = new List<(string Title, string Prompt, bool IsEchoed)>();
        SshConnectionOptions options = CreateOptions("192.0.2.40", 22, "ops") with
        {
            Password = "stored-password-test-only",
        };

        using SshAuthenticationBundle bundle = SshAuthenticationBuilder.Build(
            options,
            (title, prompt, isEchoed) =>
            {
                receivedPrompts.Add((title, prompt, isEchoed));
                return Task.FromResult<string?>($"reply-{receivedPrompts.Count}");
            },
            CancellationToken.None);

        KeyboardInteractiveAuthenticationMethod kbd = Assert.Single(
            bundle.Methods.OfType<KeyboardInteractiveAuthenticationMethod>());
        EventHandler<AuthenticationPromptEventArgs> handler = GetKeyboardInteractiveHandler(kbd);

        // Single ECHOED prompt must NOT auto-consume password.
        var echoedPrompt = new AuthenticationPrompt(1, isEchoed: true, "Token label: ");
        handler(kbd, new AuthenticationPromptEventArgs("ops", "Hardware Token", "en-US", [echoedPrompt]));
        Assert.Equal("reply-1", echoedPrompt.Response);
        Assert.Single(receivedPrompts);
        Assert.True(receivedPrompts[0].IsEchoed);

        // Multi-prompt TOTP/2FA challenge (2 prompts in one message) must prompt UI for BOTH without swallowing.
        var p1 = new AuthenticationPrompt(2, isEchoed: false, "PIN: ");
        var p2 = new AuthenticationPrompt(3, isEchoed: false, "One-time code: ");
        handler(kbd, new AuthenticationPromptEventArgs("ops", "2FA Verification", "en-US", [p1, p2]));
        Assert.Equal("reply-2", p1.Response);
        Assert.Equal("reply-3", p2.Response);
        Assert.Equal(3, receivedPrompts.Count);
        Assert.Equal("2FA Verification", receivedPrompts[1].Title);

        // User cancelling interactive prompt (returning null) must throw OperationCanceledException.
        using SshAuthenticationBundle cancelBundle = SshAuthenticationBuilder.Build(
            CreateOptions("192.0.2.40", 22, "ops"),
            (_, _, _) => Task.FromResult<string?>(null),
            CancellationToken.None);
        KeyboardInteractiveAuthenticationMethod cancelKbd = Assert.Single(
            cancelBundle.Methods.OfType<KeyboardInteractiveAuthenticationMethod>());
        EventHandler<AuthenticationPromptEventArgs> cancelHandler = GetKeyboardInteractiveHandler(cancelKbd);

        var cancelPrompt = new AuthenticationPrompt(1, isEchoed: false, "OTP: ");
        Assert.Throws<OperationCanceledException>(() =>
            cancelHandler(cancelKbd, new AuthenticationPromptEventArgs("ops", string.Empty, "en-US", [cancelPrompt])));
    }

    [Fact]
    public async Task SshConnectionPool_Routes_NetworkProxy_To_First_ProxyJump_Hop_With_Remote_Dns()
    {
        using var socks5Listener = new TcpListener(IPAddress.Loopback, 0);
        socks5Listener.Start();
        int proxyPort = ((IPEndPoint)socks5Listener.LocalEndpoint).Port;

        byte capturedAtyp = 0;
        string capturedDomain = string.Empty;
        ushort capturedPort = 0;

        Task mockSocks5Task = Task.Run(async () =>
        {
            using TcpClient accepted = await socks5Listener.AcceptTcpClientAsync();
            await using NetworkStream stream = accepted.GetStream();

            byte[] greeting = await ReadExactAsync(stream, 3);
            Assert.Equal(0x05, greeting[0]);
            await stream.WriteAsync(new byte[] { 0x05, 0x00 });

            byte[] reqHdr = await ReadExactAsync(stream, 4);
            capturedAtyp = reqHdr[3];
            int domainLen = (await ReadExactAsync(stream, 1))[0];
            capturedDomain = Encoding.UTF8.GetString(await ReadExactAsync(stream, domainLen));
            capturedPort = BinaryPrimitives.ReadUInt16BigEndian(await ReadExactAsync(stream, 2));

            // Reply with connection refused (0x05) so AcquireLeaseAsync terminates immediately after proving hop routing.
            await stream.WriteAsync(new byte[] { 0x05, 0x05, 0x00, 0x01, 0, 0, 0, 0, 0, 0 });
        });

        await using var pool = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(5));
        SshConnectionOptions hop1 = CreateOptions("first-jump-hop.invalid", 2223, "bastion-user");
        SshConnectionOptions hop2 = CreateOptions("second-jump-hop.invalid", 2224, "mid-user");
        SshConnectionOptions target = CreateOptions("final-target.invalid", 22, "app-user") with
        {
            JumpChain = [hop1, hop2],
            NetworkProxy = new SshProxyOptions(
                SshProxyType.Socks5,
                "127.0.0.1",
                proxyPort,
                RemoteDnsResolution: true),
        };

        await Assert.ThrowsAnyAsync<Exception>(() =>
            pool.AcquireLeaseAsync(
                target,
                _ => Task.FromResult(HostKeyDecision.Reject),
                (_, _, _) => Task.FromResult<string?>(null),
                null,
                forceNewConnection: false,
                CancellationToken.None));

        await mockSocks5Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal((byte)0x03, capturedAtyp);
        Assert.Equal("first-jump-hop.invalid", capturedDomain);
        Assert.Equal((ushort)2223, capturedPort);
        Assert.Equal(0, pool.ActiveSessionCount);
    }

    [Fact]
    public async Task SshProxyConnector_Rejects_Proxy_Auth_Failure_And_Http_Non2xx()
    {
        // SOCKS5 auth failure -> UnauthorizedAccessException
        using (var listener = new TcpListener(IPAddress.Loopback, 0))
        {
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Task server = Task.Run(async () =>
            {
                using TcpClient client = await listener.AcceptTcpClientAsync();
                await using NetworkStream s = client.GetStream();
                _ = await ReadExactAsync(s, 4);
                await s.WriteAsync(new byte[] { 0x05, 0x02 });
                byte[] hdr = await ReadExactAsync(s, 2);
                _ = await ReadExactAsync(s, hdr[1]);
                byte[] plen = await ReadExactAsync(s, 1);
                _ = await ReadExactAsync(s, plen[0]);
                await s.WriteAsync(new byte[] { 0x01, 0xFF }); // auth failure
            });

            var proxy = new SshProxyOptions(SshProxyType.Socks5, "127.0.0.1", port, "u", "bad");
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                SshProxyConnector.ConnectThroughProxyAsync(proxy, "target.invalid", 22, TimeSpan.FromSeconds(5), CancellationToken.None));
            await server;
        }

        // HTTP CONNECT 407 -> IOException
        using (var listener = new TcpListener(IPAddress.Loopback, 0))
        {
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Task server = Task.Run(async () =>
            {
                using TcpClient client = await listener.AcceptTcpClientAsync();
                await using NetworkStream s = client.GetStream();
                byte[] buf = new byte[512];
                _ = await s.ReadAsync(buf);
                await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 407 Proxy Authentication Required\r\n\r\n"));
            });

            var proxy = new SshProxyOptions(SshProxyType.HttpConnect, "127.0.0.1", port);
            await Assert.ThrowsAsync<IOException>(() =>
                SshProxyConnector.ConnectThroughProxyAsync(proxy, "target.invalid", 22, TimeSpan.FromSeconds(5), CancellationToken.None));
            await server;
        }
    }

    [Fact]
    public async Task ProxyCommand_HashChange_RePrompts_Consent_And_MatchExec_Is_Never_Executed()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ox-pc-qa-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var trustStore = new LocalTrustProxyCommandStore(Path.Combine(tempDir, "local-trust.json"));
            const string originalCmd = "ssh -W %h:%p bastion-a";
            const string modifiedCmd = "ssh -W %h:%p bastion-b";

            await trustStore.TrustAsync(originalCmd, "target-a");
            Assert.True(await trustStore.IsTrustedAsync(originalCmd));
            Assert.False(await trustStore.IsTrustedAsync(modifiedCmd));

            SshProxyCommandConsentChallenge? seenChallenge = null;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                ProxyCommandSession.StartAsync(
                    modifiedCmd,
                    "192.0.2.50",
                    22,
                    "ops",
                    trustStore,
                    challenge =>
                    {
                        seenChallenge = challenge;
                        return Task.FromResult(false);
                    },
                    CancellationToken.None));

            Assert.NotNull(seenChallenge);
            Assert.Equal(modifiedCmd, seenChallenge!.CommandTemplate);
            Assert.Equal(trustStore.ComputeCommandHash(modifiedCmd), seenChallenge.Sha256Hash);

            // SplitCommandLine handles quoted paths and arguments cleanly
            (string exe, List<string> args) = ProxyCommandSession.SplitCommandLine("\"C:\\Program Files\\Tool\\ncat.exe\" --proxy '192.0.2.1:8080' 192.0.2.50 22");
            Assert.Equal("C:\\Program Files\\Tool\\ncat.exe", exe);
            Assert.Equal(["--proxy", "192.0.2.1:8080", "192.0.2.50", "22"], args);

            // OpenSSH Match exec must NEVER execute
            string canaryFile = Path.Combine(tempDir, "match-exec-canary.txt");
            string sshConfigPath = Path.Combine(tempDir, "ssh_config");
            await File.WriteAllTextAsync(
                sshConfigPath,
                $"Match exec \"cmd /c echo pwned > {canaryFile}\"\n    User evil\nHost safe-host\n    HostName 192.0.2.60\n    User ops\n");

            var parser = new OpenSshConfigParser();
            OpenSshConfigSnapshot parsed = await parser.ParseAsync(sshConfigPath);
            Assert.False(File.Exists(canaryFile), "OpenSSH Match exec MUST NEVER be executed.");
            Assert.Contains(parsed.Warnings, w => w.Message.Contains("Match exec", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void SshAuthenticationBuilder_Supports_Unencrypted_And_PassphraseProtected_PrivateKeys_And_Rejects_Invalid_Keys()
    {
        using RSA rsa = RSA.Create(2048);
        byte[] unencryptedPem = Encoding.ASCII.GetBytes(rsa.ExportPkcs8PrivateKeyPem());
        const string passphrase = "ephemeral-test-passphrase";
        byte[] encryptedPem = Encoding.ASCII.GetBytes(
            rsa.ExportEncryptedPkcs8PrivateKeyPem(
                passphrase,
                new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, iterationCount: 1000)));

        SshConnectionOptions plainKeyOpt = CreateOptions("192.0.2.45", 22, "ops") with
        {
            PrivateKeyBytes = unencryptedPem,
        };
        using (SshAuthenticationBundle bundle = SshAuthenticationBuilder.Build(
            plainKeyOpt,
            (_, _, _) => Task.FromResult<string?>(null),
            CancellationToken.None))
        {
            Assert.Single(bundle.Methods.OfType<PrivateKeyAuthenticationMethod>());
        }

        SshConnectionOptions encKeyOpt = CreateOptions("192.0.2.45", 22, "ops") with
        {
            PrivateKeyBytes = encryptedPem,
            PrivateKeyPassphrase = passphrase,
        };
        using (SshAuthenticationBundle bundle = SshAuthenticationBuilder.Build(
            encKeyOpt,
            (_, _, _) => Task.FromResult<string?>(null),
            CancellationToken.None))
        {
            Assert.Single(bundle.Methods.OfType<PrivateKeyAuthenticationMethod>());
        }

        // Wrong passphrase or garbage bytes must throw without leaking resources.
        SshConnectionOptions badKeyOpt = CreateOptions("192.0.2.45", 22, "ops") with
        {
            PrivateKeyBytes = Encoding.ASCII.GetBytes("not-a-valid-private-key"),
        };
        Assert.ThrowsAny<Exception>(() => SshAuthenticationBuilder.Build(
            badKeyOpt,
            (_, _, _) => Task.FromResult<string?>(null),
            CancellationToken.None));
    }

    [Fact]
    public void SshNetInteropBridge_NonOwningSessionProxy_Matches_SshNet_ISession_ConnectAsync_ReturnType()
    {
        Type? sessionInterface = typeof(SshClient).Assembly.GetType("Renci.SshNet.ISession");
        Assert.NotNull(sessionInterface);

        MethodInfo? connectAsync = sessionInterface!.GetMethod("ConnectAsync");
        Assert.NotNull(connectAsync);
        Assert.Equal(typeof(Task), connectAsync!.ReturnType);
    }

    [Fact]
    public async Task SshHostKeyVerifierAdapter_HardBlocks_Mismatch_And_Revoked_Even_If_Callback_Accepts()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ox-hk-block-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using RSA rsaA = RSA.Create(2048);
            using RSA rsaB = RSA.Create(2048);
            using var keyFileA = new PrivateKeyFile(new MemoryStream(Encoding.ASCII.GetBytes(rsaA.ExportPkcs8PrivateKeyPem())));
            using var keyFileB = new PrivateKeyFile(new MemoryStream(Encoding.ASCII.GetBytes(rsaB.ExportPkcs8PrivateKeyPem())));
            KeyHostAlgorithm hostKeyA = Assert.IsType<KeyHostAlgorithm>(keyFileA.HostKeyAlgorithms.First());
            KeyHostAlgorithm hostKeyB = Assert.IsType<KeyHostAlgorithm>(keyFileB.HostKeyAlgorithms.First());

            string khPath = Path.Combine(tempDir, "known_hosts");
            var store = new KnownHostsStore(khPath);
            await store.SaveHostKeyAsync("192.0.2.88", 2222, hostKeyA.Name, hostKeyA.Data);

            // Mismatch: server presents hostKeyB while known_hosts expects hostKeyA -> hard block even on AcceptOnce / AcceptAndSave.
            foreach (HostKeyDecision permissiveDecision in new[] { HostKeyDecision.AcceptOnce, HostKeyDecision.AcceptAndSave })
            {
                HostKeyChallenge? seen = null;
                var mismatchArgs = new HostKeyEventArgs(hostKeyB) { CanTrust = true };
                SshHostKeyVerifierAdapter.VerifyHostKey(
                    store,
                    "192.0.2.88",
                    2222,
                    mismatchArgs,
                    challenge =>
                    {
                        seen = challenge;
                        return Task.FromResult(permissiveDecision);
                    },
                    CancellationToken.None);

                Assert.False(mismatchArgs.CanTrust);
                Assert.NotNull(seen);
                Assert.True(seen!.IsKeyMismatch);
                Assert.Equal(KnownHostsStore.ComputeSha256Fingerprint(hostKeyA.Data), seen.ExpectedFingerprint);
            }

            // Revoked: @revoked entry for hostKeyA -> hard block even on AcceptAndSave.
            await File.AppendAllTextAsync(
                khPath,
                $"@revoked [192.0.2.88]:2222 {hostKeyA.Name} {Convert.ToBase64String(hostKeyA.Data)}\n");

            HostKeyChallenge? revokedSeen = null;
            var revokedArgs = new HostKeyEventArgs(hostKeyA) { CanTrust = true };
            SshHostKeyVerifierAdapter.VerifyHostKey(
                store,
                "192.0.2.88",
                2222,
                revokedArgs,
                challenge =>
                {
                    revokedSeen = challenge;
                    return Task.FromResult(HostKeyDecision.AcceptAndSave);
                },
                CancellationToken.None);

            Assert.False(revokedArgs.CanTrust);
            Assert.NotNull(revokedSeen);
            Assert.True(revokedSeen!.IsKeyMismatch);
            Assert.Equal("REVOKED", revokedSeen.ExpectedFingerprint);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task KnownHostsStore_Revoked_Overrides_Earlier_Match_And_Oversized_File_Throws_FailClosed()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ox-kh-rev-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string khPath = Path.Combine(tempDir, "known_hosts");
            byte[] keyBlob = Encoding.UTF8.GetBytes("synthetic-ed25519-key-for-revocation-precedence");
            string b64 = Convert.ToBase64String(keyBlob);

            // Trusted entry appears BEFORE @revoked entry; @revoked MUST win.
            await File.WriteAllTextAsync(
                khPath,
                $"192.0.2.89 ssh-ed25519 {b64}\n@revoked 192.0.2.89 ssh-ed25519 {b64}\n");

            var store = new KnownHostsStore(khPath);
            KnownHostCheckResult check = await store.VerifyAsync("192.0.2.89", 22, "ssh-ed25519", keyBlob);
            Assert.Equal(KnownHostStatus.Revoked, check.Status);
            Assert.Equal("REVOKED", check.ExpectedFingerprint);

            // Oversized (>16 MiB) known_hosts MUST throw fail-closed instead of returning Unknown.
            string oversizedPath = Path.Combine(tempDir, "oversized_known_hosts");
            await using (var fs = new FileStream(oversizedPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.SetLength((16L * 1024 * 1024) + 1);
            }

            var oversizedStore = new KnownHostsStore(oversizedPath);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                oversizedStore.VerifyAsync("192.0.2.89", 22, "ssh-ed25519", keyBlob));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ProxyCommandSession_Splits_Argv_Before_Expansion_And_Rejects_Unsafe_Token_Values()
    {
        // Argv splitting MUST happen BEFORE %h/%r expansion so spaces inside a token never inject new arguments.
        System.Diagnostics.ProcessStartInfo psi = ProxyCommandSession.BuildStartInfo(
            "ncat --proxy 192.0.2.1:8080 %h %p %r",
            "host with space",
            2222,
            "user with space");

        Assert.Equal("ncat", psi.FileName);
        Assert.Equal(["--proxy", "192.0.2.1:8080", "host with space", "2222", "user with space"], psi.ArgumentList);

        string[] unsafeValues =
        [
            string.Empty,
            "-oProxyCommand=calc",
            "-v",
            "host name",
            "host\tname",
            "host\"quoted",
            "host'quoted",
            "host\r\ninject",
            "host\0nul",
            "host\u001fctrl",
        ];

        foreach (string unsafeVal in unsafeValues)
        {
            Assert.Throws<ArgumentException>(() => ProxyCommandSession.ValidateTokenValue(unsafeVal, "targetHost"));
            Assert.Throws<ArgumentException>(() => ProxyCommandSession.ValidateTokenValue(unsafeVal, "username"));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("192.0.2.1\r\nX-Injected: 1")]
    [InlineData("192.0.2.1\nHost: evil")]
    [InlineData("192.0.2.1\rHost: evil")]
    [InlineData("192.0.2.1 evil")]
    [InlineData("192.0.2.1\tevil")]
    [InlineData("192.0.2.1\0evil")]
    public void SshProxyHttpConnectHelper_Rejects_Control_And_Whitespace_In_TargetHost(string badTargetHost)
    {
        Assert.Throws<ArgumentException>(() => SshProxyHttpConnectHelper.ValidateHttpConnectTargetHost(badTargetHost));
    }

    [Fact]
    public void ProtocolsSsh_Targets_Pure_Net10_With_Zero_Ui_Or_Native_Dependencies()
    {
        Assembly sshAssembly = typeof(SshNetTransport).Assembly;
        TargetFrameworkAttribute? tfm = sshAssembly.GetCustomAttribute<TargetFrameworkAttribute>();
        Assert.NotNull(tfm);
        Assert.Equal(".NETCoreApp,Version=v10.0", tfm!.FrameworkName);

        AssemblyName[] refs = sshAssembly.GetReferencedAssemblies();
        Assert.DoesNotContain(refs, r => r.Name?.Contains("Avalonia", StringComparison.OrdinalIgnoreCase) == true);
        Assert.DoesNotContain(refs, r => r.Name?.Contains("OmniXterm.UI", StringComparison.OrdinalIgnoreCase) == true);
        Assert.DoesNotContain(refs, r => r.Name?.Contains("Windows", StringComparison.OrdinalIgnoreCase) == true);

        foreach (Type type in sshAssembly.GetTypes())
        {
            foreach (MethodInfo method in type.GetMethods(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                Assert.Null(method.GetCustomAttribute<DllImportAttribute>());
                Assert.Null(method.GetCustomAttribute<LibraryImportAttribute>());
            }
        }
    }

    private static EventHandler<AuthenticationPromptEventArgs> GetKeyboardInteractiveHandler(
        KeyboardInteractiveAuthenticationMethod kbd)
    {
        FieldInfo? eventField = typeof(KeyboardInteractiveAuthenticationMethod)
            .GetField("AuthenticationPrompt", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(eventField);
        var handler = (EventHandler<AuthenticationPromptEventArgs>?)eventField!.GetValue(kbd);
        Assert.NotNull(handler);
        return handler!;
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

    private static SshConnectionOptions CreateOptions(string host, int port, string user) => new(
        Host: host,
        Port: port,
        Username: user,
        Password: null,
        PrivateKeyBytes: null,
        PrivateKeyPassphrase: null,
        UseAgent: false,
        ForwardAgent: false,
        ForwardX11: false,
        X11Display: null,
        AllowLegacyCrypto: false,
        KeepAliveSeconds: 30);
}
