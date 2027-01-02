using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh;
using OmniXterm.Protocols.Ssh.Keys;
using OmniXterm.Protocols.Ssh.KnownHosts;
using OmniXterm.Protocols.Ssh.Transfers;
using OmniXterm.Protocols.Ssh.Transport;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;
using Renci.SshNet.Common;
using Xunit;
using static OmniXterm.UnitTests.Ssh.SshProtocolEdgeTestHelpers;

namespace OmniXterm.UnitTests.Ssh;

public sealed class SshProtocolEdgeCoverageTests
{
    [Fact]
    public void OpenSshKeyCipher_SupportsCtrCbcGcmAndRejectsInvalidInputs()
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] kdfOpts = OpenSshKeyCipher.BuildBcryptKdfOptions(salt, rounds: 4);
        byte[] plain = Encoding.ASCII.GetBytes("0123456789ABCDEF0123456789ABCDEF");

        Assert.Equal(plain, OpenSshKeyCipher.DecryptSection("none", "none", [], plain, null, null));
        byte[] ctrEnc = OpenSshKeyCipher.EncryptSection(plain, "pass-ctr", salt, 4);
        Assert.Equal(plain, OpenSshKeyCipher.DecryptSection("aes256-ctr", "bcrypt", kdfOpts, ctrEnc, null, "pass-ctr"));

        byte[] cbcEnc = EncryptAesCbc(plain, salt, "pass-cbc");
        Assert.Equal(plain, OpenSshKeyCipher.DecryptSection("aes256-cbc", "bcrypt", kdfOpts, cbcEnc, null, "pass-cbc"));

        (byte[] gcmCipher, byte[] gcmTag) = EncryptAesGcm(plain, salt, "pass-gcm");
        Assert.Equal(plain, OpenSshKeyCipher.DecryptSection("aes256-gcm@openssh.com", "bcrypt", kdfOpts, gcmCipher, gcmTag, "pass-gcm"));
        Assert.Throws<CryptographicException>(() =>
            OpenSshKeyCipher.DecryptSection("aes256-gcm@openssh.com", "bcrypt", kdfOpts, gcmCipher, gcmTag, "wrong-pass"));
        Assert.Throws<FormatException>(() =>
            OpenSshKeyCipher.DecryptSection("aes256-gcm@openssh.com", "bcrypt", kdfOpts, gcmCipher, null, "pass-gcm"));

        string armor = OpenSshKeyCipher.FormatArmor(plain);
        Assert.Equal(plain, OpenSshKeyCipher.DecodeArmor(armor));
        Assert.Throws<FormatException>(() => OpenSshKeyCipher.DecodeArmor("not-an-openssh-key"));
        Assert.Throws<CryptographicException>(() => OpenSshKeyCipher.DecryptSection("aes256-ctr", "bcrypt", kdfOpts, ctrEnc, null, null));
        Assert.Throws<NotSupportedException>(() => OpenSshKeyCipher.DecryptSection("aes256-ctr", "scrypt", kdfOpts, ctrEnc, null, "pw"));
        Assert.Throws<NotSupportedException>(() => OpenSshKeyCipher.DecryptSection("unknown-cipher", "bcrypt", kdfOpts, ctrEnc, null, "pw"));
        Assert.Throws<FormatException>(() => OpenSshKeyCipher.DecryptSection("aes256-ctr", "bcrypt", kdfOpts, [1, 2, 3], null, "pw"));
    }

    [Fact]
    public async Task SshHostKeyVerifierAdapter_HandlesTofuAcceptOnceAcceptAndSaveRejectAndMatched()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ox-m306-kh-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string khPath = Path.Combine(tempDir, "known_hosts");
            var store = new KnownHostsStore(khPath);
            byte[] keyBlob = Encoding.ASCII.GetBytes("test-ed25519-host-key-blob-001");

            HostKeyEventArgs argsReject = CreateHostKeyEventArgs("ssh-ed25519", keyBlob);
            SshHostKeyVerifierAdapter.VerifyHostKey(store, "srv.local", 22, argsReject, _ => Task.FromResult(HostKeyDecision.Reject), CancellationToken.None);
            Assert.False(argsReject.CanTrust);

            HostKeyEventArgs argsOnce = CreateHostKeyEventArgs("ssh-ed25519", keyBlob);
            SshHostKeyVerifierAdapter.VerifyHostKey(store, "srv.local", 22, argsOnce, _ => Task.FromResult(HostKeyDecision.AcceptOnce), CancellationToken.None);
            Assert.True(argsOnce.CanTrust);
            Assert.False(File.Exists(khPath));

            HostKeyEventArgs argsSave = CreateHostKeyEventArgs("ssh-ed25519", keyBlob);
            SshHostKeyVerifierAdapter.VerifyHostKey(store, "srv.local", 22, argsSave, _ => Task.FromResult(HostKeyDecision.AcceptAndSave), CancellationToken.None);
            Assert.True(argsSave.CanTrust);
            Assert.True(File.Exists(khPath));

            int verifierCalls = 0;
            HostKeyEventArgs argsMatched = CreateHostKeyEventArgs("ssh-ed25519", keyBlob);
            SshHostKeyVerifierAdapter.VerifyHostKey(
                store, "srv.local", 22, argsMatched,
                _ => { verifierCalls++; return Task.FromResult(HostKeyDecision.Reject); },
                CancellationToken.None);
            Assert.True(argsMatched.CanTrust);
            Assert.Equal(0, verifierCalls);
            Assert.Equal(KnownHostStatus.Matched, (await store.VerifyAsync("srv.local", 22, "ssh-ed25519", keyBlob)).Status);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task SocketPairStreamBridge_RelaysBidirectionalDataAndCleansUpOnDispose()
    {
        var duplex = new LoopbackDuplexStream();
        await using SocketPairStreamBridge bridge = await SocketPairStreamBridge.CreateAsync(duplex, disposeStream: true, CancellationToken.None);

        byte[] sent = Encoding.UTF8.GetBytes("hello-bridge-roundtrip");
        await bridge.ClientSocket.SendAsync(sent, SocketFlags.None);

        byte[] recv = new byte[sent.Length];
        int total = 0;
        while (total < recv.Length)
        {
            int n = await bridge.ClientSocket.ReceiveAsync(recv.AsMemory(total), SocketFlags.None);
            Assert.True(n > 0);
            total += n;
        }

        Assert.Equal(sent, recv);
        await bridge.DisposeAsync();
        await bridge.DisposeAsync();
        Assert.True(duplex.Disposed);
    }

    [Fact]
    public void TransferSessionRegistry_AndSshProtocolModule_MetadataWorkCleanly()
    {
        Assert.Equal("OmniXterm.Protocols.Ssh", SshProtocolModule.ModuleName);
        Assert.False(string.IsNullOrWhiteSpace(SshProtocolModule.SshNetAssemblyVersion));
        Assert.NotEmpty(SshProtocolModule.DefaultModernHostKeyAlgorithms);
        Assert.NotEmpty(SshProtocolModule.DefaultModernCiphers);
        Assert.NotEmpty(SshProtocolModule.DefaultModernKexAlgorithms);

        var registry = new TransferSessionRegistry();
        Assert.False(registry.TryGet("missing", out _));
        Assert.Throws<InvalidOperationException>(() => registry.GetRequired("missing"));
        Assert.False(registry.Unregister("missing"));
    }

    [Fact]
    public void ProxyCommandRunner_SplitAndTokenValidation_CoverQuotesAndEdgeCases()
    {
        (string exe, List<string> args) = ProxyCommandSession.SplitCommandLine("\"C:\\Program Files\\tool.exe\" -h 'host name' --port 22");
        Assert.Equal("C:\\Program Files\\tool.exe", exe);
        Assert.Equal(["-h", "host name", "--port", "22"], args);

        (string emptyExe, List<string> emptyArgs) = ProxyCommandSession.SplitCommandLine("   ");
        Assert.Equal(string.Empty, emptyExe);
        Assert.Empty(emptyArgs);

        Assert.Throws<ArgumentException>(() => ProxyCommandSession.ValidateTokenValue(string.Empty, "host"));
        Assert.Throws<ArgumentException>(() => ProxyCommandSession.ValidateTokenValue("-oProxyCommand=bad", "host"));
        Assert.Throws<ArgumentException>(() => ProxyCommandSession.ValidateTokenValue("a;b", "host"));
    }

    [Fact]
    public async Task ProxyCommandSession_StartAndDispose_WithApprovedProcess_RelaysStdoutOverSocket()
    {
        string cmd = OperatingSystem.IsWindows()
            ? "cmd.exe /c echo PC_OK_%h_%p_%r"
            : "/bin/sh -c 'echo PC_OK_%h_%p_%r'";

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            ProxyCommandSession.StartAsync(cmd, "myhost", 2222, "alice", null, _ => Task.FromResult(true), CancellationToken.None));

        var trustStore = new InMemoryTrustStore();
        await using ProxyCommandSession session = await ProxyCommandSession.StartAsync(
            cmd, "myhost", 2222, "alice", trustStore: trustStore, consentCallback: _ => Task.FromResult(true), CancellationToken.None);

        byte[] buf = new byte[128];
        int n = await session.ClientSocket.ReceiveAsync(buf, SocketFlags.None);
        Assert.Contains("PC_OK_myhost_2222_alice", Encoding.UTF8.GetString(buf, 0, n), StringComparison.Ordinal);

        await session.DisposeAsync();
        await session.DisposeAsync();
    }

    [Fact]
    public async Task SshNetTransport_PreConnectAndDisposedGuards_ThrowExpectedExceptions()
    {
        var transport = new SshNetTransport();
        Assert.False(transport.IsConnected);
        Assert.False(transport.IsRunning);
        Assert.Null(transport.ProcessId);
        Assert.Null(transport.ExitCode);
        Assert.Null(transport.TransportLeaseKey);
        Assert.Equal(0, transport.ActiveLeaseRefCount);

        await Assert.ThrowsAsync<InvalidOperationException>(() => transport.StartAsync(80, 24));
        await Assert.ThrowsAsync<IOException>(() => transport.OpenSftpAsync());
        await Assert.ThrowsAsync<IOException>(() => transport.OpenScpAsync());
        await Assert.ThrowsAsync<IOException>(() => transport.ExecuteCommandAsync("id", TimeSpan.FromSeconds(2)));
        await Assert.ThrowsAsync<IOException>(() => transport.OpenDirectTcpipStreamAsync("h", 80));

        await transport.ResizeAsync(100, 30);
        await transport.WriteAsync(Encoding.UTF8.GetBytes("ignored-before-connect"));
        await transport.RetryReconnectNowAsync();
        await transport.CancelReconnectAsync();
        await transport.TerminateAsync();

        await transport.DisposeAsync();
        await transport.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => transport.StartAsync(80, 24));
    }

    [Fact]
    public async Task SshNetTransport_EnterLifecycleGateAndSwapLeaseAsync_DisposesLeaseWhenWaitCancelled()
    {
        await using var transport = new SshNetTransport();
        var lease = new TrackingAsyncDisposable();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            transport.EnterLifecycleGateAndSwapLeaseAsync(lease, _ => Task.FromResult(true), cts.Token));
        Assert.True(lease.Disposed);

        // Verify the lifecycle gate was not leaked or over-released and remains usable.
        var secondLease = new TrackingAsyncDisposable();
        bool swapped = await transport.EnterLifecycleGateAndSwapLeaseAsync(
            secondLease,
            _ => Task.FromResult(true),
            CancellationToken.None);
        Assert.True(swapped);
        Assert.False(secondLease.Disposed);
    }

    private sealed class TrackingAsyncDisposable : IAsyncDisposable
    {
        public bool Disposed { get; private set; }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task SshProxyConnector_HandlesSocks4AndHttpConnectErrorStatuses()
    {
        await AssertProxyRejectsAsync(
            SshProxyType.HttpConnect,
            Encoding.ASCII.GetBytes("HTTP/1.1 407 Proxy Authentication Required\r\n\r\n"),
            "target.example",
            "p");

        await AssertProxyRejectsAsync(
            SshProxyType.Socks4,
            [0x00, 0x5B, 0x00, 0x00, 0, 0, 0, 0],
            "127.0.0.1",
            null);
    }

    private static async Task AssertProxyRejectsAsync(SshProxyType type, byte[] reply, string targetHost, string? password)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task server = Task.Run(async () =>
        {
            using TcpClient c = await listener.AcceptTcpClientAsync();
            await using NetworkStream ns = c.GetStream();
            _ = await ns.ReadAsync(new byte[512]);
            await ns.WriteAsync(reply);
        });

        await Assert.ThrowsAnyAsync<Exception>(() => SshProxyConnector.ConnectThroughProxyAsync(
            new SshProxyOptions(type, "127.0.0.1", port, "u", password),
            targetHost,
            22,
            TimeSpan.FromSeconds(5),
            CancellationToken.None));
        await server;
    }

    private static byte[] EncryptAesCbc(byte[] plain, byte[] salt, string passphrase)
    {
        byte[] derived = OpenSshBcryptPbkdf.DeriveKey(Encoding.UTF8.GetBytes(passphrase), salt, 4, 48);
        var cbc = new CbcBlockCipher(new AesEngine());
        cbc.Init(true, new ParametersWithIV(new KeyParameter(derived[..32]), derived[32..48]));
        byte[] enc = new byte[plain.Length];
        for (int off = 0; off < plain.Length; off += 16)
        {
            cbc.ProcessBlock(plain, off, enc, off);
        }

        return enc;
    }

    private static (byte[] Cipher, byte[] Tag) EncryptAesGcm(byte[] plain, byte[] salt, string passphrase)
    {
        byte[] derived = OpenSshBcryptPbkdf.DeriveKey(Encoding.UTF8.GetBytes(passphrase), salt, 4, 44);
        var gcm = new GcmBlockCipher(new AesEngine());
        gcm.Init(true, new AeadParameters(new KeyParameter(derived[..32]), 128, derived[32..44]));
        byte[] outBuf = new byte[gcm.GetOutputSize(plain.Length)];
        int len = gcm.ProcessBytes(plain, 0, plain.Length, outBuf, 0);
        len += gcm.DoFinal(outBuf, len);
        return (outBuf[..(len - 16)], outBuf[(len - 16)..len]);
    }
}
