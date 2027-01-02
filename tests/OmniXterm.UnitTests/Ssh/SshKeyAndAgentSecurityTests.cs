using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Local.Agent;
using OmniXterm.Protocols.Ssh.Agent;
using OmniXterm.Protocols.Ssh.Keys;
using OmniXterm.Protocols.Ssh.Pool;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Math;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class SshKeyAndAgentSecurityTests
{
    private readonly SshKeyService _keyService = new();

    [Fact]
    public async Task ForwardedSignRequest_Without_ConfirmationCallback_FailsClosed_Across_All_Agents_And_Bridge()
    {
        using GeneratedKeyPair pair = _keyService.Generate(SshKeyAlgorithm.Ed25519, "sec-test", null);
        SshPublicKeyInfo info = _keyService.InspectPrivateKey(pair.PrivateKeyBytes, null);
        ParsedSshPrivateKey parsed = SshKeyService.ParsePrivateKey(pair.PrivateKeyBytes, null);
        var forwardedReq = new SshAgentSignRequest(
            info.PublicKeyBlob,
            Encoding.UTF8.GetBytes("challenge"),
            Flags: 0,
            TargetHost: "bastion.internal",
            IsForwardedRequest: true);

        // 1. PageantSshAgent fails closed
        await using var pageant = new PageantSshAgent(new StubPageantTransport(info, parsed));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            pageant.SignAsync(forwardedReq, confirmationCallback: null));

        // 2. OpenSshPipeAgent fails closed
        await using var pipeAgent = new OpenSshPipeAgent("nonexistent-test-pipe");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            pipeAgent.SignAsync(forwardedReq, confirmationCallback: null));

        // 3. CompositeSshAgent fails closed
        await using var composite = new CompositeSshAgent([pageant]) { RequireForwardingConfirmation = true };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            composite.SignAsync(forwardedReq, confirmationCallback: null));

        // 4. SshAgentForwardingBridge returns SSH_AGENT_FAILURE when confirmationCallback is null
        using var input = new MemoryStream();
        await SshAgentWireProtocol.WriteFramedMessageAsync(
            input,
            SshAgentWireProtocol.BuildSignRequest(info.PublicKeyBlob, forwardedReq.DataToSign.Span, 0));
        input.Position = 0;

        using var output = new MemoryStream();
        using var duplex = new DuplexStream(input, output);
        await SshAgentForwardingBridge.ServeChannelAsync(composite, duplex, "bastion.internal", confirmationCallback: null);

        output.Position = 0;
        byte[]? resp = await SshAgentWireProtocol.ReadFramedMessageAsync(output);
        Assert.NotNull(resp);
        Assert.Equal(SshAgentWireProtocol.SshAgentFailure, resp![0]);
    }

    [Theory]
    [InlineData(524_289, 1, 1)]     // MemoryKiB > 524_288
    [InlineData(4, 1, 1)]           // MemoryKiB < 8
    [InlineData(8192, 65, 1)]       // Passes > 64
    [InlineData(8192, 0, 1)]        // Passes < 1
    [InlineData(8192, 1, 17)]       // Parallelism > 16
    [InlineData(262_144, 17, 1)]    // MemoryKiB * Passes > 4_194_304
    public void PuttyPpkV3_Excessive_Argon2_Parameters_Are_Rejected_Immediately(int memoryKiB, int passes, int parallelism)
    {
        var malicious = new PuttyArgon2Params(
            Argon2Parameters.Argon2id,
            memoryKiB,
            passes,
            parallelism,
            new byte[16]);

        Assert.Throws<FormatException>(() => PuttyPpkCrypto.DerivePpkV3KeyMaterial("pw", malicious));
    }

    [Fact]
    public void OpenSsh_Bcrypt_Excessive_Rounds_And_Oversized_Salt_Are_Rejected_Immediately()
    {
        byte[] pass = Encoding.UTF8.GetBytes("pw");
        byte[] validSalt = new byte[16];
        byte[] hugeSalt = new byte[1025];

        Assert.Throws<FormatException>(() => OpenSshBcryptPbkdf.DeriveKey(pass, validSalt, rounds: 0, keyLength: 48));
        Assert.Throws<FormatException>(() => OpenSshBcryptPbkdf.DeriveKey(pass, validSalt, rounds: 4097, keyLength: 48));
        Assert.Throws<FormatException>(() => OpenSshBcryptPbkdf.DeriveKey(pass, hugeSalt, rounds: 16, keyLength: 48));
        Assert.Throws<FormatException>(() => OpenSshBcryptPbkdf.DeriveKey(pass, [], rounds: 16, keyLength: 48));
    }

    [Fact]
    public void KeyParsers_Reject_Oversized_Input_And_Excessive_Ppk_LineCount()
    {
        byte[] oversized = new byte[SshKeyLimits.MaxPrivateKeyBytes + 1];
        Assert.Throws<FormatException>(() => _keyService.InspectPrivateKey(oversized, null));

        string forgedPpk =
            "PuTTY-User-Key-File-3: ssh-ed25519\n" +
            "Encryption: none\n" +
            "Comment: evil\n" +
            "Public-Lines: 999999\n" +
            "AAAA\n" +
            "Private-Lines: 1\n" +
            "AAAA\n" +
            "Private-MAC: 00\n";

        Assert.Throws<FormatException>(() => _keyService.InspectPrivateKey(Encoding.UTF8.GetBytes(forgedPpk), null));
    }

    [Fact]
    public void Rsa_Invalid_Primes_Throw_FormatException_Not_ArithmeticException()
    {
        Assert.Throws<FormatException>(() =>
            SshKeyLimits.ValidateRsaParameters(
                BigInteger.ValueOf(15),
                BigInteger.ValueOf(65537),
                BigInteger.ValueOf(3),
                BigInteger.One,
                BigInteger.ValueOf(5)));

        Assert.Throws<FormatException>(() =>
            SshKeyLimits.ValidateRsaParameters(
                BigInteger.ValueOf(15),
                BigInteger.ValueOf(65537),
                BigInteger.ValueOf(3),
                BigInteger.ValueOf(3),
                BigInteger.Zero));
    }

    [Fact]
    public void SshLeaseKeyBuilder_Separates_ForwardAgent_True_And_False_Leases()
    {
        var baseOpts = new SshConnectionOptions(
            Host: "prod.internal",
            Port: 22,
            Username: "deploy",
            Password: null,
            PrivateKeyBytes: null,
            PrivateKeyPassphrase: null,
            UseAgent: true,
            ForwardAgent: false,
            ForwardX11: false,
            X11Display: null,
            AllowLegacyCrypto: false,
            KeepAliveSeconds: 30);

        string noForward = SshLeaseKeyBuilder.ComputeLeaseKey(baseOpts);
        string withForward = SshLeaseKeyBuilder.ComputeLeaseKey(baseOpts with { ForwardAgent = true });

        Assert.NotEqual(noForward, withForward);
        Assert.Contains("|fwdagent=0", noForward, StringComparison.Ordinal);
        Assert.Contains("|fwdagent=1", withForward, StringComparison.Ordinal);
    }

    [Fact]
    public void WindowsPageantTransport_MappingName_Contains_Random_Unpredictable_Nonce()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string first = WindowsPageantTransport.BuildRandomMappingName();
        string second = WindowsPageantTransport.BuildRandomMappingName();

        Assert.NotEqual(first, second);
        string[] parts = first.Split('_');
        Assert.Equal(3, parts.Length);
        Assert.Equal(16, parts[2].Length);
    }

    private sealed class StubPageantTransport(SshPublicKeyInfo info, ParsedSshPrivateKey priv) : IPageantTransport
    {
        public bool IsAvailable => true;

        public Task<byte[]> SendRequestAsync(ReadOnlyMemory<byte> requestPayload, CancellationToken ct = default)
        {
            byte[] req = requestPayload.ToArray();
            if (req[0] == SshAgentWireProtocol.SshAgentRequestIdentities)
            {
                return Task.FromResult(SshAgentWireProtocol.BuildIdentitiesAnswer(
                    [new SshAgentIdentity(info.Algorithm, info.PublicKeyBlob, info.Sha256Fingerprint, "stub", SshAgentKind.Pageant)]));
            }

            (_, byte[] data, uint flags) = SshAgentWireProtocol.ParseSignRequest(req);
            byte[] sig = SshKeySigner.SignToSshWireBlob(priv.PrivateKey, data, flags);
            return Task.FromResult(SshAgentWireProtocol.BuildSignResponse(sig));
        }
    }

    private sealed class DuplexStream(Stream input, Stream output) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => input.Length;
        public override long Position { get => input.Position; set => throw new NotSupportedException(); }
        public override void Flush() => output.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => output.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => input.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => input.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => output.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => output.WriteAsync(buffer, cancellationToken);
    }
}
