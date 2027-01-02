using OmniXterm.Contracts.Protocols;

namespace OmniXterm.Protocols.Ssh.Agent;

public sealed class PageantSshAgent : ISshAgent
{
    private readonly IPageantTransport _transport;
    private int _disposed;

    public PageantSshAgent(IPageantTransport transport)
    {
        ArgumentNullException.ThrowIfNull(transport);
        _transport = transport;
    }

    public SshAgentKind Kind => SshAgentKind.Pageant;

    public bool RequireForwardingConfirmation { get; set; } = true;

    public bool IsAvailable => Volatile.Read(ref _disposed) == 0 && _transport.IsAvailable;

    public async Task<IReadOnlyList<SshAgentIdentity>> ListIdentitiesAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (!_transport.IsAvailable)
        {
            return Array.Empty<SshAgentIdentity>();
        }

        byte[] request = SshAgentWireProtocol.BuildRequestIdentities();
        byte[] response = await _transport.SendRequestAsync(request, ct).ConfigureAwait(false);
        return SshAgentWireProtocol.ParseIdentitiesAnswer(response, Kind);
    }

    public async Task<byte[]> SignAsync(
        SshAgentSignRequest request,
        Func<SshAgentSignRequest, Task<bool>>? confirmationCallback = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(request);

        if (!_transport.IsAvailable)
        {
            throw new InvalidOperationException("Pageant SSH agent is not running.");
        }

        if (request.IsForwardedRequest && RequireForwardingConfirmation)
        {
            if (confirmationCallback is null)
            {
                throw new UnauthorizedAccessException(
                    "Forwarded SSH agent signing requires an explicit confirmation callback.");
            }

            bool approved = await confirmationCallback(request).ConfigureAwait(false);
            if (!approved)
            {
                throw new UnauthorizedAccessException("SSH agent signing request was denied by user.");
            }
        }

        byte[] wireReq = SshAgentWireProtocol.BuildSignRequest(
            request.PublicKeyBlob.Span,
            request.DataToSign.Span,
            request.Flags);
        byte[] wireResp = await _transport.SendRequestAsync(wireReq, ct).ConfigureAwait(false);
        return SshAgentWireProtocol.ParseSignResponse(wireResp);
    }

    public ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref _disposed, 1);
        return ValueTask.CompletedTask;
    }
}
