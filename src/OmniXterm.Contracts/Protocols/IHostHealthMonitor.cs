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
    string? StatusDetail = null);

public interface IHostHealthMonitor : IAsyncDisposable
{
    bool IsEnabled { get; }

    HostHealthSnapshot? LatestSnapshot { get; }

    Task StartAsync(TimeSpan pollInterval, CancellationToken ct = default);

    Task StopAsync(CancellationToken ct = default);

    event Action<HostHealthSnapshot>? SnapshotUpdated;
}
