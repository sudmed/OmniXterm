namespace OmniXterm.Contracts.Protocols;

public enum HostHealthState
{
    Disabled = 0,
    Collecting = 1,
    Healthy = 2,
    Warning = 3,
    Critical = 4,
    Unsupported = 5,
    Disconnected = 6,
}

public sealed record DiskMountHealth(
    string MountPoint,
    long UsedBytes,
    long TotalBytes,
    double UsagePercent);

public sealed record NetworkInterfaceHealth(
    string InterfaceName,
    double RxBytesPerSecond,
    double TxBytesPerSecond,
    long TotalRxBytes,
    long TotalTxBytes);

public sealed record HostHealthSnapshot(
    string SessionId,
    string HostDisplayName,
    HostHealthState State,
    DateTimeOffset CapturedUtc,
    double CpuPercent,
    long MemoryUsedBytes,
    long MemoryTotalBytes,
    double Load1m,
    double Load5m,
    double Load15m,
    TimeSpan Uptime,
    double LatencyMs,
    string? KernelInfo,
    IReadOnlyList<DiskMountHealth> Mounts,
    string? StatusDetail = null,
    string? Hostname = null,
    string? OsPrettyName = null,
    int CpuCoreCount = 0,
    long SwapUsedBytes = 0,
    long SwapTotalBytes = 0,
    double NetworkRxBytesPerSecond = 0,
    double NetworkTxBytesPerSecond = 0,
    IReadOnlyList<NetworkInterfaceHealth>? NetworkInterfaces = null,
    IReadOnlyList<string>? Tags = null);

public interface IHostHealthMonitor : IAsyncDisposable
{
    bool IsEnabled { get; }

    HostHealthSnapshot? LatestSnapshot { get; }

    Task StartAsync(TimeSpan pollInterval, CancellationToken ct = default);

    Task StopAsync(CancellationToken ct = default);

    Task RefreshNowAsync(CancellationToken ct = default);

    event Action<HostHealthSnapshot>? SnapshotUpdated;
}

public interface IHostHealthMonitorFactory
{
    IHostHealthMonitor Create(
        string sessionId,
        string hostDisplayName,
        ISshTransport transport,
        IReadOnlyList<string>? tags = null);
}
