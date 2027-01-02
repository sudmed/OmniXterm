using System.IO.Pipes;
using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;
using OmniXterm.Core.Security;
using OmniXterm.Protocols.Ssh.Agent;
using OmniXterm.Protocols.Ssh.Keys;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Math;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class SshAgentBridgeTests
{
    private readonly SshKeyService _keyService = new();

    [Fact]
    public void WireProtocol_RoundTrips_Identities_And_SignRequest_With_RsaSha2Flags()
    {
        using GeneratedKeyPair pair = _keyService.Generate(SshKeyAlgorithm.Ed25519, "wire-test", null);
        SshPublicKeyInfo info = _keyService.InspectPrivateKey(pair.PrivateKeyBytes, null);

        var id = new SshAgentIdentity(info.Algorithm, info.PublicKeyBlob, info.Sha256Fingerprint, "wire-test", SshAgentKind.WindowsOpenSshPipe);
        byte[] answer = SshAgentWireProtocol.BuildIdentitiesAnswer([id]);
        IReadOnlyList<SshAgentIdentity> parsed = SshAgentWireProtocol.ParseIdentitiesAnswer(answer, SshAgentKind.WindowsOpenSshPipe);

        SshAgentIdentity roundTripped = Assert.Single(parsed);
        Assert.Equal("ssh-ed25519", roundTripped.Algorithm);
        Assert.Equal(info.Sha256Fingerprint, roundTripped.Sha256Fingerprint);
        Assert.Equal("wire-test", roundTripped.Comment);

        byte[] challenge = Encoding.UTF8.GetBytes("ssh-session-challenge-data");
        byte[] signReq = SshAgentWireProtocol.BuildSignRequest(info.PublicKeyBlob, challenge, SshAgentWireProtocol.FlagRsaSha512);
        (byte[] keyBlob, byte[] data, uint flags) = SshAgentWireProtocol.ParseSignRequest(signReq);
        Assert.Equal(info.PublicKeyBlob, keyBlob);
        Assert.Equal(challenge, data);
        Assert.Equal(SshAgentWireProtocol.FlagRsaSha512, flags);
    }

    [Fact]
    public async Task OpenSshPipeAgent_Communicates_With_Mock_NamedPipe_Server()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string pipeName = $"omnixterm-test-agent-{Guid.NewGuid():N}";
        using GeneratedKeyPair pair = _keyService.Generate(SshKeyAlgorithm.Ed25519, "pipe-key", null);
        SshPublicKeyInfo info = _keyService.InspectPrivateKey(pair.PrivateKeyBytes, null);
        ParsedSshPrivateKey parsedPriv = SshKeyService.ParsePrivateKey(pair.PrivateKeyBytes, null);

        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Task serverTask = RunMockPipeAgentServerAsync(pipeName, info, parsedPriv, expectedRequests: 2, serverCts.Token);

        await using var pipeAgent = new OpenSshPipeAgent(pipeName, ".", connectTimeoutMs: 3000);
        await Task.Delay(50);
        Assert.True(pipeAgent.IsAvailable);

        IReadOnlyList<SshAgentIdentity> identities = await pipeAgent.ListIdentitiesAsync(serverCts.Token);
        SshAgentIdentity found = Assert.Single(identities);
        Assert.Equal(info.Sha256Fingerprint, found.Sha256Fingerprint);
        Assert.Equal(SshAgentKind.WindowsOpenSshPipe, found.SourceKind);

        byte[] dataToSign = Encoding.UTF8.GetBytes("named-pipe-sign-challenge");
        byte[] sigBlob = await pipeAgent.SignAsync(
            new SshAgentSignRequest(info.PublicKeyBlob, dataToSign, Flags: 0),
            ct: serverCts.Token);

        VerifySshSignature(parsedPriv.PublicKey, dataToSign, sigBlob);
        await serverTask;
    }

    [Fact]
    public async Task PageantSshAgent_Uses_IPageantTransport_And_Enforces_Forwarding_Confirmation()
    {
        using GeneratedKeyPair pair = _keyService.Generate(SshKeyAlgorithm.Ed25519, "pageant-key", null);
        SshPublicKeyInfo info = _keyService.InspectPrivateKey(pair.PrivateKeyBytes, null);
        ParsedSshPrivateKey parsedPriv = SshKeyService.ParsePrivateKey(pair.PrivateKeyBytes, null);

        var fakeTransport = new FakePageantTransport(info, parsedPriv);
        await using var pageantAgent = new PageantSshAgent(fakeTransport);

        Assert.True(pageantAgent.IsAvailable);
        IReadOnlyList<SshAgentIdentity> identities = await pageantAgent.ListIdentitiesAsync();
        SshAgentIdentity id = Assert.Single(identities);
        Assert.Equal(SshAgentKind.Pageant, id.SourceKind);

        var forwardedReq = new SshAgentSignRequest(
            info.PublicKeyBlob,
            Encoding.UTF8.GetBytes("forwarded-data"),
            Flags: 0,
            TargetHost: "bastion.internal",
            IsForwardedRequest: true);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            pageantAgent.SignAsync(forwardedReq, _ => Task.FromResult(false)));

        byte[] sig = await pageantAgent.SignAsync(forwardedReq, _ => Task.FromResult(true));
        VerifySshSignature(parsedPriv.PublicKey, forwardedReq.DataToSign.Span, sig);
    }

    [Fact]
    public async Task BuiltInVaultSshAgent_Signs_All_Algorithms_Respects_Lock_And_Forwarding_Confirmation()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"oxt-agent-vault-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var vaultOpts = new VaultOptions(
                Path.Combine(tempDir, "vault.oxv"),
                Argon2MemoryKiB: 16_384,
                Argon2Iterations: 2,
                Argon2Parallelism: 1);
            using var vault = new VaultService(vaultOpts, new PassthroughDataProtector());
            await vault.CreateAsync("MasterPass!123".AsMemory());

            await using var agent = new BuiltInVaultSshAgent(vault);
            Assert.True(agent.IsAvailable);

            using GeneratedKeyPair edPair = _keyService.Generate(SshKeyAlgorithm.Ed25519, "vault-ed", "ed-pass");
            using GeneratedKeyPair ecPair = _keyService.Generate(SshKeyAlgorithm.EcdsaP256, "vault-ec", null);
            using GeneratedKeyPair rsaPair = _keyService.Generate(SshKeyAlgorithm.Rsa2048, "vault-rsa", null);

            await agent.AddPrivateKeyAsync("k-ed", "Vault Ed25519", edPair.PrivateKeyBytes.ToArray(), "ed-pass");
            await agent.AddPrivateKeyAsync("k-ec", "Vault ECDSA", ecPair.PrivateKeyBytes.ToArray(), null);
            await agent.AddPrivateKeyAsync("k-rsa", "Vault RSA", rsaPair.PrivateKeyBytes.ToArray(), null);

            IReadOnlyList<SshAgentIdentity> identities = await agent.ListIdentitiesAsync();
            Assert.Equal(3, identities.Count);

            byte[] payload = Encoding.UTF8.GetBytes("vault-agent-challenge-payload");
            foreach (SshAgentIdentity id in identities)
            {
                uint flags = id.Algorithm == "ssh-rsa" ? SshAgentWireProtocol.FlagRsaSha512 : 0;
                byte[] sig = await agent.SignAsync(new SshAgentSignRequest(id.PublicKeyBlob, payload, flags));
                (AsymmetricKeyParameter pubKey, _, _) = SshPublicKeyCodec.ParsePublicKeyBlob(id.PublicKeyBlob.Span);
                VerifySshSignature(pubKey, payload, sig);
            }

            // Forwarded sign request without confirmation callback must be rejected.
            SshAgentIdentity edId = identities.First(i => i.Algorithm == "ssh-ed25519");
            var fwdReq = new SshAgentSignRequest(edId.PublicKeyBlob, payload, 0, "prod-hop", IsForwardedRequest: true);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => agent.SignAsync(fwdReq));

            // Forwarded sign request with denied callback must be rejected.
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                agent.SignAsync(fwdReq, _ => Task.FromResult(false)));

            // Approved forwarded sign request succeeds.
            byte[] approvedSig = await agent.SignAsync(fwdReq, r => Task.FromResult(r.TargetHost == "prod-hop"));
            Assert.NotEmpty(approvedSig);

            // Locking Vault immediately disables built-in agent and refuses sign requests.
            vault.Lock();
            Assert.False(agent.IsAvailable);
            Assert.Empty(await agent.ListIdentitiesAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                agent.SignAsync(new SshAgentSignRequest(edId.PublicKeyBlob, payload, 0)));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task CompositeAgent_And_ForwardingBridge_Serve_EndToEnd_Agent_Channel()
    {
        using GeneratedKeyPair pair = _keyService.Generate(SshKeyAlgorithm.Ed25519, "bridge-key", null);
        SshPublicKeyInfo info = _keyService.InspectPrivateKey(pair.PrivateKeyBytes, null);
        ParsedSshPrivateKey parsedPriv = SshKeyService.ParsePrivateKey(pair.PrivateKeyBytes, null);

        await using var pageant = new PageantSshAgent(new FakePageantTransport(info, parsedPriv));
        await using var composite = new CompositeSshAgent([pageant]) { RequireForwardingConfirmation = true };

        // Write two requests into a client-to-server memory stream: REQUEST_IDENTITIES then SIGN_REQUEST.
        using var channelIn = new MemoryStream();
        await SshAgentWireProtocol.WriteFramedMessageAsync(channelIn, SshAgentWireProtocol.BuildRequestIdentities());
        byte[] challenge = Encoding.UTF8.GetBytes("forwarded-channel-challenge");
        await SshAgentWireProtocol.WriteFramedMessageAsync(
            channelIn,
            SshAgentWireProtocol.BuildSignRequest(info.PublicKeyBlob, challenge, 0));
        channelIn.Position = 0;

        using var channelOut = new MemoryStream();
        using var duplex = new SplitMemoryStream(channelIn, channelOut);

        bool confirmPrompted = false;
        await SshAgentForwardingBridge.ServeChannelAsync(
            composite,
            duplex,
            "jump.internal",
            req =>
            {
                confirmPrompted = req.IsForwardedRequest && req.TargetHost == "jump.internal";
                return Task.FromResult(true);
            });

        Assert.True(confirmPrompted);
        channelOut.Position = 0;
        byte[]? idResp = await SshAgentWireProtocol.ReadFramedMessageAsync(channelOut);
        Assert.NotNull(idResp);
        IReadOnlyList<SshAgentIdentity> listed = SshAgentWireProtocol.ParseIdentitiesAnswer(idResp!, SshAgentKind.BuiltInVault);
        Assert.Single(listed);

        byte[]? signResp = await SshAgentWireProtocol.ReadFramedMessageAsync(channelOut);
        Assert.NotNull(signResp);
        byte[] sigBlob = SshAgentWireProtocol.ParseSignResponse(signResp!);
        VerifySshSignature(parsedPriv.PublicKey, challenge, sigBlob);
    }

    private static async Task RunMockPipeAgentServerAsync(
        string pipeName,
        SshPublicKeyInfo info,
        ParsedSshPrivateKey priv,
        int expectedRequests,
        CancellationToken ct)
    {
        for (int i = 0; i < expectedRequests; i++)
        {
            await using var server = new NamedPipeServerStream(
                pipeName,
                PipeDirection.InOut,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous);

            await server.WaitForConnectionAsync(ct);
            byte[]? req = await SshAgentWireProtocol.ReadFramedMessageAsync(server, ct);
            Assert.NotNull(req);

            byte[] resp = req![0] switch
            {
                SshAgentWireProtocol.SshAgentRequestIdentities =>
                    SshAgentWireProtocol.BuildIdentitiesAnswer(
                        [new SshAgentIdentity(info.Algorithm, info.PublicKeyBlob, info.Sha256Fingerprint, "pipe-key", SshAgentKind.WindowsOpenSshPipe)]),
                SshAgentWireProtocol.SshAgentSignRequest =>
                    BuildSignResp(req, priv),
                _ => SshAgentWireProtocol.BuildFailure(),
            };

            await SshAgentWireProtocol.WriteFramedMessageAsync(server, resp, ct);
        }
    }

    private static byte[] BuildSignResp(byte[] req, ParsedSshPrivateKey priv)
    {
        (_, byte[] data, uint flags) = SshAgentWireProtocol.ParseSignRequest(req);
        byte[] sig = SshKeySigner.SignToSshWireBlob(priv.PrivateKey, data, flags);
        return SshAgentWireProtocol.BuildSignResponse(sig);
    }

    private static void VerifySshSignature(AsymmetricKeyParameter publicKey, ReadOnlySpan<byte> data, byte[] signatureBlob)
    {
        var reader = new SshWireReader(signatureBlob);
        string sigAlg = reader.ReadUtf8String();
        byte[] rawSig = reader.ReadStringBytes();
        byte[] payload = data.ToArray();

        switch (publicKey)
        {
            case Ed25519PublicKeyParameters ed:
                Assert.Equal("ssh-ed25519", sigAlg);
                var edVerifier = new Ed25519Signer();
                edVerifier.Init(forSigning: false, ed);
                edVerifier.BlockUpdate(payload, 0, payload.Length);
                Assert.True(edVerifier.VerifySignature(rawSig));
                break;

            case ECPublicKeyParameters ec:
                var rsReader = new SshWireReader(rawSig);
                BigInteger r = rsReader.ReadMpint();
                BigInteger s = rsReader.ReadMpint();
                var sha256 = new Sha256Digest();
                sha256.BlockUpdate(payload, 0, payload.Length);
                byte[] hash = new byte[sha256.GetDigestSize()];
                sha256.DoFinal(hash, 0);
                var ecdsa = new ECDsaSigner();
                ecdsa.Init(forSigning: false, ec);
                Assert.True(ecdsa.VerifySignature(hash, r, s));
                break;

            case RsaKeyParameters rsa:
                IDigest digest = sigAlg switch
                {
                    "rsa-sha2-512" => new Sha512Digest(),
                    "rsa-sha2-256" => new Sha256Digest(),
                    _ => new Sha1Digest(),
                };
                var rsaVerifier = new RsaDigestSigner(digest);
                rsaVerifier.Init(forSigning: false, rsa);
                rsaVerifier.BlockUpdate(payload, 0, payload.Length);
                Assert.True(rsaVerifier.VerifySignature(rawSig));
                break;

            default:
                throw new NotSupportedException($"Unexpected public key type {publicKey.GetType().Name}");
        }
    }

    private sealed class FakePageantTransport(SshPublicKeyInfo info, ParsedSshPrivateKey priv) : IPageantTransport
    {
        public bool IsAvailable => true;

        public Task<byte[]> SendRequestAsync(ReadOnlyMemory<byte> requestPayload, CancellationToken ct = default)
        {
            byte[] req = requestPayload.ToArray();
            byte[] resp = req[0] switch
            {
                SshAgentWireProtocol.SshAgentRequestIdentities =>
                    SshAgentWireProtocol.BuildIdentitiesAnswer(
                        [new SshAgentIdentity(info.Algorithm, info.PublicKeyBlob, info.Sha256Fingerprint, "pageant-key", SshAgentKind.Pageant)]),
                SshAgentWireProtocol.SshAgentSignRequest => BuildSignResp(req, priv),
                _ => SshAgentWireProtocol.BuildFailure(),
            };
            return Task.FromResult(resp);
        }
    }

    private sealed class PassthroughDataProtector : IDataProtector
    {
        public bool IsSupported => true;
        public byte[] Protect(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> entropy = default) => plaintext.ToArray();
        public byte[] Unprotect(ReadOnlySpan<byte> protectedData, ReadOnlySpan<byte> entropy = default) => protectedData.ToArray();
    }

    private sealed class SplitMemoryStream(Stream input, Stream output) : Stream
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
