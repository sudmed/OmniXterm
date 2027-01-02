using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;
using OmniXterm.Core.Security;
using OmniXterm.Protocols.Ssh.Agent;
using OmniXterm.Protocols.Ssh.Auth;
using OmniXterm.Protocols.Ssh.Keys;
using OmniXterm.Protocols.Ssh.Pool;
using Org.BouncyCastle.Crypto;
using Renci.SshNet;
using Xunit;
using static OmniXterm.UnitTests.Ssh.M302SshQaTestHelpers;

namespace OmniXterm.UnitTests.Ssh;

public sealed class M302SshVaultAgentAndBridgeQaTests
{
    private readonly SshKeyService _keyService = new();

    [Fact]
    public async Task BuiltInVaultSshAgent_Signs_All_Six_Algorithms_Handles_Lock_Relock_Remove_And_SshAuthBuilder()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"oxt-qa-vault-agent-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using VaultService vault = await CreateTestVaultAsync(tempDir, "QaVaultMaster!42");
            await using var agent = new BuiltInVaultSshAgent(vault);
            await AddAllSixAlgorithmsAsync(agent);

            IReadOnlyList<SshAgentIdentity> identities = await agent.ListIdentitiesAsync();
            Assert.Equal(6, identities.Count);

            byte[] data = Encoding.UTF8.GetBytes("vault-all-six-algorithms-sign-payload");
            await VerifyAllIdentitiesSignAsync(agent, identities, data);
            AssertAuthBuilderWiresAgent(agent);

            SshAgentIdentity edId = identities.First(i => i.Algorithm == "ssh-ed25519");
            await VerifyVaultLockRelockAndRemoveAsync(vault, agent, edId, data, "QaVaultMaster!42");
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task ForwardingBridge_And_CompositeAgent_Return_AgentFailure_On_Deny_And_Respect_Disabled_Agents()
    {
        using GeneratedKeyPair pair = _keyService.Generate(SshKeyAlgorithm.Ed25519, "fwd-deny@192.0.2.30", null);
        SshPublicKeyInfo info = _keyService.InspectPrivateKey(pair.PrivateKeyBytes, null);
        ParsedSshPrivateKey priv = SshKeyService.ParsePrivateKey(pair.PrivateKeyBytes, null);

        await using var pageant = new PageantSshAgent(CreateSigningPageantTransport(info, priv));
        await using var composite = new CompositeSshAgent([pageant]) { RequireForwardingConfirmation = true };

        composite.SetAgentEnabled(SshAgentKind.Pageant, false);
        Assert.False(composite.IsAgentEnabled(SshAgentKind.Pageant));
        Assert.Empty(await composite.ListIdentitiesAsync());
        composite.SetAgentEnabled(SshAgentKind.Pageant, true);
        Assert.Single(await composite.ListIdentitiesAsync());

        await VerifyForwardingBridgeDenyResponseAsync(composite, info);
    }

    [Fact]
    public void SshConnectionPool_ComputeLeaseKey_Isolates_ForwardAgent_True_And_False()
    {
        var baseOpts = new SshConnectionOptions(
            Host: "192.0.2.80",
            Port: 22,
            Username: "ops",
            Password: null,
            PrivateKeyBytes: null,
            PrivateKeyPassphrase: null,
            UseAgent: true,
            ForwardAgent: false,
            ForwardX11: false,
            X11Display: null,
            AllowLegacyCrypto: false,
            KeepAliveSeconds: 30);

        string noForward = SshConnectionPool.ComputeLeaseKey(baseOpts);
        string withForward = SshConnectionPool.ComputeLeaseKey(baseOpts with { ForwardAgent = true });

        Assert.NotEqual(noForward, withForward);
    }

    private static async Task<VaultService> CreateTestVaultAsync(string tempDir, string masterPassword)
    {
        var opts = new VaultOptions(
            Path.Combine(tempDir, "vault.oxv"),
            Argon2MemoryKiB: 16_384,
            Argon2Iterations: 2,
            Argon2Parallelism: 1);
        var vault = new VaultService(opts, new PassthroughDataProtector());
        await vault.CreateAsync(masterPassword.AsMemory());
        return vault;
    }

    private async Task AddAllSixAlgorithmsAsync(BuiltInVaultSshAgent agent)
    {
        SshKeyAlgorithm[] all =
        [
            SshKeyAlgorithm.Ed25519,
            SshKeyAlgorithm.EcdsaP256,
            SshKeyAlgorithm.EcdsaP384,
            SshKeyAlgorithm.EcdsaP521,
            SshKeyAlgorithm.Rsa2048,
            SshKeyAlgorithm.Rsa4096,
        ];
        foreach (SshKeyAlgorithm alg in all)
        {
            using GeneratedKeyPair kp = _keyService.Generate(alg, $"vault-{alg}", null);
            await agent.AddPrivateKeyAsync($"k-{alg}", $"Key {alg}", kp.PrivateKeyBytes.ToArray(), null);
        }
    }

    private static async Task VerifyAllIdentitiesSignAsync(
        BuiltInVaultSshAgent agent,
        IReadOnlyList<SshAgentIdentity> identities,
        byte[] data)
    {
        foreach (SshAgentIdentity id in identities)
        {
            (AsymmetricKeyParameter pubKey, _, _) = SshPublicKeyCodec.ParsePublicKeyBlob(id.PublicKeyBlob.Span);
            uint[] flagsList = id.Algorithm == "ssh-rsa"
                ? [0u, SshAgentWireProtocol.FlagRsaSha256, SshAgentWireProtocol.FlagRsaSha512]
                : [0u];
            foreach (uint flag in flagsList)
            {
                byte[] sig = await agent.SignAsync(new SshAgentSignRequest(id.PublicKeyBlob, data, flag));
                VerifySshSignatureStrict(pubKey, data, sig, id.Algorithm, flag);
            }
        }

        await Assert.ThrowsAnyAsync<Exception>(() =>
            agent.SignAsync(new SshAgentSignRequest(new byte[] { 9, 9, 9, 9 }, data, 0)));
    }

    private static void AssertAuthBuilderWiresAgent(ISshAgent agent)
    {
        var connOpts = new SshConnectionOptions(
            "192.0.2.50", 22, "ops", null, null, null, true, false, false, null, false, 30);
        using SshAuthenticationBundle bundle = SshAuthenticationBuilder.Build(
            connOpts,
            (_, _, _) => Task.FromResult<string?>(null),
            CancellationToken.None,
            agent);
        Assert.Single(bundle.Methods.OfType<PrivateKeyAuthenticationMethod>());
    }

    private static async Task VerifyVaultLockRelockAndRemoveAsync(
        VaultService vault,
        BuiltInVaultSshAgent agent,
        SshAgentIdentity edId,
        byte[] data,
        string masterPassword)
    {
        vault.Lock();
        Assert.False(agent.IsAvailable);
        Assert.Empty(await agent.ListIdentitiesAsync());
        await Assert.ThrowsAnyAsync<Exception>(() =>
            agent.SignAsync(new SshAgentSignRequest(edId.PublicKeyBlob, data, 0)));

        Assert.True(await vault.UnlockAsync(masterPassword.AsMemory()));
        Assert.True(agent.IsAvailable);
        Assert.Equal(6, (await agent.ListIdentitiesAsync()).Count);
        Assert.NotEmpty(await agent.SignAsync(new SshAgentSignRequest(edId.PublicKeyBlob, data, 0)));

        await agent.RemovePrivateKeyAsync("k-Ed25519");
        IReadOnlyList<SshAgentIdentity> afterRemove = await agent.ListIdentitiesAsync();
        Assert.Equal(5, afterRemove.Count);
        Assert.DoesNotContain(afterRemove, i => i.Sha256Fingerprint == edId.Sha256Fingerprint);
    }

    private static ScriptedPageantTransport CreateSigningPageantTransport(SshPublicKeyInfo info, ParsedSshPrivateKey priv) =>
        new(isAvailable: true, req =>
        {
            if (req[0] == SshAgentWireProtocol.SshAgentRequestIdentities)
            {
                return SshAgentWireProtocol.BuildIdentitiesAnswer(
                    [new SshAgentIdentity(info.Algorithm, info.PublicKeyBlob, info.Sha256Fingerprint, "fwd-deny", SshAgentKind.Pageant)]);
            }

            if (req[0] == SshAgentWireProtocol.SshAgentSignRequest)
            {
                (_, byte[] d, uint flags) = SshAgentWireProtocol.ParseSignRequest(req);
                return SshAgentWireProtocol.BuildSignResponse(SshKeySigner.SignToSshWireBlob(priv.PrivateKey, d, flags));
            }

            return SshAgentWireProtocol.BuildFailure();
        });

    private static async Task VerifyForwardingBridgeDenyResponseAsync(CompositeSshAgent composite, SshPublicKeyInfo info)
    {
        using var channelIn = new MemoryStream();
        await SshAgentWireProtocol.WriteFramedMessageAsync(
            channelIn,
            SshAgentWireProtocol.BuildSignRequest(info.PublicKeyBlob, Encoding.UTF8.GetBytes("denied-forwarded-sign"), 0));
        await SshAgentWireProtocol.WriteFramedMessageAsync(channelIn, new byte[] { 99 });
        await SshAgentWireProtocol.WriteFramedMessageAsync(channelIn, SshAgentWireProtocol.BuildRequestIdentities());
        channelIn.Position = 0;

        using var channelOut = new MemoryStream();
        using var duplex = new SplitMemoryStream(channelIn, channelOut);
        await SshAgentForwardingBridge.ServeChannelAsync(composite, duplex, "192.0.2.31", _ => Task.FromResult(false));

        channelOut.Position = 0;
        byte[]? denyResp = await SshAgentWireProtocol.ReadFramedMessageAsync(channelOut);
        Assert.Equal([SshAgentWireProtocol.SshAgentFailure], denyResp!);
        byte[]? unknownResp = await SshAgentWireProtocol.ReadFramedMessageAsync(channelOut);
        Assert.Equal([SshAgentWireProtocol.SshAgentFailure], unknownResp!);
        byte[]? listResp = await SshAgentWireProtocol.ReadFramedMessageAsync(channelOut);
        Assert.Single(SshAgentWireProtocol.ParseIdentitiesAnswer(listResp!, SshAgentKind.Pageant));
    }
}
