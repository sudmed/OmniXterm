using System.Globalization;
using Avalonia.Media;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Health;

namespace OmniXterm.UI.ViewModels.Health;

public static class HostHealthFormatting
{
    public static readonly IBrush HealthyBrush = new SolidColorBrush(Color.Parse("#3FB950"));
    public static readonly IBrush WarningBrush = new SolidColorBrush(Color.Parse("#D29922"));
    public static readonly IBrush CriticalBrush = new SolidColorBrush(Color.Parse("#F85149"));
    public static readonly IBrush CollectingBrush = new SolidColorBrush(Color.Parse("#58A6FF"));
    public static readonly IBrush MutedBrush = new SolidColorBrush(Color.Parse("#8B949E"));
    public static readonly IBrush NormalTextBrush = new SolidColorBrush(Color.Parse("#E6EDF3"));

    public static string GetStateLabel(HostHealthState state) => state switch
    {
        HostHealthState.Healthy => "Healthy",
        HostHealthState.Warning => "Warning",
        HostHealthState.Critical => "Critical",
        HostHealthState.Collecting => "Collecting",
        HostHealthState.Unsupported => "Unsupported",
        HostHealthState.Disconnected => "Disconnected",
        _ => "Disabled",
    };

    public static IBrush GetStateBrush(HostHealthState state) => state switch
    {
        HostHealthState.Healthy => HealthyBrush,
        HostHealthState.Warning => WarningBrush,
        HostHealthState.Critical => CriticalBrush,
        HostHealthState.Collecting => CollectingBrush,
        _ => MutedBrush,
    };

    public static IBrush GetThresholdBrush(double percent) =>
        percent >= HostHealthThresholds.CriticalPercent ? CriticalBrush
        : percent >= HostHealthThresholds.WarningPercent ? WarningBrush
        : NormalTextBrush;

    public static double GetMemoryPercent(HostHealthSnapshot? snapshot) =>
        snapshot is { MemoryTotalBytes: > 0 }
            ? Math.Round(Math.Clamp((double)snapshot.MemoryUsedBytes * 100.0 / snapshot.MemoryTotalBytes, 0.0, 100.0), 1)
            : 0.0;

    public static DiskMountHealth? GetPrimaryMount(HostHealthSnapshot? snapshot)
    {
        if (snapshot is not { Mounts.Count: > 0 })
        {
            return null;
        }

        return snapshot.Mounts.FirstOrDefault(static m => string.Equals(m.MountPoint, "/", StringComparison.Ordinal))
            ?? snapshot.Mounts[0];
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0)
        {
            bytes = 0;
        }

        const double kib = 1024.0;
        const double mib = kib * 1024.0;
        const double gib = mib * 1024.0;
        const double tib = gib * 1024.0;

        if (bytes >= tib)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / tib:F1} TiB");
        }

        if (bytes >= gib)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / gib:F1} GiB");
        }

        if (bytes >= mib)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / mib:F0} MiB");
        }

        if (bytes >= kib)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / kib:F0} KiB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{bytes} B");
    }

    public static string FormatRate(double bytesPerSecond)
    {
        if (!double.IsFinite(bytesPerSecond) || bytesPerSecond <= 0)
        {
            return "0 B/s";
        }

        const double kib = 1024.0;
        const double mib = kib * 1024.0;
        const double gib = mib * 1024.0;

        if (bytesPerSecond >= gib)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytesPerSecond / gib:F1} GiB/s");
        }

        if (bytesPerSecond >= mib)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytesPerSecond / mib:F1} MiB/s");
        }

        if (bytesPerSecond >= kib)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytesPerSecond / kib:F1} KiB/s");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{bytesPerSecond:F0} B/s");
    }

    public static string FormatUptime(TimeSpan uptime)
    {
        if (uptime <= TimeSpan.Zero)
        {
            return "—";
        }

        if (uptime.TotalDays >= 1)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{(int)uptime.TotalDays}d {uptime.Hours}h {uptime.Minutes:D2}m");
        }

        if (uptime.TotalHours >= 1)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{(int)uptime.TotalHours}h {uptime.Minutes:D2}m");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, uptime.Minutes)}m");
    }
}
