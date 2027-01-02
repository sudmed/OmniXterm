using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using OmniXterm.Contracts.Protocols;

namespace OmniXterm.UI.ViewModels.Sftp;

public sealed partial class TransferItemViewModel : ObservableObject
{
    [ObservableProperty]
    private TransferState _state;

    [ObservableProperty]
    private long _bytesTransferred;

    [ObservableProperty]
    private long _totalBytes;

    [ObservableProperty]
    private double _bytesPerSecond;

    [ObservableProperty]
    private TimeSpan? _estimatedRemaining;

    [ObservableProperty]
    private string? _errorMessage;

    public TransferItemViewModel(TransferProgress progress)
    {
        TransferId = progress.TransferId;
        Direction = progress.Direction;
        SourcePath = progress.SourcePath;
        DestinationPath = progress.DestinationPath;
        FileName = ExtractDisplayName(progress.SourcePath);
        Apply(progress);
    }

    public string TransferId { get; }

    public TransferDirection Direction { get; }

    public string SourcePath { get; }

    public string DestinationPath { get; }

    public string FileName { get; }

    public string DirectionArrow => Direction switch
    {
        TransferDirection.Upload => "↑",
        TransferDirection.Download => "↓",
        TransferDirection.RemoteToRemote => "⇄",
        _ => "→",
    };

    public double ProgressPercent => TotalBytes > 0
        ? Math.Clamp((double)BytesTransferred / TotalBytes * 100.0, 0.0, 100.0)
        : State == TransferState.Completed ? 100.0 : 0.0;

    public bool CanPause => State is TransferState.Running or TransferState.Queued;

    public bool CanResume => State == TransferState.Paused;

    public bool CanCancel => State is TransferState.Running or TransferState.Queued or TransferState.Paused;

    public bool CanRetry => State is TransferState.Failed or TransferState.Canceled;

    public bool IsActive => State is TransferState.Running or TransferState.Queued or TransferState.Paused;

    public string SpeedDisplay => BytesPerSecond <= 0
        ? string.Empty
        : $"{SftpFileItemViewModel.FormatByteSize((long)BytesPerSecond)}/s";

    public string EtaDisplay => EstimatedRemaining is { TotalSeconds: >= 1 } eta
        ? $"ETA {eta:mm\\:ss}"
        : string.Empty;

    public string SummaryLine
    {
        get
        {
            if (State == TransferState.Failed && !string.IsNullOrWhiteSpace(ErrorMessage))
            {
                return $"Failed: {ErrorMessage}";
            }

            if (State == TransferState.Completed)
            {
                return $"Done ({SftpFileItemViewModel.FormatByteSize(TotalBytes > 0 ? TotalBytes : BytesTransferred)})";
            }

            string pct = string.Format(CultureInfo.InvariantCulture, "{0:0}%", ProgressPercent);
            string speed = SpeedDisplay;
            string eta = EtaDisplay;
            string tail = string.Join(" • ", new[] { speed, eta }.Where(static s => !string.IsNullOrEmpty(s)));
            return string.IsNullOrEmpty(tail) ? $"{State} {pct}" : $"{pct} • {tail}";
        }
    }

    public void Apply(TransferProgress progress)
    {
        State = progress.State;
        BytesTransferred = progress.BytesTransferred;
        TotalBytes = progress.TotalBytes;
        BytesPerSecond = progress.BytesPerSecond;
        EstimatedRemaining = progress.EstimatedRemaining;
        ErrorMessage = progress.ErrorMessage;

        OnPropertyChanged(nameof(ProgressPercent));
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(CanResume));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(SpeedDisplay));
        OnPropertyChanged(nameof(EtaDisplay));
        OnPropertyChanged(nameof(SummaryLine));
    }

    private static string ExtractDisplayName(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "file";
        }

        int slash = path.LastIndexOfAny(['/', '\\']);
        return slash >= 0 && slash + 1 < path.Length ? path[(slash + 1)..] : path;
    }
}

public sealed partial class TransferQueueStripViewModel : ObservableObject, IDisposable
{
    private readonly ITransferQueue _transferQueue;
    private readonly Dictionary<string, TransferItemViewModel> _index = new(StringComparer.Ordinal);
    private bool _disposed;

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private TransferItemViewModel? _primaryTransfer;

    [ObservableProperty]
    private string _headerSummary = "No transfers";

    [ObservableProperty]
    private bool _hasTransfers;

    [ObservableProperty]
    private bool _hasActiveTransfers;

    public TransferQueueStripViewModel(ITransferQueue transferQueue)
    {
        ArgumentNullException.ThrowIfNull(transferQueue);
        _transferQueue = transferQueue;
        _transferQueue.ProgressChanged += OnQueueProgressChanged;

        foreach (TransferProgress snapshot in _transferQueue.GetSnapshot())
        {
            ApplyProgressOnUiThread(snapshot);
        }
    }

    public ObservableCollection<TransferItemViewModel> Items { get; } = [];

    public string ExpandToggleGlyph => IsExpanded ? "▾" : "▴";

    public void ToggleExpanded()
    {
        IsExpanded = !IsExpanded;
        OnPropertyChanged(nameof(ExpandToggleGlyph));
    }

    public void Pause(string transferId) => _transferQueue.Pause(transferId);

    public void Resume(string transferId) => _transferQueue.Resume(transferId);

    public void Cancel(string transferId) => _transferQueue.Cancel(transferId);

    public void Retry(string transferId) => _transferQueue.Retry(transferId);

    public void ClearCompleted()
    {
        _transferQueue.ClearCompleted();
        for (int i = Items.Count - 1; i >= 0; i--)
        {
            if (!Items[i].IsActive)
            {
                _index.Remove(Items[i].TransferId);
                Items.RemoveAt(i);
            }
        }

        RefreshSummary();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _transferQueue.ProgressChanged -= OnQueueProgressChanged;
    }

    private void OnQueueProgressChanged(TransferProgress progress)
    {
        if (_disposed)
        {
            return;
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            ApplyProgressOnUiThread(progress);
        }
        else
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed)
                {
                    ApplyProgressOnUiThread(progress);
                }
            });
        }
    }

    private void ApplyProgressOnUiThread(TransferProgress progress)
    {
        if (_index.TryGetValue(progress.TransferId, out TransferItemViewModel? existing))
        {
            existing.Apply(progress);
        }
        else
        {
            var created = new TransferItemViewModel(progress);
            _index[progress.TransferId] = created;
            Items.Insert(0, created);
        }

        RefreshSummary();
    }

    private void RefreshSummary()
    {
        HasTransfers = Items.Count > 0;
        TransferItemViewModel? active = Items.FirstOrDefault(static item => item.IsActive);
        int activeCount = Items.Count(static item => item.IsActive);
        HasActiveTransfers = activeCount > 0;
        PrimaryTransfer = active ?? Items.FirstOrDefault();

        if (!HasTransfers)
        {
            HeaderSummary = "No transfers";
            return;
        }

        if (activeCount > 0)
        {
            double totalSpeed = Items.Where(static i => i.State == TransferState.Running).Sum(static i => i.BytesPerSecond);
            string speedPart = totalSpeed > 0
                ? $" • {SftpFileItemViewModel.FormatByteSize((long)totalSpeed)}/s"
                : string.Empty;
            HeaderSummary = $"{activeCount} active{speedPart}";
            return;
        }

        HeaderSummary = $"{Items.Count} completed";
    }
}
