using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Local.Agent;
using OmniXterm.Protocols.Ssh.Agent;
using OmniXterm.Protocols.Ssh.Keys;
using Xunit;
using static OmniXterm.UnitTests.Ssh.M302SshQaTestHelpers;

namespace OmniXterm.UnitTests.Ssh;

public sealed class M302SshPipeAndPageantQaTests
{
    private readonly SshKeyService _keyService = new();

    [Fact]
    public async Task OpenSshPipeAgent_Handles_UnavailablePipe_And_OversizedFrame_FailClosed()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string nonexistentPipe = $"omnixterm-nonexistent-{Guid.NewGuid():N}";
        await using (var unavailable = new OpenSshPipeAgent(nonexistentPipe, ".", connectTimeoutMs: 150))
        await using (var composite = new CompositeSshAgent([unavailable]))
        {
            Assert.False(unavailable.IsAvailable);
            Assert.False(composite.IsAvailable);
            Assert.Empty(await composite.ListIdentitiesAsync());
            await Assert.ThrowsAnyAsync<Exception>(() => unavailable.ListIdentitiesAsync());
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        string badPipe = $"omnixterm-qa-badframe-{Guid.NewGuid():N}";
        Task badServer = RunOversizedFramePipeServerAsync(badPipe, cts.Token);

        await using (var badAgent = new OpenSshPipeAgent(badPipe, ".", connectTimeoutMs: 3000))
        {
            await Task.Delay(50, cts.Token);
            await Assert.ThrowsAsync<FormatException>(() => badAgent.ListIdentitiesAsync(cts.Token));
        }

        await badServer;
    }

    [Fact]
    public async Task OpenSshPipeAgent_Signs_All_Algorithms_And_Enforces_Forwarded_Deny_Over_NamedPipe()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        List<(SshPublicKeyInfo Info, ParsedSshPrivateKey Priv)> keys = GenerateKeySet(
            SshKeyAlgorithm.Ed25519,
            SshKeyAlgorithm.EcdsaP256,
            SshKeyAlgorithm.EcdsaP384,
            SshKeyAlgorithm.EcdsaP521,
            SshKeyAlgorithm.Rsa2048);

        string pipeName = $"omnixterm-qa-pipe-{Guid.NewGuid():N}";
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Task serverTask = RunMultiKeyPipeServerAsync(pipeName, keys, expectedRequests: 7, cts.Token);

        await using (var pipeAgent = new OpenSshPipeAgent(pipeName, ".", connectTimeoutMs: 3000))
        {
            await Task.Delay(50, cts.Token);
            Assert.True(pipeAgent.IsAvailable);
            Assert.Equal(5, (await pipeAgent.ListIdentitiesAsync(cts.Token)).Count);

            byte[] payload = Encoding.UTF8.GetBytes("multi-alg-pipe-challenge-192.0.2.20");
            foreach ((SshPublicKeyInfo info, ParsedSshPrivateKey priv) in keys)
            {
                uint flags = info.Algorithm == "ssh-rsa" ? SshAgentWireProtocol.FlagRsaSha256 : 0;
                byte[] sig = await pipeAgent.SignAsync(new SshAgentSignRequest(info.PublicKeyBlob, payload, flags), ct: cts.Token);
                VerifySshSignatureStrict(priv.PublicKey, payload, sig, info.Algorithm, flags);
            }

            var deniedReq = new SshAgentSignRequest(keys[0].Info.PublicKeyBlob, payload, 0, "192.0.2.21", IsForwardedRequest: true);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                pipeAgent.SignAsync(deniedReq, _ => Task.FromResult(false), cts.Token));
            await Assert.ThrowsAnyAsync<Exception>(() =>
                pipeAgent.SignAsync(new SshAgentSignRequest(new byte[] { 1, 2, 3, 4 }, payload, 0), ct: cts.Token));
        }

        await serverTask;
    }

    [Fact]
    public async Task PageantAgent_And_WindowsPageantTransport_Handle_Unavailable_Oversized_And_Malformed_Responses()
    {
        await using (var unavailableAgent = new PageantSshAgent(new ScriptedPageantTransport(isAvailable: false, _ => [])))
        {
            Assert.False(unavailableAgent.IsAvailable);
            Assert.Empty(await unavailableAgent.ListIdentitiesAsync());
            await Assert.ThrowsAnyAsync<Exception>(() =>
                unavailableAgent.SignAsync(new SshAgentSignRequest(new byte[] { 1, 2, 3 }, new byte[] { 4, 5 }, 0)));
        }

        await using (var failureAgent = new PageantSshAgent(
            new ScriptedPageantTransport(isAvailable: true, _ => [SshAgentWireProtocol.SshAgentFailure])))
        {
            Assert.Empty(await failureAgent.ListIdentitiesAsync());
        }

        await AssertMalformedPageantListResponsesAsync();
        await AssertMalformedPageantSignResponsesAsync();

        var winTransport = new WindowsPageantTransport();
        await Assert.ThrowsAnyAsync<Exception>(() => winTransport.SendRequestAsync(new byte[10_000]));
        if (!winTransport.IsAvailable)
        {
            await Assert.ThrowsAnyAsync<Exception>(() =>
                winTransport.SendRequestAsync(SshAgentWireProtocol.BuildRequestIdentities()));
        }
    }

    private static async Task RunOversizedFramePipeServerAsync(string pipeName, CancellationToken ct)
    {
        await using var s = new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);
        await s.WaitForConnectionAsync(ct);
        _ = await SshAgentWireProtocol.ReadFramedMessageAsync(s, ct);
        byte[] bogusHeader = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bogusHeader, 0x0100_0000u);
        await s.WriteAsync(bogusHeader, ct);
        await s.FlushAsync(ct);
    }

    private List<(SshPublicKeyInfo Info, ParsedSshPrivateKey Priv)> GenerateKeySet(params SshKeyAlgorithm[] algorithms)
    {
        var keys = new List<(SshPublicKeyInfo, ParsedSshPrivateKey)>(algorithms.Length);
        foreach (SshKeyAlgorithm alg in algorithms)
        {
            using GeneratedKeyPair kp = _keyService.Generate(alg, $"pipe-{alg}", null);
            keys.Add((_keyService.InspectPrivateKey(kp.PrivateKeyBytes, null), SshKeyService.ParsePrivateKey(kp.PrivateKeyBytes, null)));
        }

        return keys;
    }

    private static async Task AssertMalformedPageantListResponsesAsync()
    {
        byte[][] malformedList =
        [
            [],
            [SshAgentWireProtocol.SshAgentIdentitiesAnswer, 0, 0, 0, 1],
            [SshAgentWireProtocol.SshAgentIdentitiesAnswer, 0x7F, 0xFF, 0xFF, 0xFF],
            [0xFF, 0x00],
        ];
        foreach (byte[] badResp in malformedList)
        {
            await using var agent = new PageantSshAgent(new ScriptedPageantTransport(isAvailable: true, _ => badResp));
            await Assert.ThrowsAsync<FormatException>(() => agent.ListIdentitiesAsync());
        }
    }

    private static async Task AssertMalformedPageantSignResponsesAsync()
    {
        byte[][] malformedSign =
        [
            [],
            [SshAgentWireProtocol.SshAgentFailure],
            [SshAgentWireProtocol.SshAgentIdentitiesAnswer, 0, 0, 0, 0],
            [SshAgentWireProtocol.SshAgentSignResponse, 0x00, 0x01, 0x00, 0x00],
        ];
        foreach (byte[] badResp in malformedSign)
        {
            await using var agent = new PageantSshAgent(new ScriptedPageantTransport(isAvailable: true, _ => badResp));
            await Assert.ThrowsAnyAsync<Exception>(() =>
                agent.SignAsync(new SshAgentSignRequest(new byte[] { 1, 2, 3 }, new byte[] { 4, 5 }, 0)));
        }
    }
}
