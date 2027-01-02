using System.Globalization;
using OmniXterm.Contracts.Protocols;

namespace OmniXterm.Protocols.Ssh.Health;

public static partial class HostHealthProbeParser
{
    private static readonly HashSet<string> IgnoredPseudoFilesystems = new(StringComparer.OrdinalIgnoreCase)
    {
        "tmpfs",
        "devtmpfs",
        "squashfs",
        "proc",
        "sysfs",
        "cgroup",
        "cgroup2",
        "devpts",
        "mqueue",
        "hugetlbfs",
        "efivarfs",
        "tracefs",
        "debugfs",
        "fusectl",
        "configfs",
        "securityfs",
        "pstore",
        "nsfs",
        "autofs",
        "shm",
        "none",
    };

    private static bool TryParseCpuStat(
        IReadOnlyList<string> lines,
        out ulong totalTicks,
        out ulong idleTicks,
        out int coreCount)
    {
        totalTicks = 0;
        idleTicks = 0;
        coreCount = 0;
        bool foundAggregate = false;

        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (!line.StartsWith("cpu", StringComparison.Ordinal))
            {
                continue;
            }

            string[] parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 5)
            {
                continue;
            }

            if (string.Equals(parts[0], "cpu", StringComparison.Ordinal))
            {
                if (!TryParseCpuFields(parts, out totalTicks, out idleTicks))
                {
                    return false;
                }

                foundAggregate = true;
            }
            else if (parts[0].Length > 3 && parts[0][3..].All(char.IsAsciiDigit))
            {
                coreCount++;
            }
        }

        return foundAggregate && totalTicks > 0;
    }

    private static bool TryParseCpuFields(string[] parts, out ulong totalTicks, out ulong idleTicks)
    {
        totalTicks = 0;
        idleTicks = 0;

        // Linux /proc/stat: user, nice, system, idle, [iowait, irq, softirq, steal].
        // Fields 8..9 (guest, guest_nice) are already included in user/nice, so sum up to 8 fields.
        int maxFields = Math.Min(parts.Length - 1, 8);
        ulong idle = 0;
        ulong iowait = 0;

        for (int i = 0; i < maxFields; i++)
        {
            if (!ulong.TryParse(parts[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong val)
                || val > ulong.MaxValue - totalTicks)
            {
                return false;
            }

            totalTicks += val;
            if (i == 3)
            {
                idle = val;
            }
            else if (i == 4)
            {
                iowait = val;
            }
        }

        if (iowait > ulong.MaxValue - idle)
        {
            return false;
        }

        idleTicks = idle + iowait;
        return true;
    }

    private static bool TryParseMemoryInfo(IReadOnlyList<string> lines, out MemoryMetrics metrics)
    {
        Dictionary<string, long> valuesKiB = ParseMemInfoDictionary(lines);
        if (!valuesKiB.TryGetValue("MemTotal", out long memTotalKiB) || memTotalKiB <= 0)
        {
            metrics = default;
            return false;
        }

        long memUsedKiB = valuesKiB.TryGetValue("MemAvailable", out long memAvailableKiB)
            ? memTotalKiB - memAvailableKiB
            : memTotalKiB
                - valuesKiB.GetValueOrDefault("MemFree")
                - valuesKiB.GetValueOrDefault("Buffers")
                - valuesKiB.GetValueOrDefault("Cached")
                - valuesKiB.GetValueOrDefault("SReclaimable");

        memUsedKiB = Math.Clamp(memUsedKiB, 0, memTotalKiB);
        long swapTotalKiB = valuesKiB.GetValueOrDefault("SwapTotal");
        long swapUsedKiB = Math.Clamp(swapTotalKiB - valuesKiB.GetValueOrDefault("SwapFree"), 0, swapTotalKiB);

        metrics = new MemoryMetrics(
            UsedBytes: SafeKiBToBytes(memUsedKiB),
            TotalBytes: SafeKiBToBytes(memTotalKiB),
            SwapUsedBytes: SafeKiBToBytes(swapUsedKiB),
            SwapTotalBytes: SafeKiBToBytes(swapTotalKiB));
        return true;
    }

    private static Dictionary<string, long> ParseMemInfoDictionary(IReadOnlyList<string> lines)
    {
        var valuesKiB = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (string line in lines)
        {
            int colon = line.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            string key = line[..colon].Trim();
            string[] parts = line[(colon + 1)..].Trim().Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 0
                && long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long kib)
                && kib >= 0)
            {
                valuesKiB[key] = kib;
            }
        }

        return valuesKiB;
    }

    private static IReadOnlyList<DiskMountHealth> ParseDiskMounts(IReadOnlyList<string> lines)
    {
        var mountsByPath = new Dictionary<string, DiskMountHealth>(StringComparer.Ordinal);
        string? wrappedDevice = null;

        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line)
                || line.StartsWith("Filesystem", StringComparison.OrdinalIgnoreCase))
            {
                wrappedDevice = null;
                continue;
            }

            if (TryParseDfRow(line, wrappedDevice, out string? pendingDevice, out DiskMountHealth? mount))
            {
                wrappedDevice = null;
                if (mount is not null && !mountsByPath.ContainsKey(mount.MountPoint))
                {
                    mountsByPath[mount.MountPoint] = mount;
                }
            }
            else
            {
                wrappedDevice = pendingDevice;
            }
        }

        return mountsByPath.Values
            .OrderByDescending(static m => string.Equals(m.MountPoint, "/", StringComparison.Ordinal))
            .ThenByDescending(static m => m.UsagePercent)
            .ThenBy(static m => m.MountPoint, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool TryParseDfRow(
        string line,
        string? wrappedDevice,
        out string? nextWrappedDevice,
        out DiskMountHealth? mount)
    {
        nextWrappedDevice = null;
        mount = null;

        string effectiveLine = wrappedDevice is not null ? $"{wrappedDevice} {line}" : line;
        string[] tokens = effectiveLine.Split([' ', '\t'], 6, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 1 && wrappedDevice is null)
        {
            nextWrappedDevice = tokens[0];
            return false;
        }

        if (tokens.Length < 6)
        {
            return false;
        }

        string mountPoint = tokens[5].Trim();
        if (string.IsNullOrEmpty(mountPoint))
        {
            return false;
        }

        if (IsIgnoredFilesystem(tokens[0], mountPoint))
        {
            return true;
        }

        if (!long.TryParse(tokens[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long totalKb)
            || !long.TryParse(tokens[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out long usedKb)
            || totalKb <= 0)
        {
            return true;
        }

        usedKb = Math.Clamp(usedKb, 0, totalKb);
        double pct = Math.Round(Math.Clamp((double)usedKb * 100.0 / totalKb, 0.0, 100.0), 1);
        mount = new DiskMountHealth(mountPoint, SafeKiBToBytes(usedKb), SafeKiBToBytes(totalKb), pct);
        return true;
    }

    private static bool IsIgnoredFilesystem(string fs, string mountPoint) =>
        !string.Equals(mountPoint, "/", StringComparison.Ordinal)
        && (IgnoredPseudoFilesystems.Contains(fs)
            || mountPoint.StartsWith("/dev", StringComparison.Ordinal)
            || mountPoint.StartsWith("/proc", StringComparison.Ordinal)
            || mountPoint.StartsWith("/sys", StringComparison.Ordinal)
            || mountPoint.StartsWith("/run", StringComparison.Ordinal));

    private static (
        IReadOnlyList<NetworkInterfaceHealth> Interfaces,
        Dictionary<string, NetworkCounterSample> Counters,
        double TotalRxBps,
        double TotalTxBps) ParseNetworkStats(
        IReadOnlyList<string> lines,
        DateTimeOffset capturedUtc,
        HostHealthSampleState? previous)
    {
        var counters = new Dictionary<string, NetworkCounterSample>(StringComparer.Ordinal);
        var interfaces = new List<NetworkInterfaceHealth>();
        double totalRx = 0;
        double totalTx = 0;
        double elapsedSec = previous is not null
            ? SanitizeNonNegativeFinite((capturedUtc - previous.CapturedUtc).TotalSeconds)
            : 0;

        foreach (string rawLine in lines)
        {
            if (!TryParseNetDevLine(rawLine, out string iface, out long rxBytes, out long txBytes))
            {
                continue;
            }

            counters[iface] = new NetworkCounterSample(rxBytes, txBytes);
            (double rxRate, double txRate) = ComputeInterfaceRates(iface, rxBytes, txBytes, elapsedSec, previous);
            totalRx = SanitizeNonNegativeFinite(totalRx + rxRate);
            totalTx = SanitizeNonNegativeFinite(totalTx + txRate);
            interfaces.Add(new NetworkInterfaceHealth(iface, Math.Round(rxRate, 1), Math.Round(txRate, 1), rxBytes, txBytes));
        }

        interfaces.Sort(static (a, b) =>
            (b.RxBytesPerSecond + b.TxBytesPerSecond).CompareTo(a.RxBytesPerSecond + a.TxBytesPerSecond));

        return (interfaces, counters, totalRx, totalTx);
    }

    private static bool TryParseNetDevLine(string rawLine, out string iface, out long rxBytes, out long txBytes)
    {
        iface = string.Empty;
        rxBytes = 0;
        txBytes = 0;

        int colon = rawLine.IndexOf(':');
        if (colon <= 0)
        {
            return false;
        }

        iface = rawLine[..colon].Trim();
        if (string.IsNullOrEmpty(iface) || string.Equals(iface, "lo", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string[] fields = rawLine[(colon + 1)..].Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        return fields.Length >= 9
            && long.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out rxBytes)
            && long.TryParse(fields[8], NumberStyles.Integer, CultureInfo.InvariantCulture, out txBytes)
            && rxBytes >= 0
            && txBytes >= 0;
    }

    private static (double RxRate, double TxRate) ComputeInterfaceRates(
        string iface,
        long rxBytes,
        long txBytes,
        double elapsedSec,
        HostHealthSampleState? previous)
    {
        if (elapsedSec <= 0
            || previous is null
            || !previous.NetworkCounters.TryGetValue(iface, out NetworkCounterSample? prev))
        {
            return (0, 0);
        }

        double rxRate = rxBytes >= prev.RxBytes ? SanitizeNonNegativeFinite((rxBytes - prev.RxBytes) / elapsedSec) : 0;
        double txRate = txBytes >= prev.TxBytes ? SanitizeNonNegativeFinite((txBytes - prev.TxBytes) / elapsedSec) : 0;
        return (rxRate, txRate);
    }

    private static long SafeKiBToBytes(long kib) =>
        kib >= long.MaxValue / 1024L ? long.MaxValue : kib * 1024L;
}
