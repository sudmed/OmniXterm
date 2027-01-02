using System.Globalization;
using OmniXterm.Contracts.Protocols;

namespace OmniXterm.Protocols.Ssh.Health;

public static partial class HostHealthProbeParser
{
    public static bool TryParse(
        SshExecResult execResult,
        DateTimeOffset capturedUtc,
        double latencyMs,
        string sessionId,
        string hostDisplayName,
        IReadOnlyList<string>? tags,
        HostHealthSampleState? previousSample,
        out HostHealthSnapshot snapshot,
        out HostHealthSampleState? nextSample)
    {
        ArgumentNullException.ThrowIfNull(execResult);

        nextSample = null;
        if (execResult.ExitCode == HostHealthProbeCommand.UnsupportedExitCode
            || string.IsNullOrWhiteSpace(execResult.StandardOutput))
        {
            snapshot = CreateUnsupported(sessionId, hostDisplayName, capturedUtc, latencyMs, tags, BuildUnsupportedReason(execResult));
            return false;
        }

        Dictionary<string, List<string>> sections = SplitSections(execResult.StandardOutput);
        if (!sections.TryGetValue(HostHealthProbeCommand.MarkerStat, out List<string>? statLines)
            || !sections.TryGetValue(HostHealthProbeCommand.MarkerMem, out List<string>? memLines)
            || !TryParseCpuStat(statLines, out ulong totalTicks, out ulong idleTicks, out int coreCount)
            || !TryParseMemoryInfo(memLines, out MemoryMetrics memory))
        {
            snapshot = CreateUnsupported(sessionId, hostDisplayName, capturedUtc, latencyMs, tags, BuildUnsupportedReason(execResult));
            return false;
        }

        (snapshot, nextSample) = BuildParsedSnapshot(
            sections,
            execResult.Truncated,
            capturedUtc,
            latencyMs,
            sessionId,
            hostDisplayName,
            tags,
            previousSample,
            totalTicks,
            idleTicks,
            coreCount,
            memory);
        return true;
    }

    internal static HostHealthSnapshot CreateStateSnapshot(
        string sessionId,
        string hostDisplayName,
        HostHealthState state,
        DateTimeOffset capturedUtc,
        IReadOnlyList<string>? tags,
        string? statusDetail = null) =>
        new(
            SessionId: sessionId,
            HostDisplayName: hostDisplayName,
            State: state,
            CapturedUtc: capturedUtc,
            CpuPercent: 0,
            MemoryUsedBytes: 0,
            MemoryTotalBytes: 0,
            Load1m: 0,
            Load5m: 0,
            Load15m: 0,
            Uptime: TimeSpan.Zero,
            LatencyMs: 0,
            KernelInfo: null,
            Mounts: Array.Empty<DiskMountHealth>(),
            StatusDetail: statusDetail,
            Tags: tags);

    private static (HostHealthSnapshot Snapshot, HostHealthSampleState NextSample) BuildParsedSnapshot(
        Dictionary<string, List<string>> sections,
        bool truncated,
        DateTimeOffset capturedUtc,
        double latencyMs,
        string sessionId,
        string hostDisplayName,
        IReadOnlyList<string>? tags,
        HostHealthSampleState? previousSample,
        ulong totalTicks,
        ulong idleTicks,
        int coreCount,
        MemoryMetrics memory)
    {
        double cpuPercent = ComputeCpuPercent(totalTicks, idleTicks, previousSample);
        (double load1, double load5, double load15) = ParseLoadAverage(GetSection(sections, HostHealthProbeCommand.MarkerLoad));
        TimeSpan uptime = ParseUptime(GetSection(sections, HostHealthProbeCommand.MarkerUptime));
        IReadOnlyList<DiskMountHealth> mounts = ParseDiskMounts(GetSection(sections, HostHealthProbeCommand.MarkerDf));
        (IReadOnlyList<NetworkInterfaceHealth> interfaces, Dictionary<string, NetworkCounterSample> counters, double rxTotal, double txTotal) =
            ParseNetworkStats(GetSection(sections, HostHealthProbeCommand.MarkerNet), capturedUtc, previousSample);

        HostHealthState state = EvaluateHealthState(cpuPercent, memory, mounts);
        string? statusDetail = truncated ? "Probe output reached the 64 KiB cap; partial metrics shown." : null;
        double safeLatency = SanitizeNonNegativeFinite(latencyMs);

        var snapshot = new HostHealthSnapshot(
            SessionId: sessionId,
            HostDisplayName: hostDisplayName,
            State: state,
            CapturedUtc: capturedUtc,
            CpuPercent: Math.Round(cpuPercent, 1),
            MemoryUsedBytes: memory.UsedBytes,
            MemoryTotalBytes: memory.TotalBytes,
            Load1m: load1,
            Load5m: load5,
            Load15m: load15,
            Uptime: uptime,
            LatencyMs: Math.Round(safeLatency, 1),
            KernelInfo: ReadFirstNonEmptyLine(GetSection(sections, HostHealthProbeCommand.MarkerUname)),
            Mounts: mounts,
            StatusDetail: statusDetail,
            Hostname: ReadFirstNonEmptyLine(GetSection(sections, HostHealthProbeCommand.MarkerHostname)),
            OsPrettyName: ParseOsPrettyName(GetSection(sections, HostHealthProbeCommand.MarkerOs)),
            CpuCoreCount: coreCount,
            SwapUsedBytes: memory.SwapUsedBytes,
            SwapTotalBytes: memory.SwapTotalBytes,
            NetworkRxBytesPerSecond: Math.Round(SanitizeNonNegativeFinite(rxTotal), 1),
            NetworkTxBytesPerSecond: Math.Round(SanitizeNonNegativeFinite(txTotal), 1),
            NetworkInterfaces: interfaces,
            Tags: tags);

        return (snapshot, new HostHealthSampleState(totalTicks, idleTicks, capturedUtc, counters));
    }

    private static HostHealthSnapshot CreateUnsupported(
        string sessionId,
        string hostDisplayName,
        DateTimeOffset capturedUtc,
        double latencyMs,
        IReadOnlyList<string>? tags,
        string detail) =>
        CreateStateSnapshot(sessionId, hostDisplayName, HostHealthState.Unsupported, capturedUtc, tags, detail) with
        {
            LatencyMs = Math.Round(SanitizeNonNegativeFinite(latencyMs), 1),
        };

    private static string BuildUnsupportedReason(SshExecResult result)
    {
        if (result.ExitCode == HostHealthProbeCommand.UnsupportedExitCode)
        {
            return "Host does not expose Linux /proc telemetry.";
        }

        string sample = !string.IsNullOrWhiteSpace(result.StandardError)
            ? result.StandardError
            : result.StandardOutput;
        if (sample.Contains("Permission denied", StringComparison.OrdinalIgnoreCase))
        {
            return "Permission denied while reading /proc telemetry.";
        }

        return "Non-POSIX or unsupported host output; health polling paused.";
    }

    private static Dictionary<string, List<string>> SplitSections(string stdout)
    {
        var sections = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        string? current = null;

        using var reader = new StringReader(stdout);
        while (reader.ReadLine() is { } rawLine)
        {
            string line = rawLine.TrimEnd('\r');
            if (line.StartsWith("---OXH:", StringComparison.Ordinal) && line.EndsWith("---", StringComparison.Ordinal))
            {
                current = string.Equals(line, HostHealthProbeCommand.MarkerEnd, StringComparison.Ordinal) ? null : line;
                if (current is not null && !sections.ContainsKey(current))
                {
                    sections[current] = [];
                }

                continue;
            }

            if (current is not null)
            {
                sections[current].Add(line);
            }
        }

        return sections;
    }

    private static IReadOnlyList<string> GetSection(Dictionary<string, List<string>> sections, string marker) =>
        sections.TryGetValue(marker, out List<string>? lines) ? lines : Array.Empty<string>();

    private static double ComputeCpuPercent(ulong currentTotal, ulong currentIdle, HostHealthSampleState? previous)
    {
        if (previous is null
            || currentTotal <= previous.CpuTotalTicks
            || currentIdle < previous.CpuIdleTicks)
        {
            return 0.0;
        }

        ulong totalDelta = currentTotal - previous.CpuTotalTicks;
        ulong idleDelta = Math.Min(currentIdle - previous.CpuIdleTicks, totalDelta);
        double busyRatio = (double)(totalDelta - idleDelta) / totalDelta;
        return Math.Clamp(SanitizeNonNegativeFinite(busyRatio * 100.0), 0.0, 100.0);
    }

    private static HostHealthState EvaluateHealthState(
        double cpuPercent,
        MemoryMetrics memory,
        IReadOnlyList<DiskMountHealth> mounts)
    {
        double memPercent = memory.TotalBytes > 0
            ? (double)memory.UsedBytes * 100.0 / memory.TotalBytes
            : 0.0;
        double maxMountPercent = mounts.Count > 0 ? mounts.Max(static m => m.UsagePercent) : 0.0;

        if (cpuPercent >= HostHealthThresholds.CriticalPercent
            || memPercent >= HostHealthThresholds.CriticalPercent
            || maxMountPercent >= HostHealthThresholds.CriticalPercent)
        {
            return HostHealthState.Critical;
        }

        if (cpuPercent >= HostHealthThresholds.WarningPercent
            || memPercent >= HostHealthThresholds.WarningPercent
            || maxMountPercent >= HostHealthThresholds.WarningPercent)
        {
            return HostHealthState.Warning;
        }

        return HostHealthState.Healthy;
    }

    private static string? ReadFirstNonEmptyLine(IReadOnlyList<string> lines)
    {
        foreach (string line in lines)
        {
            string trimmed = line.Trim();
            if (!string.IsNullOrEmpty(trimmed))
            {
                return trimmed;
            }
        }

        return null;
    }

    private static string? ParseOsPrettyName(IReadOnlyList<string> lines)
    {
        const string prefix = "PRETTY_NAME=";
        foreach (string line in lines)
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith(prefix, StringComparison.Ordinal))
            {
                string val = trimmed[prefix.Length..].Trim().Trim('"', '\'');
                return string.IsNullOrWhiteSpace(val) ? null : val;
            }
        }

        return null;
    }

    private static (double Load1, double Load5, double Load15) ParseLoadAverage(IReadOnlyList<string> lines)
    {
        string? first = ReadFirstNonEmptyLine(lines);
        if (first is null)
        {
            return (0, 0, 0);
        }

        string[] parts = first.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3)
        {
            return (0, 0, 0);
        }

        return (
            ParseNonNegativeFiniteDouble(parts[0]),
            ParseNonNegativeFiniteDouble(parts[1]),
            ParseNonNegativeFiniteDouble(parts[2]));
    }

    private static TimeSpan ParseUptime(IReadOnlyList<string> lines)
    {
        string? first = ReadFirstNonEmptyLine(lines);
        if (first is null)
        {
            return TimeSpan.Zero;
        }

        string[] parts = first.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 0)
        {
            double seconds = ParseNonNegativeFiniteDouble(parts[0]);
            if (seconds > 0)
            {
                return TimeSpan.FromSeconds(Math.Min(seconds, TimeSpan.MaxValue.TotalSeconds - 1));
            }
        }

        return TimeSpan.Zero;
    }

    private static double ParseNonNegativeFiniteDouble(string token) =>
        double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? SanitizeNonNegativeFinite(value)
            : 0.0;

    private static double SanitizeNonNegativeFinite(double value) =>
        double.IsFinite(value) && value > 0 ? value : 0.0;

    private readonly record struct MemoryMetrics(
        long UsedBytes,
        long TotalBytes,
        long SwapUsedBytes,
        long SwapTotalBytes);
}
