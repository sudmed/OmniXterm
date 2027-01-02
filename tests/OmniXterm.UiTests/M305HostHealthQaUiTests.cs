using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Sessions;
using OmniXterm.UI.Composition;
using OmniXterm.UI.Controls.Layout;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.ViewModels.Health;
using OmniXterm.UI.Views;
using OmniXterm.UI.Views.Health;
using Xunit;
using static OmniXterm.UiTests.M304SftpUiTestHelpers;
using static OmniXterm.UiTests.M305HostHealthQaTestHelpers;
using static OmniXterm.UiTests.WorkspaceUiTestHelpers;

namespace OmniXterm.UiTests;

public sealed class M305HostHealthQaUiTests
{
    [AvaloniaFact]
    public async Task PreConfiguredOptIn_StartsAutomatically_RendersSlimHealthBar_AndUpdatesMetricsOnRefresh()
    {
        var factory = new QaHealthTransportFactory((_, call) => call <= 1 ? SampleTick1 : SampleTick2);
        using AppCompositionRoot root = CreateRoot(factory, out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            QaHealthTransport t1 = await ConnectSshAsync(
                window, factory, "edge-node-01", "192.0.2.10", ["prod"],
                new Dictionary<string, string> { [ProtocolOptionKeys.HostHealthMonitor] = "true" });

            await WaitUntilAsync(() => vm.HostHealthBar.IsMetricsVisible && vm.HostHealthBar.State == HostHealthState.Healthy, TimeSpan.FromSeconds(3));
            FlushUi();

            Assert.True(window.HostHealthBarView.IsVisible);
            Assert.True(window.HostHealthBarView.Bounds.Height <= 32, $"Expected slim health bar, got height {window.HostHealthBarView.Bounds.Height}");
            Assert.Contains(window.HostHealthBarView.GetVisualDescendants().OfType<TextBlock>(), tb => tb.FontSize <= 12.5);
            Assert.Equal(0, t1.PtyWriteCount);

            var entry = Assert.Single(root.HostHealthFleetRegistry.GetAllSessions());
            await entry.Monitor.RefreshNowAsync();
            await WaitUntilAsync(() => vm.HostHealthBar.CpuSummary.Contains("80", StringComparison.Ordinal), TimeSpan.FromSeconds(3));

            Assert.Contains("CPU", vm.HostHealthBar.CpuSummary, StringComparison.Ordinal);
            Assert.Contains("RAM", vm.HostHealthBar.MemorySummary, StringComparison.Ordinal);
            Assert.Contains("Disk", vm.HostHealthBar.DiskSummary, StringComparison.Ordinal);
            Assert.Contains("Net", vm.HostHealthBar.NetworkSummary, StringComparison.Ordinal);
            Assert.True(t1.ExecCount >= 2);
            Assert.Equal(0, t1.PtyWriteCount);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task UnsupportedAppliance_TransitionsHealthBarToUnsupported_StopsPolling_AndZeroPtyWrites()
    {
        var factory = new QaHealthTransportFactory((_, _) => "% Invalid input detected at '^' marker.\r\n");
        using AppCompositionRoot root = CreateRoot(factory, out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            QaHealthTransport transport = await ConnectSshAsync(window, factory, "core-sw-01", "192.0.2.12", ["net"]);

            await window.EnableActiveSessionHealthAsync();
            await WaitUntilAsync(() => vm.HostHealthBar.State == HostHealthState.Unsupported, TimeSpan.FromSeconds(3));

            await Task.Delay(250);
            Assert.Equal(1, transport.ExecCount);
            Assert.Equal(0, transport.PtyWriteCount);
            Assert.False(vm.HostHealthBar.IsMetricsVisible);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task TabSwitching_UpdatesHealthBarBetweenOptedIn_OptInOff_AndLocalTabs()
    {
        var factory = new QaHealthTransportFactory((_, _) => SampleTick1);
        using AppCompositionRoot root = CreateRoot(factory, out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            WorkspaceTab localTab = Assert.Single(window.Workspace.Tabs);

            QaHealthTransport optedInTransport = await ConnectSshAsync(window, factory, "edge-node-01", "192.0.2.10", ["prod"]);
            WorkspaceTab optedInTab = Assert.IsType<WorkspaceTab>(window.Workspace.ActiveTab);
            await window.EnableActiveSessionHealthAsync();
            await WaitUntilAsync(() => vm.HostHealthBar.IsMetricsVisible, TimeSpan.FromSeconds(3));

            QaHealthTransport optOutTransport = await ConnectSshAsync(window, factory, "db-standby", "192.0.2.20", ["stage"]);
            FlushUi();

            Assert.True(vm.HostHealthBar.IsBarVisible);
            Assert.True(vm.HostHealthBar.IsOptInPromptVisible);
            Assert.False(vm.HostHealthBar.IsMetricsVisible);
            Assert.Equal(0, optOutTransport.ExecCount);

            window.Workspace.SelectTab(localTab.TabId);
            FlushUi();
            Assert.False(vm.HostHealthBar.IsBarVisible);

            window.Workspace.SelectTab(optedInTab.TabId);
            FlushUi();
            Assert.True(vm.HostHealthBar.IsBarVisible);
            Assert.True(vm.HostHealthBar.IsMetricsVisible);
            Assert.Equal("edge-node-01", vm.HostHealthBar.HostnameDisplay);
            Assert.True(optedInTransport.ExecCount >= 1);
            Assert.Equal(0, optOutTransport.ExecCount);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task FleetSummary_NoMatchClearFilter_AndFocus_PreservesZeroProbesOnNonOptedInHost()
    {
        var factory = new QaHealthTransportFactory((idx, _) => idx == 0 ? SampleTick1 : SampleTick2);
        using AppCompositionRoot root = CreateRoot(factory, out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            _ = await ConnectSshAsync(window, factory, "prod-edge", "192.0.2.10", ["prod"]);
            WorkspaceTab prodTab = Assert.IsType<WorkspaceTab>(window.Workspace.ActiveTab);
            await window.EnableActiveSessionHealthAsync();
            await WaitUntilAsync(() => vm.HostHealthBar.IsMetricsVisible, TimeSpan.FromSeconds(3));

            _ = await ConnectSshAsync(window, factory, "stage-edge", "192.0.2.20", ["stage"]);
            await window.EnableActiveSessionHealthAsync();
            await WaitUntilAsync(() => root.HostHealthFleetRegistry.GetAllSessions().Count == 2, TimeSpan.FromSeconds(3));

            QaHealthTransport idleTransport = await ConnectSshAsync(window, factory, "idle-host", "192.0.2.30", ["sandbox"]);
            FlushUi();

            AssertFleetDialogFilterAndFocus(window, prodTab, idleTransport);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task FleetRegistry_RefreshSessionAsync_GuardsNonOptedInSession_AndWindowShutdownUnregistersAll()
    {
        var factory = new QaHealthTransportFactory((_, _) => SampleTick1);
        using AppCompositionRoot root = CreateRoot(factory, out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            QaHealthTransport optedIn = await ConnectSshAsync(window, factory, "edge-active", "192.0.2.50", ["prod"]);
            await window.EnableActiveSessionHealthAsync();
            await WaitUntilAsync(() => vm.HostHealthBar.IsMetricsVisible, TimeSpan.FromSeconds(3));

            QaHealthTransport notOptedIn = await ConnectSshAsync(window, factory, "edge-idle", "192.0.2.51", ["stage"]);
            FlushUi();

            var idleEntry = Assert.Single(root.HostHealthFleetRegistry.GetAllSessions(), s => s.HostDisplayName == "edge-idle");
            await root.HostHealthFleetRegistry.RefreshSessionAsync(idleEntry.SessionId);
            Assert.Equal(0, notOptedIn.ExecCount);

            await CloseWindowAndWaitAsync(window);
            Assert.Empty(root.HostHealthFleetRegistry.GetAllSessions());
            int optedInExecsAfterClose = optedIn.ExecCount;
            await Task.Delay(120);
            Assert.Equal(optedInExecsAfterClose, optedIn.ExecCount);
            Assert.Equal(0, notOptedIn.ExecCount);
        }
        finally
        {
            TryDeleteTempDirectory(tempDir);
        }
    }

    private static void AssertFleetDialogFilterAndFocus(
        MainWindow window,
        WorkspaceTab prodTab,
        QaHealthTransport idleTransport)
    {
        FleetSummaryDialog dialog = window.CreateFleetSummaryDialog();
        try
        {
            dialog.Show();
            FlushUi();
            FleetSummaryViewModel fleetVm = Assert.IsType<FleetSummaryViewModel>(dialog.ViewModel);
            Assert.Equal(0, idleTransport.ExecCount);
            Assert.Equal(3, fleetVm.Rows.Count);
            FleetHostRowViewModel idleRow = Assert.Single(fleetVm.Rows, r => r.HostDisplayName == "idle-host");
            Assert.Equal(HostHealthState.Disabled, idleRow.State);

            fleetVm.SearchText = "nonexistent-filter-xyz";
            FlushUi();
            Assert.Empty(fleetVm.Rows);

            fleetVm.SearchText = string.Empty;
            FlushUi();
            Assert.Equal(3, fleetVm.Rows.Count);

            FleetHostRowViewModel targetRow = Assert.Single(fleetVm.Rows, r => r.HostDisplayName == "prod-edge");
            fleetVm.FocusRow(targetRow);
            FlushUi();
            Assert.Equal(prodTab.TabId, window.Workspace.ActiveTab?.TabId);
        }
        finally
        {
            dialog.Close();
            FlushUi();
        }
    }
}
