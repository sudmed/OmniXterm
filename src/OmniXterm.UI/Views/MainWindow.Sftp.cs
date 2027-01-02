using System.Diagnostics;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Sessions;
using OmniXterm.UI.Controls.Layout;
using OmniXterm.UI.Controls.Terminal;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.ViewModels.Sftp;
using OmniXterm.UI.Views.Sftp;

namespace OmniXterm.UI.Views;

public sealed partial class MainWindow
{
    private readonly Dictionary<TerminalHostView, SshSessionBinding> _sshBindings = [];
    private readonly Dictionary<TerminalHostView, Action<string>> _osc7Handlers = [];
    private readonly Dictionary<TerminalHostView, Action> _outputProcessedHandlers = [];
    private readonly Dictionary<TerminalHostView, Action<int>> _sshExitHandlers = [];
    private readonly Dictionary<TerminalHostView, Func<TerminalHostView, ValueTask>> _hostDisposingAsyncHandlers = [];
    private readonly Dictionary<TerminalHostView, Action<TerminalHostView>> _hostDisposingSyncHandlers = [];
    private WorkspaceTab? _sftpTrackedTab;

    public SftpSidebarView SftpSidebarView => SftpSidebarControl;

    internal bool HasActiveSshBindings => _sshBindings.Count > 0;

    public IReadOnlyList<SshSessionBinding> GetActiveSshBindings() =>
        _sshBindings.Values.Where(static b => !b.IsDisposed).ToArray();

    public void ShowSftpSidebarPanel(bool expandIfCollapsed = true)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            vm.IsSftpPanelActive = true;
            if (expandIfCollapsed && _isSidebarCollapsed)
            {
                SetSidebarCollapsed(false);
            }
        }

        _ = SyncSftpToActiveTerminalHostAsync();
    }

    public void ShowSessionsSidebarPanel(bool favoritesOnly = false)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            vm.IsSftpPanelActive = false;
            if (vm.SessionTree is { } tree)
            {
                tree.SetFilterMode(favoritesOnly
                    ? ViewModels.Sessions.SessionTreeFilterMode.Favorites
                    : ViewModels.Sessions.SessionTreeFilterMode.All);
            }

            vm.RefreshActivityRailState();
        }
    }

    private void WireSftpEvents()
    {
        SftpSidebarControl.UploadFilesRequested += OnSftpUploadFilesRequested;
        SftpSidebarControl.DownloadEntryRequested += OnSftpDownloadEntryRequested;
        SftpSidebarControl.NewFolderRequested += OnSftpNewFolderRequested;
        SftpSidebarControl.NewFileRequested += OnSftpNewFileRequested;
        SftpSidebarControl.RenameEntryRequested += OnSftpRenameEntryRequested;
        SftpSidebarControl.PermissionsRequested += OnSftpPermissionsRequested;
        SftpSidebarControl.EditBuiltInRequested += OnSftpEditBuiltInRequested;
        SftpSidebarControl.EditExternalRequested += OnSftpEditExternalRequested;
        SftpSidebarControl.CommanderRequested += OnSftpCommanderRequested;

        _compositionRoot?.SetDirectTransferConfirmer(PromptDirectTransferWarningOnUiThreadAsync);
    }

    private void UnwireSftpEvents()
    {
        SftpSidebarControl.UploadFilesRequested -= OnSftpUploadFilesRequested;
        SftpSidebarControl.DownloadEntryRequested -= OnSftpDownloadEntryRequested;
        SftpSidebarControl.NewFolderRequested -= OnSftpNewFolderRequested;
        SftpSidebarControl.NewFileRequested -= OnSftpNewFileRequested;
        SftpSidebarControl.RenameEntryRequested -= OnSftpRenameEntryRequested;
        SftpSidebarControl.PermissionsRequested -= OnSftpPermissionsRequested;
        SftpSidebarControl.EditBuiltInRequested -= OnSftpEditBuiltInRequested;
        SftpSidebarControl.EditExternalRequested -= OnSftpEditExternalRequested;
        SftpSidebarControl.CommanderRequested -= OnSftpCommanderRequested;

        if (_sftpTrackedTab is not null)
        {
            _sftpTrackedTab.FocusChanged -= OnSftpTrackedTabFocusChanged;
            _sftpTrackedTab = null;
        }

        _compositionRoot?.SetDirectTransferConfirmer(null);
    }

    private async Task RegisterConnectedSshSessionAsync(
        TerminalHostView host,
        ISshTransport transport,
        EffectiveSession effective)
    {
        if (_compositionRoot is null || IsClosingOrClosed)
        {
            return;
        }

        int port = effective.Port > 0 ? effective.Port : 22;
        var endpoint = new RemoteHostEndpoint(
            effective.Host,
            port,
            effective.Username ?? string.Empty);
        string displayName = string.IsNullOrWhiteSpace(effective.Name)
            ? $"{endpoint.Username}@{endpoint.Host}:{endpoint.Port}"
            : effective.Name;

        var binding = new SshSessionBinding(
            transport.SessionId,
            displayName,
            endpoint,
            effective.SftpAutoOpen,
            transport,
            host,
            _compositionRoot.TransferSessionRegistry);

        await UnregisterSshHostBindingAsync(host).ConfigureAwait(true);
        AttachSshHostHandlers(host, binding);
        await RegisterSessionHealthAsync(host, binding, effective).ConfigureAwait(true);

        bool shouldAutoOpen = DataContext is MainWindowViewModel vm
            && vm.AutoOpenSftpOnSshConnect
            && effective.SftpAutoOpen;

        if (ReferenceEquals(WorkspaceHost.ActiveTerminalHost, host)
            && (shouldAutoOpen || (DataContext is MainWindowViewModel { IsSftpPanelActive: true })))
        {
            bool opened = await BindSftpViewModelSafelyAsync(binding).ConfigureAwait(true);
            if (opened && shouldAutoOpen && !IsClosingOrClosed && DataContext is MainWindowViewModel mainVm)
            {
                mainVm.IsSftpPanelActive = true;
                if (_isSidebarCollapsed)
                {
                    SetSidebarCollapsed(false);
                }
            }
        }
    }

    private void TrackSftpActiveTab(WorkspaceTab? tab)
    {
        if (ReferenceEquals(_sftpTrackedTab, tab))
        {
            return;
        }

        if (_sftpTrackedTab is not null)
        {
            _sftpTrackedTab.FocusChanged -= OnSftpTrackedTabFocusChanged;
        }

        _sftpTrackedTab = tab;
        if (_sftpTrackedTab is not null)
        {
            _sftpTrackedTab.FocusChanged += OnSftpTrackedTabFocusChanged;
        }

        _ = SyncSftpToActiveTerminalHostAsync();
        SyncHostHealthBarToActiveTerminalHost();
    }

    private void OnSftpTrackedTabFocusChanged(string paneId)
    {
        _ = paneId;
        _ = SyncSftpToActiveTerminalHostAsync();
        SyncHostHealthBarToActiveTerminalHost();
    }

    private async Task SyncSftpToActiveTerminalHostAsync()
    {
        if (IsClosingOrClosed || DataContext is not MainWindowViewModel { SftpBrowser: { } sftpVm } vm)
        {
            return;
        }

        TerminalHostView? activeHost = WorkspaceHost.ActiveTerminalHost;
        SshSessionBinding? binding = activeHost is not null && _sshBindings.TryGetValue(activeHost, out SshSessionBinding? found)
            ? found
            : null;

        if (ReferenceEquals(sftpVm.ActiveBinding, binding))
        {
            return;
        }

        if (binding is null)
        {
            await sftpVm.BindSessionAsync(null).ConfigureAwait(true);
            return;
        }

        if (vm.IsSftpPanelActive)
        {
            _ = await BindSftpViewModelSafelyAsync(binding).ConfigureAwait(true);
        }
    }

    private async Task<bool> BindSftpViewModelSafelyAsync(SshSessionBinding binding)
    {
        if (IsClosingOrClosed || DataContext is not MainWindowViewModel { SftpBrowser: { } sftpVm })
        {
            return false;
        }

        try
        {
            return await sftpVm.BindSessionAsync(binding, _lifetimeCts.Token).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"SFTP bind failed for '{binding.DisplayName}': {ex.Message}");
            return false;
        }
    }
}
