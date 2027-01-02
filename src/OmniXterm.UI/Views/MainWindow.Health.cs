using System.Diagnostics;
using Avalonia.Interactivity;
using Avalonia.Threading;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Sessions;
using OmniXterm.UI.Controls.Layout;
using OmniXterm.UI.Controls.Terminal;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.ViewModels.Health;
using OmniXterm.UI.ViewModels.Sftp;
using OmniXterm.UI.Views.Health;

namespace OmniXterm.UI.Views;

public sealed partial class MainWindow
{
    private bool _healthRegistrySubscribed;

    public HostHealthBarView HostHealthBarView => HostHealthBarControl;

    public FleetSummaryDialog CreateFleetSummaryDialog()
    {
        if (_compositionRoot is null)
        {
            throw new InvalidOperationException("Fleet Summary requires an initialized AppCompositionRoot.");
        }

        EnsureHealthRegistrySubscribed();
        return new FleetSummaryDialog(_compositionRoot.CreateFleetSummaryViewModel());
    }

    public async Task EnableActiveSessionHealthAsync(CancellationToken ct = default)
    {
        if (_compositionRoot is null || IsClosingOrClosed)
        {
            return;
        }

        if (_compositionRoot.PolicyService.Current.DisableHostHealthProbes)
        {
            SetStatus("Host health probes are disabled by Enterprise Policy.");
            SyncHostHealthBarToActiveTerminalHost();
            return;
        }

        SshSessionBinding? binding = TryGetActiveSshBinding();
        if (binding is null)
        {
            return;
        }

        EnsureHealthRegistrySubscribed();
        bool started = await _compositionRoot.HostHealthFleetRegistry
            .EnableSessionAsync(binding.SessionId, ct: ct)
            .ConfigureAwait(true);

        SyncHostHealthBarToActiveTerminalHost();
        if (started)
        {
            SetStatus($"Host health monitoring enabled for '{binding.DisplayName}'.");
        }
    }

    public async Task DisableActiveSessionHealthAsync(CancellationToken ct = default)
    {
        if (_compositionRoot is null || IsClosingOrClosed || TryGetActiveSshBinding() is not { } binding)
        {
            return;
        }

        await _compositionRoot.HostHealthFleetRegistry
            .DisableSessionAsync(binding.SessionId, ct)
            .ConfigureAwait(true);
        SyncHostHealthBarToActiveTerminalHost();
        SetStatus($"Host health monitoring disabled for '{binding.DisplayName}'.");
    }

    public async Task RefreshActiveSessionHealthAsync(CancellationToken ct = default)
    {
        if (_compositionRoot is null
            || IsClosingOrClosed
            || _compositionRoot.PolicyService.Current.DisableHostHealthProbes
            || TryGetActiveSshBinding() is not { } binding)
        {
            return;
        }

        await _compositionRoot.HostHealthFleetRegistry
            .RefreshSessionAsync(binding.SessionId, ct)
            .ConfigureAwait(true);
        SyncHostHealthBarToActiveTerminalHost();
    }

    public async Task OpenFleetSummaryDialogAsync()
    {
        if (_compositionRoot is null || IsClosingOrClosed)
        {
            return;
        }

        if (_compositionRoot.PolicyService.Current.DisableHostHealthProbes)
        {
            SetStatus("Host health probes are disabled by Enterprise Policy.");
            return;
        }

        FleetSummaryDialog dialog = CreateFleetSummaryDialog();
        await dialog.ShowDialog(this).ConfigureAwait(true);
    }

    private void WireHostHealthEvents()
    {
        HostHealthBarControl.EnableRequested += OnHealthBarEnableRequested;
        HostHealthBarControl.DisableRequested += OnHealthBarDisableRequested;
        HostHealthBarControl.RefreshRequested += OnHealthBarRefreshRequested;
        HostHealthBarControl.FleetSummaryRequested += OnHealthBarFleetSummaryRequested;
    }

    private void UnwireHostHealthEvents()
    {
        HostHealthBarControl.EnableRequested -= OnHealthBarEnableRequested;
        HostHealthBarControl.DisableRequested -= OnHealthBarDisableRequested;
        HostHealthBarControl.RefreshRequested -= OnHealthBarRefreshRequested;
        HostHealthBarControl.FleetSummaryRequested -= OnHealthBarFleetSummaryRequested;

        if (_healthRegistrySubscribed && _compositionRoot is not null)
        {
            _compositionRoot.HostHealthFleetRegistry.SnapshotUpdated -= OnFleetHealthSnapshotUpdated;
            _compositionRoot.HostHealthFleetRegistry.SessionsChanged -= OnFleetHealthSessionsChanged;
            _healthRegistrySubscribed = false;
        }
    }

    private async Task RegisterSessionHealthAsync(
        TerminalHostView host,
        SshSessionBinding binding,
        EffectiveSession effective)
    {
        if (_compositionRoot is null || IsClosingOrClosed)
        {
            return;
        }

        EnsureHealthRegistrySubscribed();
        HostHealthFleetRegistry registry = _compositionRoot.HostHealthFleetRegistry;
        registry.RegisterSession(
            binding.SessionId,
            binding.DisplayName,
            binding.EndpointLabel,
            effective.Tags,
            binding.Transport,
            CreateFocusSessionAction(host));

        bool optInConfigured = effective.ProtocolOptions.TryGetValue(ProtocolOptionKeys.HostHealthMonitor, out string? raw)
            && bool.TryParse(raw, out bool enabled)
            && enabled;

        if (optInConfigured && !registry.IsPolicyDisabled)
        {
            await registry.EnableSessionAsync(binding.SessionId, ct: _lifetimeCts.Token).ConfigureAwait(true);
        }

        SyncHostHealthBarToActiveTerminalHost();
    }

    private async Task UnregisterSessionHealthAsync(SshSessionBinding binding)
    {
        if (_compositionRoot is null || !_compositionRoot.HasHostHealthFleetRegistry)
        {
            return;
        }

        await _compositionRoot.HostHealthFleetRegistry
            .UnregisterSessionAsync(binding.SessionId)
            .ConfigureAwait(false);
        InvokeOnUiIfAlive(SyncHostHealthBarToActiveTerminalHost);
    }

    private void TransferSessionHealthFocus(WorkspaceTab tab, MainWindow targetWindow)
    {
        if (_compositionRoot is null || !_healthRegistrySubscribed)
        {
            return;
        }

        targetWindow.EnsureHealthRegistrySubscribed();
        HostHealthFleetRegistry registry = _compositionRoot.HostHealthFleetRegistry;
        foreach (TerminalHostView host in tab.Hosts.Values)
        {
            if (targetWindow._sshBindings.TryGetValue(host, out SshSessionBinding? binding) && !binding.IsDisposed)
            {
                registry.UpdateFocusAction(binding.SessionId, targetWindow.CreateFocusSessionAction(host));
            }
        }

        SyncHostHealthBarToActiveTerminalHost();
        targetWindow.SyncHostHealthBarToActiveTerminalHost();
    }

    private void SyncHostHealthBarToActiveTerminalHost()
    {
        if (IsClosingOrClosed || DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        bool policyDisabled = _compositionRoot?.PolicyService.Current.DisableHostHealthProbes == true;
        vm.HostHealthBar.IsFocusMode = WorkspaceHost.IsFocusMode;

        SshSessionBinding? activeBinding = TryGetActiveSshBinding();
        if (activeBinding is null || policyDisabled || _compositionRoot is null || !_healthRegistrySubscribed)
        {
            vm.HostHealthBar.BindSession(null, policyDisabled);
            return;
        }

        _ = _compositionRoot.HostHealthFleetRegistry.TryGetSession(activeBinding.SessionId, out HostHealthSessionEntry? entry);
        vm.HostHealthBar.BindSession(entry, policyDisabled);
    }

    private void EnsureHealthRegistrySubscribed()
    {
        if (_healthRegistrySubscribed || _compositionRoot is null)
        {
            return;
        }

        _compositionRoot.HostHealthFleetRegistry.SnapshotUpdated += OnFleetHealthSnapshotUpdated;
        _compositionRoot.HostHealthFleetRegistry.SessionsChanged += OnFleetHealthSessionsChanged;
        _healthRegistrySubscribed = true;
    }

    private SshSessionBinding? TryGetActiveSshBinding()
    {
        TerminalHostView? activeHost = WorkspaceHost.ActiveTerminalHost;
        return activeHost is not null
            && _sshBindings.TryGetValue(activeHost, out SshSessionBinding? binding)
            && !binding.IsDisposed
                ? binding
                : null;
    }

    private Action CreateFocusSessionAction(TerminalHostView host) => () =>
        InvokeOnUiIfAlive(() => FocusHostPane(host));

    private void FocusHostPane(TerminalHostView host)
    {
        foreach (WorkspaceTab tab in WorkspaceHost.Tabs)
        {
            foreach ((string paneId, TerminalHostView candidate) in tab.Hosts)
            {
                if (ReferenceEquals(candidate, host))
                {
                    SetHomeViewVisible(false);
                    WorkspaceHost.SelectTab(tab.TabId);
                    tab.FocusPane(paneId);
                    Activate();
                    host.TerminalControl.Focus();
                    return;
                }
            }
        }
    }

    private void InvokeOnUiIfAlive(Action action)
    {
        if (IsClosingOrClosed)
        {
            return;
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsClosingOrClosed)
                {
                    action();
                }
            });
        }
    }

    private void OnFleetHealthSnapshotUpdated(HostHealthSnapshot snapshot) =>
        InvokeOnUiIfAlive(() =>
        {
            if (DataContext is MainWindowViewModel vm)
            {
                vm.HostHealthBar.ApplySnapshot(snapshot);
            }
        });

    private void OnFleetHealthSessionsChanged() => InvokeOnUiIfAlive(SyncHostHealthBarToActiveTerminalHost);

    private void OnHealthBarEnableRequested() => _ = RunHealthActionSafeAsync(() => EnableActiveSessionHealthAsync());

    private void OnHealthBarDisableRequested() => _ = RunHealthActionSafeAsync(() => DisableActiveSessionHealthAsync());

    private void OnHealthBarRefreshRequested() => _ = RunHealthActionSafeAsync(() => RefreshActiveSessionHealthAsync());

    private void OnHealthBarFleetSummaryRequested() => _ = RunHealthActionSafeAsync(OpenFleetSummaryDialogAsync);

    private void OnOpenFleetSummaryClick(object? sender, RoutedEventArgs e) =>
        _ = RunHealthActionSafeAsync(OpenFleetSummaryDialogAsync);

    private static async Task RunHealthActionSafeAsync(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Host health UI action failed: {ex.Message}");
        }
    }
}
