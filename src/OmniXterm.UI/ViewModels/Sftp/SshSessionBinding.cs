using System.Diagnostics;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Transfers;
using OmniXterm.UI.Controls.Terminal;

namespace OmniXterm.UI.ViewModels.Sftp;

public sealed class SshSessionBinding : IAsyncDisposable
{
    private readonly SemaphoreSlim _sftpGate = new(1, 1);
    private readonly TransferSessionRegistry _transferRegistry;
    private ISftpClient? _sftpClient;
    private int _disposed;

    public SshSessionBinding(
        string sessionId,
        string displayName,
        RemoteHostEndpoint endpoint,
        bool sftpAutoOpen,
        ISshTransport transport,
        TerminalHostView terminalHost,
        TransferSessionRegistry transferRegistry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(terminalHost);
        ArgumentNullException.ThrowIfNull(transferRegistry);

        SessionId = sessionId;
        DisplayName = displayName;
        Endpoint = endpoint;
        SftpAutoOpen = sftpAutoOpen;
        Transport = transport;
        TerminalHost = terminalHost;
        _transferRegistry = transferRegistry;
    }

    public string SessionId { get; }

    public string DisplayName { get; }

    public RemoteHostEndpoint Endpoint { get; }

    public bool SftpAutoOpen { get; }

    public ISshTransport Transport { get; }

    public TerminalHostView TerminalHost { get; }

    public string? LastOsc7Payload { get; set; }

    public bool HasReceivedValidOsc7 { get; set; }

    public string? InitialHomeDirectory { get; set; }

    public string? LastPassivePromptPath { get; set; }

    public string? LastKnownDirectory { get; set; }

    public ISftpClient? CurrentSftpClient => Volatile.Read(ref _sftpClient);

    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public string EndpointLabel => $"{Endpoint.Username}@{Endpoint.Host}:{Endpoint.Port}";

    public async Task<ISftpClient> GetOrOpenSftpClientAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        ISftpClient? existing = Volatile.Read(ref _sftpClient);
        if (existing is { IsConnected: true })
        {
            return existing;
        }

        bool gateAcquired = false;
        try
        {
            await _sftpGate.WaitAsync(ct).ConfigureAwait(false);
            gateAcquired = true;

            ObjectDisposedException.ThrowIf(IsDisposed, this);
            if (_sftpClient is { IsConnected: true })
            {
                return _sftpClient;
            }

            if (_sftpClient is not null)
            {
                await DisposeClientSafelyAsync(_sftpClient).ConfigureAwait(false);
                _sftpClient = null;
            }

            ISftpClient opened = await Transport.OpenSftpAsync(ct).ConfigureAwait(false);
            if (IsDisposed)
            {
                await DisposeClientSafelyAsync(opened).ConfigureAwait(false);
                throw new ObjectDisposedException(nameof(SshSessionBinding));
            }

            _sftpClient = opened;
            _transferRegistry.Register(SessionId, opened, Transport, Endpoint);
            return opened;
        }
        catch (ObjectDisposedException) when (IsDisposed)
        {
            throw new ObjectDisposedException(nameof(SshSessionBinding));
        }
        finally
        {
            if (gateAcquired)
            {
                _sftpGate.Release();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _transferRegistry.Unregister(SessionId);

        await _sftpGate.WaitAsync().ConfigureAwait(false);
        try
        {
            ISftpClient? client = Interlocked.Exchange(ref _sftpClient, null);
            if (client is not null)
            {
                await DisposeClientSafelyAsync(client).ConfigureAwait(false);
            }
        }
        finally
        {
            _sftpGate.Release();
            _sftpGate.Dispose();
        }
    }

    private static async Task DisposeClientSafelyAsync(ISftpClient client)
    {
        try
        {
            await client.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Ignoring SFTP client dispose error: {ex.Message}");
        }
    }
}
