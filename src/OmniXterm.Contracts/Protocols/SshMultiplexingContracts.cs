namespace OmniXterm.Contracts.Protocols;

public enum SshReconnectState
{
    Connected = 0,
    Disconnected = 1,
    Reconnecting = 2,
    Failed = 3,
    Canceled = 4,
}

public sealed record SshReconnectEventArgs(
    SshReconnectState State,
    int Attempt,
    TimeSpan? NextDelay,
    string? Reason);

public sealed record SshChannelOpenContext(
    string ChannelType,
    string? OriginatorHost,
    int OriginatorPort,
    uint RemoteChannelNumber);

public sealed record SshProxyCommandConsentChallenge(
    string CommandTemplate,
    string Sha256Hash,
    string? HostAlias);

public interface ISshMultiplexedTransport : ISshTransport
{
    string? TransportLeaseKey { get; }

    int ActiveLeaseRefCount { get; }

    Task<Stream> OpenDirectTcpipStreamAsync(
        string targetHost,
        int targetPort,
        CancellationToken ct = default);

    Task<IScpClient> OpenScpAsync(CancellationToken ct = default);

    Task CancelReconnectAsync();

    Task RetryReconnectNowAsync(CancellationToken ct = default);

    event Func<SshChannelOpenContext, Stream, CancellationToken, Task>? X11ChannelOpened;

    event Func<SshChannelOpenContext, Stream, CancellationToken, Task>? AgentChannelOpened;

    event Action<string>? HardDisconnected;

    event Action<SshReconnectEventArgs>? ReconnectStateChanged;
}

public interface ISshTransportFactory
{
    ISshTransport Create(
        Func<SshProxyCommandConsentChallenge, Task<bool>>? proxyCommandConsentCallback = null);
}
