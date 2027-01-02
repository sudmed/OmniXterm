using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Sftp;
using OmniXterm.UI.ViewModels.Collections;

namespace OmniXterm.UI.ViewModels.Sftp;

public sealed partial class SftpBrowserViewModel : ObservableObject, IDisposable
{
    private readonly ITransferQueue _transferQueue;
    private readonly List<SftpFileItemViewModel> _allCurrentEntries = [];
    private CancellationTokenSource? _navigationCts;
    private SshSessionBinding? _activeBinding;
    private bool _disposed;

    [ObservableProperty]
    private bool _isBoundToSshSession;

    [ObservableProperty]
    private string _sessionLabel = "No active SSH session";

    [ObservableProperty]
    private string _currentPath = "/";

    [ObservableProperty]
    private string _editablePath = "/";

    [ObservableProperty]
    private string _filterText = string.Empty;

    [ObservableProperty]
    private bool _showHiddenFiles;

    [ObservableProperty]
    private bool _followTerminalFolder = true;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusMessage = "Connect or focus an SSH tab to browse remote files.";

    [ObservableProperty]
    private SftpFileItemViewModel? _selectedEntry;

    public SftpBrowserViewModel(ITransferQueue transferQueue)
    {
        ArgumentNullException.ThrowIfNull(transferQueue);
        _transferQueue = transferQueue;
        TransferStrip = new TransferQueueStripViewModel(transferQueue);
        _transferQueue.ProgressChanged += OnTransferQueueProgressChanged;
    }

    public RangeObservableCollection<SftpFileItemViewModel> VisibleEntries { get; } = [];

    public TransferQueueStripViewModel TransferStrip { get; }

    public SshSessionBinding? ActiveBinding => _activeBinding;

    public bool IsEmptyStateVisible => !IsBoundToSshSession;

    public bool HasFilterText => !string.IsNullOrWhiteSpace(FilterText);

    public bool HasSelectedEntry => SelectedEntry is not null && !SelectedEntry.IsParentLink;

    public bool HasSelectedFile => SelectedEntry is { IsDirectory: false, IsParentLink: false };

    public async Task<bool> BindSessionAsync(SshSessionBinding? binding, CancellationToken ct = default)
    {
        CancelInFlightNavigation();
        _activeBinding = binding;

        if (binding is null || binding.IsDisposed)
        {
            ClearBindingState("Connect or focus an SSH tab to browse remote files.");
            return false;
        }

        SessionLabel = binding.EndpointLabel;
        IsBusy = true;
        StatusMessage = $"Opening SFTP on {binding.DisplayName}...";

        try
        {
            ISftpClient client = await binding.GetOrOpenSftpClientAsync(ct).ConfigureAwait(true);
            if (!ReferenceEquals(_activeBinding, binding))
            {
                return false;
            }

            IsBoundToSshSession = true;
            OnPropertyChanged(nameof(IsEmptyStateVisible));

            string initialPath = await ResolveInitialDirectoryAsync(binding, client, ct).ConfigureAwait(true);
            await NavigateToAsync(initialPath, ct).ConfigureAwait(true);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed opening SFTP for '{binding.DisplayName}': {ex.Message}");
            ClearBindingState($"SFTP unavailable for {binding.DisplayName}: {ex.Message}");
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task NavigateToAsync(string remotePath, CancellationToken ct = default)
    {
        SshSessionBinding? binding = _activeBinding;
        if (binding is null || binding.IsDisposed || string.IsNullOrWhiteSpace(remotePath))
        {
            return;
        }

        string normalized = RemotePathHelper.NormalizeRemotePath(remotePath);
        CancellationTokenSource navCts = ReplaceNavigationCts(ct);
        IsBusy = true;

        try
        {
            ISftpClient client = await binding.GetOrOpenSftpClientAsync(navCts.Token).ConfigureAwait(true);
            IReadOnlyList<RemoteFileEntry> entries = await client
                .ListDirectoryAsync(normalized, navCts.Token)
                .ConfigureAwait(true);

            if (navCts.IsCancellationRequested || !ReferenceEquals(_activeBinding, binding))
            {
                return;
            }

            CurrentPath = normalized;
            EditablePath = normalized;
            binding.LastKnownDirectory = normalized;

            RebuildEntriesList(normalized, entries);
            StatusMessage = $"{entries.Count} item(s) in {normalized}";
        }
        catch (OperationCanceledException)
        {
            Debug.WriteLine($"SFTP navigation to '{normalized}' cancelled.");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"SFTP navigation to '{normalized}' failed: {ex.Message}");
            StatusMessage = $"Cannot open '{normalized}': {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public Task NavigateUpAsync(CancellationToken ct = default)
    {
        string parent = RemotePathHelper.GetRemoteParentPath(CurrentPath);
        return NavigateToAsync(parent, ct);
    }

    public Task RefreshAsync(CancellationToken ct = default) => NavigateToAsync(CurrentPath, ct);

    public void ToggleHiddenFiles() => ShowHiddenFiles = !ShowHiddenFiles;

    public void ClearFilter() => FilterText = string.Empty;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _transferQueue.ProgressChanged -= OnTransferQueueProgressChanged;
        CancelInFlightNavigation();
        TransferStrip.Dispose();
    }

    partial void OnFilterTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasFilterText));
        ApplyVisibleFilter();
    }

    partial void OnShowHiddenFilesChanged(bool value) => ApplyVisibleFilter();

    partial void OnSelectedEntryChanged(SftpFileItemViewModel? value)
    {
        OnPropertyChanged(nameof(HasSelectedEntry));
        OnPropertyChanged(nameof(HasSelectedFile));
    }
}
