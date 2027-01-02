using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Sftp;
using OmniXterm.UI.ViewModels.Collections;

namespace OmniXterm.UI.ViewModels.Sftp;

public sealed record CommanderSourceOption(
    string Id,
    string DisplayName,
    bool IsLocal,
    SshSessionBinding? RemoteBinding = null)
{
    public const string LocalId = "__local__";

    public static CommanderSourceOption Local { get; } = new(LocalId, "Local Filesystem", IsLocal: true);

    public override string ToString() => DisplayName;
}

public sealed partial class SftpCommanderPaneViewModel : ObservableObject
{
    private readonly List<SftpFileItemViewModel> _rawEntries = [];

    [ObservableProperty]
    private CommanderSourceOption _selectedSource;

    [ObservableProperty]
    private string _currentPath = string.Empty;

    [ObservableProperty]
    private string _editablePath = string.Empty;

    [ObservableProperty]
    private bool _showHiddenFiles;

    [ObservableProperty]
    private bool _isActive;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusText = "Ready";

    [ObservableProperty]
    private SftpFileItemViewModel? _selectedEntry;

    public SftpCommanderPaneViewModel(
        string paneId,
        IEnumerable<CommanderSourceOption> sources,
        CommanderSourceOption initialSource)
    {
        PaneId = paneId;
        foreach (CommanderSourceOption option in sources)
        {
            AvailableSources.Add(option);
        }

        _selectedSource = initialSource;
    }

    public string PaneId { get; }

    public ObservableCollection<CommanderSourceOption> AvailableSources { get; } = [];

    public RangeObservableCollection<SftpFileItemViewModel> VisibleEntries { get; } = [];

    public bool IsLocal => SelectedSource.IsLocal;

    public SshSessionBinding? RemoteBinding => SelectedSource.RemoteBinding;

    public async Task InitializeAsync(string? initialPath = null, CancellationToken ct = default)
    {
        if (IsLocal)
        {
            string localStart = !string.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath)
                ? Path.GetFullPath(initialPath)
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrWhiteSpace(localStart) || !Directory.Exists(localStart))
            {
                localStart = Path.GetPathRoot(Environment.CurrentDirectory) ?? "C:\\";
            }

            await NavigateToAsync(localStart, ct).ConfigureAwait(true);
            return;
        }

        SshSessionBinding? binding = RemoteBinding;
        if (binding is null || binding.IsDisposed)
        {
            StatusText = "SSH session disconnected.";
            VisibleEntries.Clear();
            return;
        }

        try
        {
            ISftpClient client = await binding.GetOrOpenSftpClientAsync(ct).ConfigureAwait(true);
            string remoteStart = !string.IsNullOrWhiteSpace(initialPath)
                ? initialPath
                : !string.IsNullOrWhiteSpace(binding.LastKnownDirectory)
                    ? binding.LastKnownDirectory
                    : await client.GetWorkingDirectoryAsync(ct).ConfigureAwait(true);
            await NavigateToAsync(string.IsNullOrWhiteSpace(remoteStart) ? "/" : remoteStart, ct).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            StatusText = $"SFTP error: {ex.Message}";
        }
    }

    public async Task NavigateToAsync(string path, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        IsBusy = true;
        try
        {
            if (IsLocal)
            {
                LoadLocalDirectory(path);
            }
            else
            {
                await LoadRemoteDirectoryAsync(path, ct).ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Commander pane '{PaneId}' navigation failed: {ex.Message}");
            StatusText = $"Error: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public Task NavigateUpAsync(CancellationToken ct = default)
    {
        if (IsLocal)
        {
            DirectoryInfo? parent = Directory.GetParent(CurrentPath);
            return parent is not null ? NavigateToAsync(parent.FullName, ct) : Task.CompletedTask;
        }

        string remoteParent = RemotePathHelper.GetRemoteParentPath(CurrentPath);
        return NavigateToAsync(remoteParent, ct);
    }

    public Task RefreshAsync(CancellationToken ct = default) => NavigateToAsync(CurrentPath, ct);

    public async Task<bool> CreateFolderAsync(string name, CancellationToken ct = default)
    {
        string trimmed = name.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return false;
        }

        try
        {
            RemotePathHelper.ValidateRemoteEntryName(trimmed);
            if (IsLocal)
            {
                string target = RemotePathHelper.ResolveSafeLocalPath(CurrentPath, trimmed);
                Directory.CreateDirectory(target);
            }
            else if (RemoteBinding is { } binding)
            {
                ISftpClient client = await binding.GetOrOpenSftpClientAsync(ct).ConfigureAwait(true);
                string target = RemotePathHelper.CombineRemotePath(CurrentPath, trimmed);
                await client.CreateDirectoryAsync(target, recursive: false, ct).ConfigureAwait(true);
            }

            await RefreshAsync(ct).ConfigureAwait(true);
            StatusText = $"Created folder '{trimmed}'.";
            return true;
        }
        catch (Exception ex)
        {
            StatusText = $"Mkdir failed: {ex.Message}";
            return false;
        }
    }

    public async Task<bool> DeleteSelectedAsync(CancellationToken ct = default)
    {
        SftpFileItemViewModel? item = SelectedEntry;
        if (item is null || item.IsParentLink)
        {
            return false;
        }

        try
        {
            if (IsLocal)
            {
                if (item.IsDirectory)
                {
                    Directory.Delete(item.FullPath, recursive: true);
                }
                else
                {
                    File.Delete(item.FullPath);
                }
            }
            else if (RemoteBinding is { } binding)
            {
                ISftpClient client = await binding.GetOrOpenSftpClientAsync(ct).ConfigureAwait(true);
                await client.DeleteAsync(item.FullPath, recursive: item.IsDirectory, ct).ConfigureAwait(true);
            }

            await RefreshAsync(ct).ConfigureAwait(true);
            StatusText = $"Deleted '{item.Name}'.";
            return true;
        }
        catch (Exception ex)
        {
            StatusText = $"Delete failed: {ex.Message}";
            return false;
        }
    }

    public void ToggleHiddenFiles() => ShowHiddenFiles = !ShowHiddenFiles;

    partial void OnShowHiddenFilesChanged(bool value) => ApplyFilter();

    private void LoadLocalDirectory(string localPath)
    {
        string full = Path.GetFullPath(localPath);
        var dir = new DirectoryInfo(full);
        if (!dir.Exists)
        {
            throw new DirectoryNotFoundException($"Directory not found: '{full}'.");
        }

        _rawEntries.Clear();
        if (dir.Parent is not null)
        {
            _rawEntries.Add(SftpFileItemViewModel.CreateParentEntry(dir.Parent.FullName, isLocal: true));
        }

        IEnumerable<FileSystemInfo> children = dir.EnumerateFileSystemInfos()
            .OrderByDescending(static info => info is DirectoryInfo)
            .ThenBy(static info => info.Name, StringComparer.OrdinalIgnoreCase);

        foreach (FileSystemInfo info in children)
        {
            _rawEntries.Add(SftpFileItemViewModel.FromLocal(info));
        }

        CurrentPath = dir.FullName;
        EditablePath = dir.FullName;
        ApplyFilter();
        StatusText = $"{VisibleEntries.Count} item(s)";
    }

    private async Task LoadRemoteDirectoryAsync(string remotePath, CancellationToken ct)
    {
        SshSessionBinding? binding = RemoteBinding;
        if (binding is null || binding.IsDisposed)
        {
            throw new InvalidOperationException("No active SSH session bound to this pane.");
        }

        string normalized = RemotePathHelper.NormalizeRemotePath(remotePath);
        ISftpClient client = await binding.GetOrOpenSftpClientAsync(ct).ConfigureAwait(true);
        IReadOnlyList<RemoteFileEntry> entries = await client.ListDirectoryAsync(normalized, ct).ConfigureAwait(true);

        _rawEntries.Clear();
        if (normalized != "/")
        {
            _rawEntries.Add(SftpFileItemViewModel.CreateParentEntry(
                RemotePathHelper.GetRemoteParentPath(normalized), isLocal: false));
        }

        foreach (RemoteFileEntry entry in entries
            .OrderByDescending(static e => e.IsDirectory)
            .ThenBy(static e => e.Name, StringComparer.OrdinalIgnoreCase))
        {
            _rawEntries.Add(SftpFileItemViewModel.FromRemote(entry));
        }

        CurrentPath = normalized;
        EditablePath = normalized;
        ApplyFilter();
        StatusText = $"{entries.Count} item(s)";
    }

    private void ApplyFilter()
    {
        var items = new List<SftpFileItemViewModel>(_rawEntries.Count);
        foreach (SftpFileItemViewModel item in _rawEntries)
        {
            if (item.IsParentLink || ShowHiddenFiles || !item.IsHidden)
            {
                items.Add(item);
            }
        }

        string? previouslySelectedPath = SelectedEntry?.FullPath;
        VisibleEntries.ReplaceAll(items);
        if (!string.IsNullOrEmpty(previouslySelectedPath))
        {
            SelectedEntry = items.FirstOrDefault(
                i => string.Equals(i.FullPath, previouslySelectedPath, StringComparison.Ordinal));
        }
    }
}
