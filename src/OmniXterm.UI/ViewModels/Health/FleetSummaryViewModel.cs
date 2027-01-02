using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;

namespace OmniXterm.UI.ViewModels.Health;

public enum FleetSortField
{
    Host = 0,
    State = 1,
    Cpu = 2,
    Memory = 3,
    Disk = 4,
    Network = 5,
    Load = 6,
    Latency = 7,
}

public sealed record FleetHostRowViewModel(
    string SessionId,
    string HostDisplayName,
    string EndpointLabel,
    string TagsDisplay,
    HostHealthState State,
    string StateLabel,
    IBrush StateBrush,
    double CpuValue,
    string CpuText,
    IBrush CpuBrush,
    double MemoryPercentValue,
    string MemoryText,
    IBrush MemoryBrush,
    double DiskPercentValue,
    string DiskText,
    IBrush DiskBrush,
    double NetworkTotalBps,
    string NetworkText,
    double LoadValue,
    string LoadText,
    double LatencyValue,
    string LatencyText,
    string UpdatedText,
    bool IsOptedIn,
    bool CanToggle,
    string ToggleLabel,
    Action? FocusSessionAction);

public sealed partial class FleetSummaryViewModel : ObservableObject, IDisposable
{
    private readonly HostHealthFleetRegistry _registry;
    private readonly IPolicyService _policyService;
    private bool _disposed;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private FleetSortField _sortField = FleetSortField.Host;

    [ObservableProperty]
    private bool _sortDescending;

    [ObservableProperty]
    private FleetHostRowViewModel? _selectedRow;

    [ObservableProperty]
    private string _summaryText = "No active SSH sessions.";

    [ObservableProperty]
    private bool _isPolicyDisabled;

    public FleetSummaryViewModel(HostHealthFleetRegistry registry, IPolicyService policyService)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(policyService);

        _registry = registry;
        _policyService = policyService;
        _isPolicyDisabled = policyService.Current.DisableHostHealthProbes;

        _registry.SessionsChanged += OnRegistryChanged;
        _registry.SnapshotUpdated += OnSnapshotUpdated;
        RebuildRows();
    }

    public ObservableCollection<FleetHostRowViewModel> Rows { get; } = [];

    public IReadOnlyList<FleetSortField> AvailableSortFields { get; } = Enum.GetValues<FleetSortField>();

    public bool CanProbe => !IsPolicyDisabled;

    public string SortDirectionLabel => SortDescending ? "Desc ↓" : "Asc ↑";

    public bool HasRows => Rows.Count > 0;

    public bool IsEmpty => Rows.Count == 0;

    public void ToggleSortDirection() => SortDescending = !SortDescending;

    public void RebuildRows()
    {
        if (_disposed)
        {
            return;
        }

        IsPolicyDisabled = _policyService.Current.DisableHostHealthProbes;
        IReadOnlyList<HostHealthSessionEntry> all = _registry.GetAllSessions();
        string query = SearchText.Trim();
        string? selectedId = SelectedRow?.SessionId;

        List<FleetHostRowViewModel> projected = all
            .Select(entry => BuildRow(entry, IsPolicyDisabled))
            .Where(row => MatchesFilter(row, query))
            .ToList();

        IEnumerable<FleetHostRowViewModel> ordered = ApplySort(projected);

        Rows.Clear();
        FleetHostRowViewModel? nextSelection = null;
        foreach (FleetHostRowViewModel row in ordered)
        {
            Rows.Add(row);
            if (selectedId is not null && string.Equals(row.SessionId, selectedId, StringComparison.Ordinal))
            {
                nextSelection = row;
            }
        }

        SelectedRow = nextSelection ?? (Rows.Count > 0 ? Rows[0] : null);
        SummaryText = BuildSummaryText(all);
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CanProbe));
    }

    public void FocusRow(FleetHostRowViewModel? row) => row?.FocusSessionAction?.Invoke();

    public Task ToggleSessionHealthAsync(FleetHostRowViewModel? row, CancellationToken ct = default)
    {
        if (row is null || IsPolicyDisabled)
        {
            return Task.CompletedTask;
        }

        return row.IsOptedIn
            ? _registry.DisableSessionAsync(row.SessionId, ct)
            : _registry.EnableSessionAsync(row.SessionId, ct: ct);
    }

    public Task RefreshAllAsync(CancellationToken ct = default) =>
        IsPolicyDisabled ? Task.CompletedTask : _registry.RefreshAllEnabledAsync(ct);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _registry.SessionsChanged -= OnRegistryChanged;
        _registry.SnapshotUpdated -= OnSnapshotUpdated;
    }

    partial void OnSearchTextChanged(string value) => RebuildRows();

    partial void OnSortFieldChanged(FleetSortField value) => RebuildRows();

    partial void OnSortDescendingChanged(bool value)
    {
        OnPropertyChanged(nameof(SortDirectionLabel));
        RebuildRows();
    }

    partial void OnIsPolicyDisabledChanged(bool value) => OnPropertyChanged(nameof(CanProbe));

    private void OnRegistryChanged() => PostRebuild();

    private void OnSnapshotUpdated(HostHealthSnapshot snapshot) => PostRebuild();

    private void PostRebuild()
    {
        if (_disposed)
        {
            return;
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            RebuildRows();
        }
        else
        {
            Dispatcher.UIThread.Post(RebuildRows);
        }
    }

    private static FleetHostRowViewModel BuildRow(HostHealthSessionEntry entry, bool isPolicyDisabled)
    {
        HostHealthSnapshot? snap = entry.LatestSnapshot;
        HostHealthState state = snap?.State ?? (entry.IsOptedIn ? HostHealthState.Collecting : HostHealthState.Disabled);
        bool hasMetrics = snap is not null
            && state is HostHealthState.Healthy or HostHealthState.Warning or HostHealthState.Critical;

        double cpu = hasMetrics ? snap!.CpuPercent : -1;
        double memPct = hasMetrics ? HostHealthFormatting.GetMemoryPercent(snap) : -1;
        DiskMountHealth? primaryMount = hasMetrics ? HostHealthFormatting.GetPrimaryMount(snap) : null;
        double diskPct = primaryMount?.UsagePercent ?? -1;
        double netTotal = hasMetrics ? snap!.NetworkRxBytesPerSecond + snap.NetworkTxBytesPerSecond : -1;
        double load = hasMetrics ? snap!.Load1m : -1;
        double latency = hasMetrics ? snap!.LatencyMs : -1;

        return new FleetHostRowViewModel(
            SessionId: entry.SessionId,
            HostDisplayName: entry.HostDisplayName,
            EndpointLabel: entry.EndpointLabel,
            TagsDisplay: entry.Tags.Count > 0 ? string.Join(", ", entry.Tags) : string.Empty,
            State: state,
            StateLabel: HostHealthFormatting.GetStateLabel(state),
            StateBrush: HostHealthFormatting.GetStateBrush(state),
            CpuValue: cpu,
            CpuText: hasMetrics ? string.Create(CultureInfo.InvariantCulture, $"{snap!.CpuPercent:F1}%") : "—",
            CpuBrush: hasMetrics ? HostHealthFormatting.GetThresholdBrush(snap!.CpuPercent) : HostHealthFormatting.MutedBrush,
            MemoryPercentValue: memPct,
            MemoryText: hasMetrics
                ? string.Create(CultureInfo.InvariantCulture, $"{HostHealthFormatting.FormatBytes(snap!.MemoryUsedBytes)} ({memPct:F0}%)")
                : "—",
            MemoryBrush: hasMetrics ? HostHealthFormatting.GetThresholdBrush(memPct) : HostHealthFormatting.MutedBrush,
            DiskPercentValue: diskPct,
            DiskText: primaryMount is not null
                ? string.Create(CultureInfo.InvariantCulture, $"{primaryMount.MountPoint} {primaryMount.UsagePercent:F0}%")
                : "—",
            DiskBrush: primaryMount is not null ? HostHealthFormatting.GetThresholdBrush(primaryMount.UsagePercent) : HostHealthFormatting.MutedBrush,
            NetworkTotalBps: netTotal,
            NetworkText: hasMetrics
                ? $"↓{HostHealthFormatting.FormatRate(snap!.NetworkRxBytesPerSecond)} ↑{HostHealthFormatting.FormatRate(snap.NetworkTxBytesPerSecond)}"
                : "—",
            LoadValue: load,
            LoadText: hasMetrics ? string.Create(CultureInfo.InvariantCulture, $"{snap!.Load1m:F2}") : "—",
            LatencyValue: latency,
            LatencyText: hasMetrics ? string.Create(CultureInfo.InvariantCulture, $"{snap!.LatencyMs:F0} ms") : "—",
            UpdatedText: snap is not null ? snap.CapturedUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) : "—",
            IsOptedIn: entry.IsOptedIn,
            CanToggle: !isPolicyDisabled,
            ToggleLabel: entry.IsOptedIn ? "Stop" : "Enable",
            FocusSessionAction: entry.FocusSessionAction);
    }

    private static bool MatchesFilter(FleetHostRowViewModel row, string query) =>
        string.IsNullOrEmpty(query)
        || row.HostDisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
        || row.EndpointLabel.Contains(query, StringComparison.OrdinalIgnoreCase)
        || row.TagsDisplay.Contains(query, StringComparison.OrdinalIgnoreCase)
        || row.StateLabel.Contains(query, StringComparison.OrdinalIgnoreCase);

    private IEnumerable<FleetHostRowViewModel> ApplySort(List<FleetHostRowViewModel> items) => SortField switch
    {
        FleetSortField.State => SortDescending
            ? items.OrderByDescending(static r => r.State).ThenBy(static r => r.HostDisplayName, StringComparer.OrdinalIgnoreCase)
            : items.OrderBy(static r => r.State).ThenBy(static r => r.HostDisplayName, StringComparer.OrdinalIgnoreCase),
        FleetSortField.Cpu => SortDescending
            ? items.OrderByDescending(static r => r.CpuValue)
            : items.OrderBy(static r => r.CpuValue),
        FleetSortField.Memory => SortDescending
            ? items.OrderByDescending(static r => r.MemoryPercentValue)
            : items.OrderBy(static r => r.MemoryPercentValue),
        FleetSortField.Disk => SortDescending
            ? items.OrderByDescending(static r => r.DiskPercentValue)
            : items.OrderBy(static r => r.DiskPercentValue),
        FleetSortField.Network => SortDescending
            ? items.OrderByDescending(static r => r.NetworkTotalBps)
            : items.OrderBy(static r => r.NetworkTotalBps),
        FleetSortField.Load => SortDescending
            ? items.OrderByDescending(static r => r.LoadValue)
            : items.OrderBy(static r => r.LoadValue),
        FleetSortField.Latency => SortDescending
            ? items.OrderByDescending(static r => r.LatencyValue)
            : items.OrderBy(static r => r.LatencyValue),
        _ => SortDescending
            ? items.OrderByDescending(static r => r.HostDisplayName, StringComparer.OrdinalIgnoreCase)
            : items.OrderBy(static r => r.HostDisplayName, StringComparer.OrdinalIgnoreCase),
    };

    private static string BuildSummaryText(IReadOnlyList<HostHealthSessionEntry> all)
    {
        if (all.Count == 0)
        {
            return "No active SSH sessions.";
        }

        int healthy = all.Count(static e => e.LatestSnapshot?.State == HostHealthState.Healthy);
        int warning = all.Count(static e => e.LatestSnapshot?.State == HostHealthState.Warning);
        int critical = all.Count(static e => e.LatestSnapshot?.State == HostHealthState.Critical);
        int unsupported = all.Count(static e => e.LatestSnapshot?.State == HostHealthState.Unsupported);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{all.Count} SSH session(s) • {healthy} Healthy • {warning} Warning • {critical} Critical • {unsupported} Unsupported");
    }
}
