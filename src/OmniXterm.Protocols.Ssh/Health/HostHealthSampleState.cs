namespace OmniXterm.Protocols.Ssh.Health;

public sealed record NetworkCounterSample(long RxBytes, long TxBytes);

public sealed record HostHealthSampleState(
    ulong CpuTotalTicks,
    ulong CpuIdleTicks,
    DateTimeOffset CapturedUtc,
    IReadOnlyDictionary<string, NetworkCounterSample> NetworkCounters);

public static class HostHealthThresholds
{
    public const double WarningPercent = 85.0;
    public const double CriticalPercent = 95.0;
}
