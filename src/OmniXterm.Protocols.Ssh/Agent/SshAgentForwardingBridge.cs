using System.Diagnostics;
using OmniXterm.Contracts.Protocols;

namespace OmniXterm.Protocols.Ssh.Agent;

public static class SshAgentForwardingBridge
{
    public static async Task ServeChannelAsync(
        ISshAgent agent,
        Stream channelStream,
        string? targetHost,
        Func<SshAgentSignRequest, Task<bool>>? confirmationCallback,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(channelStream);

        while (!ct.IsCancellationRequested)
        {
            byte[]? request = await SshAgentWireProtocol.ReadFramedMessageAsync(channelStream, ct)
                .ConfigureAwait(false);
            if (request is null)
            {
                break;
            }

            byte[] response = await HandleMessageAsync(
                agent, request, targetHost, confirmationCallback, ct).ConfigureAwait(false);
            await SshAgentWireProtocol.WriteFramedMessageAsync(channelStream, response, ct)
                .ConfigureAwait(false);
        }
    }

    private static async Task<byte[]> HandleMessageAsync(
        ISshAgent agent,
        byte[] request,
        string? targetHost,
        Func<SshAgentSignRequest, Task<bool>>? confirmationCallback,
        CancellationToken ct)
    {
        if (request.Length == 0)
        {
            return SshAgentWireProtocol.BuildFailure();
        }

        byte msgType = request[0];
        try
        {
            return msgType switch
            {
                SshAgentWireProtocol.SshAgentRequestIdentities =>
                    await HandleListIdentitiesAsync(agent, ct).ConfigureAwait(false),
                SshAgentWireProtocol.SshAgentSignRequest =>
                    await HandleSignRequestAsync(agent, request, targetHost, confirmationCallback, ct)
                        .ConfigureAwait(false),
                _ => SshAgentWireProtocol.BuildFailure(),
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Forwarded SSH agent request (type {msgType}) failed: {ex.Message}");
            return SshAgentWireProtocol.BuildFailure();
        }
    }

    private static async Task<byte[]> HandleListIdentitiesAsync(ISshAgent agent, CancellationToken ct)
    {
        if (!agent.IsAvailable)
        {
            return SshAgentWireProtocol.BuildIdentitiesAnswer(Array.Empty<SshAgentIdentity>());
        }

        IReadOnlyList<SshAgentIdentity> identities = await agent.ListIdentitiesAsync(ct).ConfigureAwait(false);
        return SshAgentWireProtocol.BuildIdentitiesAnswer(identities);
    }

    private static async Task<byte[]> HandleSignRequestAsync(
        ISshAgent agent,
        byte[] request,
        string? targetHost,
        Func<SshAgentSignRequest, Task<bool>>? confirmationCallback,
        CancellationToken ct)
    {
        if (!agent.IsAvailable)
        {
            return SshAgentWireProtocol.BuildFailure();
        }

        if (confirmationCallback is null && RequiresForwardingConfirmation(agent))
        {
            return SshAgentWireProtocol.BuildFailure();
        }

        (byte[] keyBlob, byte[] data, uint flags) = SshAgentWireProtocol.ParseSignRequest(request);
        var signRequest = new SshAgentSignRequest(
            keyBlob,
            data,
            flags,
            targetHost,
            IsForwardedRequest: true);

        byte[] signature = await agent.SignAsync(signRequest, confirmationCallback, ct).ConfigureAwait(false);
        return SshAgentWireProtocol.BuildSignResponse(signature);
    }

    private static bool RequiresForwardingConfirmation(ISshAgent agent) => agent switch
    {
        CompositeSshAgent composite => composite.RequireForwardingConfirmation,
        BuiltInVaultSshAgent vault => vault.RequireForwardingConfirmation,
        OpenSshPipeAgent pipe => pipe.RequireForwardingConfirmation,
        PageantSshAgent pageant => pageant.RequireForwardingConfirmation,
        _ => true,
    };
}
