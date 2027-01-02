using System.Diagnostics;
using Avalonia.Threading;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Sftp;

namespace OmniXterm.UI.ViewModels.Sftp;

public sealed partial class SftpBrowserViewModel
{
    public async Task HandleTerminalWorkingDirectoryChangedAsync(
        string? rawOsc7Payload,
        CancellationToken ct = default)
    {
        if (!FollowTerminalFolder || !IsBoundToSshSession || _activeBinding is null)
        {
            return;
        }

        if (!Osc7PathDecoder.TryDecodePosixPath(rawOsc7Payload, out string targetPath))
        {
            return;
        }

        _activeBinding.HasReceivedValidOsc7 = true;
        if (string.Equals(targetPath, CurrentPath, StringComparison.Ordinal))
        {
            return;
        }

        await NavigateToAsync(targetPath, ct).ConfigureAwait(true);
    }

    public async Task HandlePassivePromptLineAsync(string? renderedLine, CancellationToken ct = default)
    {
        SshSessionBinding? binding = _activeBinding;
        if (!FollowTerminalFolder
            || !IsBoundToSshSession
            || binding is null
            || binding.IsDisposed
            || binding.HasReceivedValidOsc7)
        {
            return;
        }

        string? homeHint = binding.InitialHomeDirectory ?? binding.LastKnownDirectory;
        if (!Osc7PathDecoder.TryExtractPassivePromptPath(renderedLine, homeHint, out string promptPath))
        {
            return;
        }

        if (string.Equals(promptPath, binding.LastPassivePromptPath, StringComparison.Ordinal))
        {
            return;
        }

        binding.LastPassivePromptPath = promptPath;
        if (!string.Equals(promptPath, CurrentPath, StringComparison.Ordinal))
        {
            await NavigateToAsync(promptPath, ct).ConfigureAwait(true);
        }
    }

    public async Task TryFollowViaNonIntrusiveFallbackAsync(
        string? passivePromptLine = null,
        CancellationToken ct = default)
    {
        SshSessionBinding? binding = _activeBinding;
        if (!FollowTerminalFolder || !IsBoundToSshSession || binding is null || binding.IsDisposed)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(binding.LastOsc7Payload)
            && Osc7PathDecoder.TryDecodePosixPath(binding.LastOsc7Payload, out string oscPath))
        {
            if (!string.Equals(oscPath, CurrentPath, StringComparison.Ordinal))
            {
                await NavigateToAsync(oscPath, ct).ConfigureAwait(true);
            }

            return;
        }

        if (Osc7PathDecoder.TryExtractPassivePromptPath(passivePromptLine, binding.LastKnownDirectory, out string promptPath)
            && !string.Equals(promptPath, CurrentPath, StringComparison.Ordinal))
        {
            await NavigateToAsync(promptPath, ct).ConfigureAwait(true);
            return;
        }

        await TryFollowViaExecPwdAsync(binding, ct).ConfigureAwait(true);
    }

    private async Task<string> ResolveInitialDirectoryAsync(
        SshSessionBinding binding,
        ISftpClient client,
        CancellationToken ct)
    {
        if (FollowTerminalFolder
            && !string.IsNullOrWhiteSpace(binding.LastOsc7Payload)
            && Osc7PathDecoder.TryDecodePosixPath(binding.LastOsc7Payload, out string oscPath))
        {
            return oscPath;
        }

        if (!string.IsNullOrWhiteSpace(binding.LastKnownDirectory))
        {
            return binding.LastKnownDirectory;
        }

        string cwd = await client.GetWorkingDirectoryAsync(ct).ConfigureAwait(true);
        string resolved = string.IsNullOrWhiteSpace(cwd) ? "/" : RemotePathHelper.NormalizeRemotePath(cwd);
        binding.InitialHomeDirectory ??= resolved;
        return resolved;
    }

    private async Task TryFollowViaExecPwdAsync(SshSessionBinding binding, CancellationToken ct)
    {
        try
        {
            SshExecResult res = await binding.Transport
                .ExecuteCommandAsync("pwd", TimeSpan.FromSeconds(3), maxOutputBytes: 4096, ct)
                .ConfigureAwait(true);

            string output = res.StandardOutput.Trim();
            if (res.ExitCode == 0
                && Osc7PathDecoder.TryDecodePosixPath(output, out string pwdPath)
                && !string.Equals(pwdPath, CurrentPath, StringComparison.Ordinal))
            {
                await NavigateToAsync(pwdPath, ct).ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Non-intrusive exec pwd fallback skipped: {ex.Message}");
        }
    }

    private void RebuildEntriesList(string normalizedPath, IReadOnlyList<RemoteFileEntry> entries)
    {
        _ = normalizedPath;
        _allCurrentEntries.Clear();

        IEnumerable<RemoteFileEntry> ordered = entries
            .OrderByDescending(static e => e.IsDirectory)
            .ThenBy(static e => e.Name, StringComparer.OrdinalIgnoreCase);

        foreach (RemoteFileEntry entry in ordered)
        {
            _allCurrentEntries.Add(SftpFileItemViewModel.FromRemote(entry));
        }

        ApplyVisibleFilter();
    }

    private void ApplyVisibleFilter()
    {
        string query = FilterText.Trim();
        var filtered = new List<SftpFileItemViewModel>(_allCurrentEntries.Count);

        foreach (SftpFileItemViewModel item in _allCurrentEntries)
        {
            if (item.IsParentLink)
            {
                filtered.Add(item);
                continue;
            }

            if (!ShowHiddenFiles && item.IsHidden)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(query)
                && !item.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            filtered.Add(item);
        }

        string? previouslySelectedPath = SelectedEntry?.FullPath;
        VisibleEntries.ReplaceAll(filtered);
        if (!string.IsNullOrEmpty(previouslySelectedPath))
        {
            SelectedEntry = filtered.FirstOrDefault(
                i => string.Equals(i.FullPath, previouslySelectedPath, StringComparison.Ordinal));
        }
    }

    private void ClearBindingState(string message)
    {
        IsBoundToSshSession = false;
        SessionLabel = "No active SSH session";
        CurrentPath = "/";
        EditablePath = "/";
        _allCurrentEntries.Clear();
        VisibleEntries.Clear();
        SelectedEntry = null;
        StatusMessage = message;
        OnPropertyChanged(nameof(IsEmptyStateVisible));
    }

    private CancellationTokenSource ReplaceNavigationCts(CancellationToken externalCt)
    {
        CancelInFlightNavigation();
        _navigationCts = externalCt.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(externalCt)
            : new CancellationTokenSource();
        return _navigationCts;
    }

    private void CancelInFlightNavigation()
    {
        if (_navigationCts is null)
        {
            return;
        }

        try
        {
            _navigationCts.Cancel();
        }
        finally
        {
            _navigationCts.Dispose();
            _navigationCts = null;
        }
    }

    private void OnTransferQueueProgressChanged(TransferProgress progress)
    {
        if (_disposed || progress.State != TransferState.Completed)
        {
            return;
        }

        if (progress.Direction is TransferDirection.Upload or TransferDirection.RemoteToRemote
            && IsBoundToSshSession)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed && IsBoundToSshSession)
                {
                    _ = RefreshAsync();
                }
            });
        }
    }
}
