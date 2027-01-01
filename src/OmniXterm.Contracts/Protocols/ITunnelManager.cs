namespace OmniXterm.Contracts.Protocols;

public enum TunnelType
{
    Local = 0,
    Remote = 1,
    DynamicSocks5 = 2,
}

public enum TunnelState
{
    Stopped = 0,
    Connecting = 1,
    Active = 2,
    Reconnecting = 3,
    Faulted = 4,
}

public sealed record TunnelDefinition(
    string Id,
    string Name,
    string? GroupName,
    TunnelType Type,
    string SshSessionId,
    string LocalBindAddress,
    int LocalPort,
    string? RemoteHost,
    int RemotePort,
    bool AutoStart,
    bool AutoReconnect);

public sealed record TunnelMetrics(
    string TunnelId,
    TunnelState State,
    int ActiveConnections,
    long BytesSent,
    long BytesReceived,
    double LatencyMs,
    DateTimeOffset? StartedUtc,
    string? LastError);

public interface ITunnelManager : IAsyncDisposable
{
    IReadOnlyList<TunnelDefinition> GetAll();

    TunnelMetrics GetMetrics(string tunnelId);

    Task StartAsync(string tunnelId, CancellationToken ct = default);

    Task StopAsync(string tunnelId, CancellationToken ct = default);

    Task StartGroupAsync(string groupName, CancellationToken ct = default);

    Task StopGroupAsync(string groupName, CancellationToken ct = default);

    event Action<TunnelMetrics>? MetricsUpdated;
}
