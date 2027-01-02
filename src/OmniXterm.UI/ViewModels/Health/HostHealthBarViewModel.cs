using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using OmniXterm.Contracts.Protocols;

namespace OmniXterm.UI.ViewModels.Health;

public sealed record DiskMountItemViewModel(
    string MountPoint,
    string CapacityText,
    string UsagePercentText,
    IBrush UsageBrush);

public sealed record NetworkInterfaceItemViewModel(
    string InterfaceName,
    string RxRateText,
    string TxRateText);

public sealed partial class HostHealthBarViewModel : ObservableObject
{
    [ObservableProperty]
    private bool _isPolicyDisabled;

    [ObservableProperty]
    private bool _isFocusMode;

    [ObservableProperty]
    private bool _hasActiveSshSession;

    [ObservableProperty]
    private string _activeSessionId = string.Empty;

    [ObservableProperty]
    private string _hostDisplayName = string.Empty;

    [ObservableProperty]
    private string _endpointLabel = string.Empty;

    [ObservableProperty]
    private bool _isOptedIn;

    [ObservableProperty]
    private HostHealthState _state = HostHealthState.Disabled;

    [ObservableProperty]
    private string _stateLabel = "Off";

    [ObservableProperty]
    private IBrush _stateBadgeBrush = HostHealthFormatting.MutedBrush;

    [ObservableProperty]
    private string _cpuSummary = "CPU —";

    [ObservableProperty]
    private IBrush _cpuForeground = HostHealthFormatting.NormalTextBrush;

    [ObservableProperty]
    private string _memorySummary = "RAM —";

    [ObservableProperty]
    private IBrush _memoryForeground = HostHealthFormatting.NormalTextBrush;

    [ObservableProperty]
    private string _diskSummary = "Disk —";

    [ObservableProperty]
    private IBrush _diskForeground = HostHealthFormatting.NormalTextBrush;

    [ObservableProperty]
    private string _networkSummary = "Net —";

    [ObservableProperty]
    private string _loadSummary = "Load —";

    [ObservableProperty]
    private string _latencySummary = "—";

    [ObservableProperty]
    private string _statusDetail = string.Empty;

    [ObservableProperty]
    private string _hostnameDisplay = "—";

    [ObservableProperty]
    private string _osPrettyNameDisplay = "—";

    [ObservableProperty]
    private string _kernelInfoDisplay = "—";

    [ObservableProperty]
    private string _uptimeDisplay = "—";

    [ObservableProperty]
    private string _cpuCoreCountDisplay = "—";

    [ObservableProperty]
    private string _loadTripleDisplay = "—";

    [ObservableProperty]
    private string _swapSummaryDisplay = "—";

    [ObservableProperty]
    private string _lastUpdatedDisplay = "—";

    public HostHealthBarViewModel(bool isPolicyDisabled = false)
    {
        _isPolicyDisabled = isPolicyDisabled;
    }

    public ObservableCollection<DiskMountItemViewModel> Mounts { get; } = [];

    public ObservableCollection<NetworkInterfaceItemViewModel> NetworkInterfaces { get; } = [];

    public bool IsBarVisible => !IsPolicyDisabled && !IsFocusMode && HasActiveSshSession;

    public bool IsOptInPromptVisible => IsBarVisible && !IsOptedIn
        && State is HostHealthState.Disabled;

    public bool IsCollectingVisible => IsBarVisible && IsOptedIn && State == HostHealthState.Collecting;

    public bool IsMetricsVisible => IsBarVisible
        && State is HostHealthState.Healthy or HostHealthState.Warning or HostHealthState.Critical;

    public bool IsUnsupportedVisible => IsBarVisible && State == HostHealthState.Unsupported;

    public bool IsDisconnectedVisible => IsBarVisible && State == HostHealthState.Disconnected;

    public bool HasMounts => Mounts.Count > 0;

    public bool HasNetworkInterfaces => NetworkInterfaces.Count > 0;

    public void BindSession(HostHealthSessionEntry? entry, bool isPolicyDisabled)
    {
        IsPolicyDisabled = isPolicyDisabled;
        if (entry is null || isPolicyDisabled)
        {
            HasActiveSshSession = false;
            ActiveSessionId = string.Empty;
            HostDisplayName = string.Empty;
            EndpointLabel = string.Empty;
            IsOptedIn = false;
            ResetToState(HostHealthState.Disabled, isPolicyDisabled ? "Disabled by Enterprise Policy." : string.Empty);
            NotifyVisibilityChanged();
            return;
        }

        HasActiveSshSession = true;
        ActiveSessionId = entry.SessionId;
        HostDisplayName = entry.HostDisplayName;
        EndpointLabel = entry.EndpointLabel;
        IsOptedIn = entry.IsOptedIn;

        if (entry.LatestSnapshot is { } snap)
        {
            ApplySnapshot(snap);
        }
        else
        {
            ResetToState(
                entry.IsOptedIn ? HostHealthState.Collecting : HostHealthState.Disabled,
                entry.IsOptedIn ? "Collecting host health..." : "Opt-in agentless telemetry is off.");
        }

        NotifyVisibilityChanged();
    }

    public void ApplySnapshot(HostHealthSnapshot snapshot)
    {
        if (!string.Equals(snapshot.SessionId, ActiveSessionId, StringComparison.Ordinal))
        {
            return;
        }

        State = snapshot.State;
        StateLabel = HostHealthFormatting.GetStateLabel(snapshot.State);
        StateBadgeBrush = HostHealthFormatting.GetStateBrush(snapshot.State);
        StatusDetail = snapshot.StatusDetail ?? string.Empty;
        LastUpdatedDisplay = snapshot.CapturedUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);

        if (snapshot.State is HostHealthState.Healthy or HostHealthState.Warning or HostHealthState.Critical)
        {
            ApplyLiveMetrics(snapshot);
        }
        else
        {
            if (snapshot.State is HostHealthState.Disabled)
            {
                IsOptedIn = false;
            }

            ClearDetailCollections();
        }

        NotifyVisibilityChanged();
    }

    partial void OnIsPolicyDisabledChanged(bool value) => NotifyVisibilityChanged();

    partial void OnIsFocusModeChanged(bool value) => NotifyVisibilityChanged();

    partial void OnHasActiveSshSessionChanged(bool value) => NotifyVisibilityChanged();

    partial void OnIsOptedInChanged(bool value) => NotifyVisibilityChanged();

    partial void OnStateChanged(HostHealthState value) => NotifyVisibilityChanged();

    private void ApplyLiveMetrics(HostHealthSnapshot snapshot)
    {
        double memPct = HostHealthFormatting.GetMemoryPercent(snapshot);
        CpuSummary = string.Create(CultureInfo.InvariantCulture, $"CPU {snapshot.CpuPercent:F1}%");
        CpuForeground = HostHealthFormatting.GetThresholdBrush(snapshot.CpuPercent);

        MemorySummary = string.Create(
            CultureInfo.InvariantCulture,
            $"RAM {HostHealthFormatting.FormatBytes(snapshot.MemoryUsedBytes)}/{HostHealthFormatting.FormatBytes(snapshot.MemoryTotalBytes)} ({memPct:F0}%)");
        MemoryForeground = HostHealthFormatting.GetThresholdBrush(memPct);

        DiskMountHealth? primaryMount = HostHealthFormatting.GetPrimaryMount(snapshot);
        if (primaryMount is not null)
        {
            DiskSummary = string.Create(CultureInfo.InvariantCulture, $"Disk {primaryMount.MountPoint} {primaryMount.UsagePercent:F0}%");
            DiskForeground = HostHealthFormatting.GetThresholdBrush(primaryMount.UsagePercent);
        }
        else
        {
            DiskSummary = "Disk —";
            DiskForeground = HostHealthFormatting.NormalTextBrush;
        }

        NetworkSummary = string.Create(
            CultureInfo.InvariantCulture,
            $"Net ↓{HostHealthFormatting.FormatRate(snapshot.NetworkRxBytesPerSecond)} ↑{HostHealthFormatting.FormatRate(snapshot.NetworkTxBytesPerSecond)}");
        LoadSummary = string.Create(CultureInfo.InvariantCulture, $"Load {snapshot.Load1m:F2}");
        LatencySummary = string.Create(CultureInfo.InvariantCulture, $"{snapshot.LatencyMs:F0} ms");

        HostnameDisplay = !string.IsNullOrWhiteSpace(snapshot.Hostname) ? snapshot.Hostname : snapshot.HostDisplayName;
        OsPrettyNameDisplay = !string.IsNullOrWhiteSpace(snapshot.OsPrettyName) ? snapshot.OsPrettyName : "Linux (POSIX)";
        KernelInfoDisplay = !string.IsNullOrWhiteSpace(snapshot.KernelInfo) ? snapshot.KernelInfo : "—";
        UptimeDisplay = HostHealthFormatting.FormatUptime(snapshot.Uptime);
        CpuCoreCountDisplay = snapshot.CpuCoreCount > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{snapshot.CpuCoreCount} cores")
            : "—";
        LoadTripleDisplay = string.Create(
            CultureInfo.InvariantCulture,
            $"{snapshot.Load1m:F2} / {snapshot.Load5m:F2} / {snapshot.Load15m:F2}");
        SwapSummaryDisplay = snapshot.SwapTotalBytes > 0
            ? $"{HostHealthFormatting.FormatBytes(snapshot.SwapUsedBytes)} / {HostHealthFormatting.FormatBytes(snapshot.SwapTotalBytes)}"
            : "None";

        PopulateDetailCollections(snapshot);
    }

    private void PopulateDetailCollections(HostHealthSnapshot snapshot)
    {
        Mounts.Clear();
        foreach (DiskMountHealth mount in snapshot.Mounts.Take(8))
        {
            Mounts.Add(new DiskMountItemViewModel(
                mount.MountPoint,
                $"{HostHealthFormatting.FormatBytes(mount.UsedBytes)} / {HostHealthFormatting.FormatBytes(mount.TotalBytes)}",
                string.Create(CultureInfo.InvariantCulture, $"{mount.UsagePercent:F1}%"),
                HostHealthFormatting.GetThresholdBrush(mount.UsagePercent)));
        }

        NetworkInterfaces.Clear();
        if (snapshot.NetworkInterfaces is not null)
        {
            foreach (NetworkInterfaceHealth iface in snapshot.NetworkInterfaces.Take(6))
            {
                NetworkInterfaces.Add(new NetworkInterfaceItemViewModel(
                    iface.InterfaceName,
                    $"↓ {HostHealthFormatting.FormatRate(iface.RxBytesPerSecond)}",
                    $"↑ {HostHealthFormatting.FormatRate(iface.TxBytesPerSecond)}"));
            }
        }

        OnPropertyChanged(nameof(HasMounts));
        OnPropertyChanged(nameof(HasNetworkInterfaces));
    }

    private void ResetToState(HostHealthState state, string detail)
    {
        State = state;
        StateLabel = HostHealthFormatting.GetStateLabel(state);
        StateBadgeBrush = HostHealthFormatting.GetStateBrush(state);
        StatusDetail = detail;
        CpuSummary = "CPU —";
        CpuForeground = HostHealthFormatting.NormalTextBrush;
        MemorySummary = "RAM —";
        MemoryForeground = HostHealthFormatting.NormalTextBrush;
        DiskSummary = "Disk —";
        DiskForeground = HostHealthFormatting.NormalTextBrush;
        NetworkSummary = "Net —";
        LoadSummary = "Load —";
        LatencySummary = "—";
        HostnameDisplay = HostDisplayName;
        OsPrettyNameDisplay = "—";
        KernelInfoDisplay = "—";
        UptimeDisplay = "—";
        CpuCoreCountDisplay = "—";
        LoadTripleDisplay = "—";
        SwapSummaryDisplay = "—";
        LastUpdatedDisplay = "—";
        ClearDetailCollections();
    }

    private void ClearDetailCollections()
    {
        Mounts.Clear();
        NetworkInterfaces.Clear();
        OnPropertyChanged(nameof(HasMounts));
        OnPropertyChanged(nameof(HasNetworkInterfaces));
    }

    private void NotifyVisibilityChanged()
    {
        OnPropertyChanged(nameof(IsBarVisible));
        OnPropertyChanged(nameof(IsOptInPromptVisible));
        OnPropertyChanged(nameof(IsCollectingVisible));
        OnPropertyChanged(nameof(IsMetricsVisible));
        OnPropertyChanged(nameof(IsUnsupportedVisible));
        OnPropertyChanged(nameof(IsDisconnectedVisible));
    }
}
