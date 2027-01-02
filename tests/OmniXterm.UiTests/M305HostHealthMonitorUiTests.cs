using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Config;
using OmniXterm.UI.Composition;
using OmniXterm.UI.Controls.Layout;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.ViewModels.Health;
using OmniXterm.UI.Views;
using OmniXterm.UI.Views.Health;
using Xunit;
using static OmniXterm.UiTests.M304SftpUiTestHelpers;
using static OmniXterm.UiTests.M305HostHealthUiTestHelpers;
using static OmniXterm.UiTests.WorkspaceUiTestHelpers;

namespace OmniXterm.UiTests;

public sealed class M305HostHealthMonitorUiTests
{
    [AvaloniaFact]
    public async Task HostHealth_IsStrictlyOptInOffByDefault_AndHiddenOnLocalTabs()
    {
        var factory = new HealthUiFakeSshTransportFactory(_ => HealthyLinuxOutput);
        using AppCompositionRoot root = CreateHealthCompositionRoot(factory, out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            Assert.False(vm.HostHealthBar.IsBarVisible);

            HealthUiFakeSshTransport transport = await ConnectSshAsync(window, factory, "prod-api-01", ["prod"]);
            FlushUi();

            Assert.True(vm.HostHealthBar.IsBarVisible);
            Assert.True(vm.HostHealthBar.IsOptInPromptVisible);
            Assert.False(vm.HostHealthBar.IsMetricsVisible);
            Assert.Equal(0, transport.ExecCount);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task EnterprisePolicy_DisableHostHealthProbes_HidesControlsAndBlocksAllProbes()
    {
        var policy = new PolicyService(new EnterprisePolicy(DisableHostHealthProbes: true));
        var factory = new HealthUiFakeSshTransportFactory(_ => HealthyLinuxOutput);
        using AppCompositionRoot root = CreateHealthCompositionRoot(factory, out string tempDir, policy);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            Assert.False(vm.IsHostHealthPolicyAllowed);

            Button activityFleet = Assert.IsType<Button>(window.FindControl<Button>("ActivityFleetButton"));
            Button statusFleet = Assert.IsType<Button>(window.FindControl<Button>("StatusFleetButton"));
            Assert.False(activityFleet.IsVisible);
            Assert.False(statusFleet.IsVisible);

            HealthUiFakeSshTransport transport = await ConnectSshAsync(
                window,
                factory,
                "prod-api-01",
                ["prod"],
                protocolOptions: new Dictionary<string, string> { [ProtocolOptionKeys.HostHealthMonitor] = "true" });

            await window.EnableActiveSessionHealthAsync();
            FlushUi();

            Assert.False(vm.HostHealthBar.IsBarVisible);
            Assert.Equal(0, transport.ExecCount);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task OptIn_DisplaysHealthBar_OverviewFlyout_And_FleetSummary_WithFilterSortAndFocus()
    {
        var factory = new HealthUiFakeSshTransportFactory(idx => idx == 0 ? HealthyLinuxOutput : WarningLinuxOutput);
        using AppCompositionRoot root = CreateHealthCompositionRoot(factory, out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            HealthUiFakeSshTransport t1 = await ConnectSshAsync(window, factory, "prod-api-01", ["prod", "k8s"]);
            WorkspaceTab tab1 = Assert.IsType<WorkspaceTab>(window.Workspace.ActiveTab);
            await window.EnableActiveSessionHealthAsync();
            await WaitUntilAsync(() => vm.HostHealthBar.IsMetricsVisible && vm.HostHealthBar.State == HostHealthState.Healthy, TimeSpan.FromSeconds(3));

            Assert.True(t1.ExecCount >= 1);
            Assert.Contains("Disk / 40%", vm.HostHealthBar.DiskSummary, StringComparison.Ordinal);

            window.HostHealthBarView.OpenOverviewFlyout();
            FlushUi();
            Assert.True(window.HostHealthBarView.IsOverviewFlyoutOpen);
            Assert.Equal("prod-api-01", vm.HostHealthBar.HostnameDisplay);
            Assert.Single(vm.HostHealthBar.Mounts);
            window.HostHealthBarView.CloseOverviewFlyout();

            _ = await ConnectSshAsync(window, factory, "stage-db-02", ["stage", "db"]);
            await window.EnableActiveSessionHealthAsync();
            await WaitUntilAsync(() => vm.HostHealthBar.State == HostHealthState.Warning, TimeSpan.FromSeconds(3));

            AssertFleetDialogFilterSortAndFocus(window, tab1);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task Closing_SshTab_StopsAndUnregisters_HostHealthMonitor()
    {
        var factory = new HealthUiFakeSshTransportFactory(_ => HealthyLinuxOutput);
        using AppCompositionRoot root = CreateHealthCompositionRoot(factory, out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            HealthUiFakeSshTransport transport = await ConnectSshAsync(window, factory, "prod-api-01", ["prod"]);
            WorkspaceTab sshTab = Assert.IsType<WorkspaceTab>(window.Workspace.ActiveTab);

            await window.EnableActiveSessionHealthAsync();
            await WaitUntilAsync(() => vm.HostHealthBar.IsMetricsVisible, TimeSpan.FromSeconds(3));
            Assert.Single(root.HostHealthFleetRegistry.GetAllSessions());

            Assert.True(await window.Workspace.CloseTabAsync(sshTab.TabId));
            FlushUi();

            Assert.Empty(root.HostHealthFleetRegistry.GetAllSessions());
            Assert.False(vm.HostHealthBar.IsBarVisible);

            int execCountAfterClose = transport.ExecCount;
            await Task.Delay(120);
            Assert.Equal(execCountAfterClose, transport.ExecCount);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task Closing_MainWindow_StopsAndUnregisters_AllHostHealthMonitors()
    {
        var factory = new HealthUiFakeSshTransportFactory(_ => HealthyLinuxOutput);
        using AppCompositionRoot root = CreateHealthCompositionRoot(factory, out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            HealthUiFakeSshTransport t1 = await ConnectSshAsync(window, factory, "prod-api-01", ["prod"]);
            await window.EnableActiveSessionHealthAsync();
            await WaitUntilAsync(() => vm.HostHealthBar.IsMetricsVisible, TimeSpan.FromSeconds(3));

            _ = await ConnectSshAsync(window, factory, "stage-db-02", ["stage"]);
            Assert.Equal(2, root.HostHealthFleetRegistry.GetAllSessions().Count);

            await CloseWindowAndWaitAsync(window);

            Assert.Empty(root.HostHealthFleetRegistry.GetAllSessions());
            int countAfterWindowClose = t1.ExecCount;
            await Task.Delay(120);
            Assert.Equal(countAfterWindowClose, t1.ExecCount);
        }
        finally
        {
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task FleetRegistry_RefreshSession_RefusesWhenNotOptedIn_AllowsManualRetryOnUnsupported()
    {
        var factory = new HealthUiFakeSshTransportFactory(_ => "% Invalid input detected at '^' marker.");
        using AppCompositionRoot root = CreateHealthCompositionRoot(factory, out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            HealthUiFakeSshTransport transport = await ConnectSshAsync(window, factory, "cisco-core", ["net"]);

            // Strictly opt-in: calling Refresh before opting in MUST execute zero probes!
            await window.RefreshActiveSessionHealthAsync();
            Assert.Equal(0, transport.ExecCount);

            // Opting in runs 1 probe -> transitions to Unsupported and pauses automatic polling.
            await window.EnableActiveSessionHealthAsync();
            await WaitUntilAsync(() => vm.HostHealthBar.State == HostHealthState.Unsupported, TimeSpan.FromSeconds(3));
            Assert.Equal(1, transport.ExecCount);

            // Manual Retry while opted-in executes 1 explicit re-probe.
            await window.RefreshActiveSessionHealthAsync();
            Assert.Equal(2, transport.ExecCount);

            // After disabling, Refresh executes zero probes again.
            await window.DisableActiveSessionHealthAsync();
            await window.RefreshActiveSessionHealthAsync();
            Assert.Equal(2, transport.ExecCount);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    private static void AssertFleetDialogFilterSortAndFocus(MainWindow window, WorkspaceTab expectedTab)
    {
        FleetSummaryDialog fleetDialog = window.CreateFleetSummaryDialog();
        try
        {
            fleetDialog.Show();
            FlushUi();

            FleetSummaryViewModel fleetVm = Assert.IsType<FleetSummaryViewModel>(fleetDialog.ViewModel);
            Assert.Equal(2, fleetVm.Rows.Count);

            fleetVm.SortField = FleetSortField.Disk;
            fleetVm.SortDescending = true;
            FlushUi();
            Assert.Equal("stage-db-02", fleetVm.Rows[0].HostDisplayName);

            fleetVm.SearchText = "prod";
            FlushUi();
            FleetHostRowViewModel prodRow = Assert.Single(fleetVm.Rows);
            Assert.Equal("prod-api-01", prodRow.HostDisplayName);

            fleetVm.FocusRow(prodRow);
            FlushUi();
            Assert.Equal(expectedTab.TabId, window.Workspace.ActiveTab?.TabId);
        }
        finally
        {
            fleetDialog.Close();
            FlushUi();
        }
    }
}
