using System.IO.Pipes;
using OmniXterm.Contracts.Protocols;

namespace OmniXterm.Protocols.Ssh.Agent;

public sealed class OpenSshPipeAgent : ISshAgent
{
    public const string DefaultPipeName = "openssh-ssh-agent";

    private readonly string _serverName;
    private readonly string _pipeName;
    private readonly int _connectTimeoutMs;
    private int _disposed;

    public OpenSshPipeAgent(
        string pipeName = DefaultPipeName,
        string serverName = ".",
        int connectTimeoutMs = 1500)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        ArgumentException.ThrowIfNullOrWhiteSpace(serverName);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(connectTimeoutMs, 0);

        _pipeName = pipeName;
        _serverName = serverName;
        _connectTimeoutMs = connectTimeoutMs;
    }

    public SshAgentKind Kind => SshAgentKind.WindowsOpenSshPipe;

    public bool RequireForwardingConfirmation { get; set; } = true;

    public bool IsAvailable
    {
        get
        {
            if (Volatile.Read(ref _disposed) != 0 || !OperatingSystem.IsWindows())
            {
                return false;
            }

            try
            {
                string pipeDir = $@"\\{_serverName}\pipe\";
                foreach (string existing in Directory.EnumerateFiles(pipeDir, _pipeName))
                {
                    if (!string.IsNullOrEmpty(existing))
                    {
                        return true;
                    }
                }

                return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    public async Task<IReadOnlyList<SshAgentIdentity>> ListIdentitiesAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        byte[] request = SshAgentWireProtocol.BuildRequestIdentities();
        byte[] response = await SendRequestAsync(request, ct).ConfigureAwait(false);
        return SshAgentWireProtocol.ParseIdentitiesAnswer(response, Kind);
    }

    public async Task<byte[]> SignAsync(
        SshAgentSignRequest request,
        Func<SshAgentSignRequest, Task<bool>>? confirmationCallback = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(request);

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
        byte[] wireResp = await SendRequestAsync(wireReq, ct).ConfigureAwait(false);
        return SshAgentWireProtocol.ParseSignResponse(wireResp);
    }

    public ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref _disposed, 1);
        return ValueTask.CompletedTask;
    }

    private async Task<byte[]> SendRequestAsync(byte[] payload, CancellationToken ct)
    {
        using var pipe = new NamedPipeClientStream(
            _serverName,
            _pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);

        await pipe.ConnectAsync(_connectTimeoutMs, ct).ConfigureAwait(false);
        await SshAgentWireProtocol.WriteFramedMessageAsync(pipe, payload, ct).ConfigureAwait(false);
        byte[]? response = await SshAgentWireProtocol.ReadFramedMessageAsync(pipe, ct).ConfigureAwait(false);
        return response ?? throw new EndOfStreamException("OpenSSH agent closed the pipe without responding.");
    }
}
