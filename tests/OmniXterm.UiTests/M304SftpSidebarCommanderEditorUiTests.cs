using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Protocols.Ssh.Sftp;
using OmniXterm.UI.Composition;
using OmniXterm.UI.Controls.Layout;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.ViewModels.Sessions;
using OmniXterm.UI.ViewModels.Sftp;
using OmniXterm.UI.Views;
using OmniXterm.UI.Views.Dialogs;
using Xunit;
using static OmniXterm.UiTests.M304SftpUiTestHelpers;
using static OmniXterm.UiTests.WorkspaceUiTestHelpers;

namespace OmniXterm.UiTests;

public sealed class M304SftpSidebarCommanderEditorUiTests
{
    [AvaloniaFact]
    public async Task SftpSidebar_AutoOpens_On_SshConnect_Follows_Osc7_Navigates_And_Transfers()
    {
        UiFakeSftpClient sftp = CreateSeededDeploySftp();
        var factory = new UiFakeSshTransportFactory(_ => sftp);
        using AppCompositionRoot root = CreateIsolatedCompositionRoot(factory, out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();
            UiFakeSshTransport transport = await ConnectAndAssertAutoOpenAsync(window, factory);
            await AssertOsc7FollowAndUploadAsync(window, transport, sftp, tempDir);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task Closing_SshTab_CleansUp_Binding_Registry_And_SessionTempEditDir()
    {
        UiFakeSftpClient sftp = CreateSeededDeploySftp();
        var factory = new UiFakeSshTransportFactory(_ => sftp);
        using AppCompositionRoot root = CreateIsolatedCompositionRoot(factory, out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();
            UiFakeSshTransport transport = await ConnectAndAssertAutoOpenAsync(window, factory);
            WorkspaceTab sshTab = Assert.IsType<WorkspaceTab>(window.Workspace.ActiveTab);

            RemoteFileEditHandle handle = await root.RemoteFileEditSyncService
                .OpenForExternalEditAsync(transport.SessionId, sftp, "/home/deploy/app.conf");
            Assert.True(File.Exists(handle.LocalPath));
            Assert.True(root.TransferSessionRegistry.TryGet(transport.SessionId, out _));

            Assert.True(await window.Workspace.CloseTabAsync(sshTab.TabId));
            FlushUi();

            Assert.Empty(window.GetActiveSshBindings());
            Assert.False(root.TransferSessionRegistry.TryGet(transport.SessionId, out _));
            Assert.False(File.Exists(handle.LocalPath));
            Assert.False(Directory.Exists(Path.GetDirectoryName(handle.LocalDirectory)!));
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task ExternalEditorLaunch_Failure_ClosesEditHandle_And_Launcher_EnforcesContainment()
    {
        UiFakeSftpClient sftp = CreateSeededDeploySftp();
        var factory = new UiFakeSshTransportFactory(_ => sftp);
        var failingLauncher = new ThrowingExternalEditorLauncher();
        using AppCompositionRoot root = CreateIsolatedCompositionRoot(factory, out string tempDir, failingLauncher);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();
            _ = await ConnectAndAssertAutoOpenAsync(window, factory);
            SftpBrowserViewModel sftpVm = Assert.IsType<SftpBrowserViewModel>(((MainWindowViewModel)window.DataContext!).SftpBrowser);
            SftpFileItemViewModel appConf = Assert.Single(sftpVm.VisibleEntries, e => e.Name == "app.conf");

            await Assert.ThrowsAsync<InvalidOperationException>(() => window.OpenRemoteFileExternalEditorAsync(appConf));
            Assert.Equal(0, root.RemoteFileEditSyncService.ActiveEditCount);

            var strictLauncher = new ProcessExternalEditorLauncher(root.TempEditDirectory);
            string outsideFile = Path.Combine(tempDir, "outside.txt");
            await File.WriteAllTextAsync(outsideFile, "secret");
            Assert.Throws<UnauthorizedAccessException>(() => strictLauncher.Launch(outsideFile));
            Assert.Throws<FileNotFoundException>(() => strictLauncher.Launch(Path.Combine(root.TempEditDirectory, "missing.txt")));
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task Commander_Supports_RemoteToRemote_Relay_DirectWarning_And_BlocksSelfTransfers()
    {
        var sftpA = new UiFakeSftpClient("/srv/a");
        sftpA.SeedFile("/srv/a/release.tar", Encoding.UTF8.GetBytes("TAR-ARCHIVE-PAYLOAD-A"));
        var sftpB = new UiFakeSftpClient("/srv/b");

        int createdIndex = 0;
        var factory = new UiFakeSshTransportFactory(_ => Interlocked.Increment(ref createdIndex) == 1 ? sftpA : sftpB);
        using AppCompositionRoot root = CreateIsolatedCompositionRoot(factory, out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();
            UiFakeSshTransport transportA = await ConnectTwoHostsAsync(window, factory);
            await AssertCommanderRelayDeclineAndSelfGuardAsync(root, window, transportA, sftpA, sftpB, tempDir);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task BuiltInEditor_And_PermissionsDialog_Save_Atomically_And_Clean_TempDir()
    {
        var sftp = new UiFakeSftpClient("/etc/nginx");
        sftp.SeedFile("/etc/nginx/site.conf", Encoding.UTF8.GetBytes("server_name old.local;\n"));

        string tempDir = Path.Combine(Path.GetTempPath(), $"ox-m304-ed-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            await using var editService = new RemoteFileEditSyncService(Path.Combine(tempDir, "temp-edit"));
            BuiltInRemoteFileDocument doc = await editService.OpenForBuiltInEditAsync("sess-ed", sftp, "/etc/nginx/site.conf");

            await using var editorVm = new RemoteFileEditorViewModel(editService, doc);
            Assert.NotNull(new RemoteFileEditorDialog(editorVm).ViewModel);
            editorVm.CreateBackupOnSave = true;
            editorVm.Content = "server_name new.local;\n";
            Assert.True(await editorVm.SaveAsync());
            Assert.Equal("server_name new.local;\n", Encoding.UTF8.GetString(sftp.ReadBytes("/etc/nginx/site.conf")));
            Assert.Equal("server_name old.local;\n", Encoding.UTF8.GetString(sftp.ReadBytes("/etc/nginx/site.conf.bak")));

            await editorVm.DisposeAsync();
            Assert.False(File.Exists(doc.Handle.LocalPath));
            await AssertPermissionsDialogModelAsync(sftp);
        }
        finally
        {
            TryDeleteTempDirectory(tempDir);
        }
    }

    private static UiFakeSftpClient CreateSeededDeploySftp()
    {
        var sftp = new UiFakeSftpClient("/home/deploy");
        sftp.SeedDirectory("/home/deploy/logs");
        sftp.SeedFile("/home/deploy/app.conf", Encoding.UTF8.GetBytes("port=8080\n"));
        sftp.SeedFile("/home/deploy/.env", Encoding.UTF8.GetBytes("SECRET=1\n"));
        sftp.SeedFile("/home/deploy/logs/server.log", Encoding.UTF8.GetBytes("started\n"));
        return sftp;
    }

    private static async Task<UiFakeSshTransport> ConnectAndAssertAutoOpenAsync(
        MainWindow window,
        UiFakeSshTransportFactory factory)
    {
        MainWindowViewModel mainVm = Assert.IsType<MainWindowViewModel>(window.DataContext);
        SessionTreeViewModel tree = Assert.IsType<SessionTreeViewModel>(mainVm.SessionTree);
        SftpBrowserViewModel sftpVm = Assert.IsType<SftpBrowserViewModel>(mainVm.SftpBrowser);
        await tree.LoadAsync();

        window.ShowSftpSidebarPanel();
        Assert.False(sftpVm.IsBoundToSshSession);
        window.ShowSessionsSidebarPanel();

        var session = new SessionDefinition(
            "s-sftp-01", null, "prod-sftp", ProtocolType.Ssh, "prod-sftp.internal", 22,
            new SessionOverrides(Username: "deploy", SftpAutoOpen: true));
        await tree.SaveSessionAsync(session, isNew: true);
        await tree.ActivateNodeAsync(Assert.Single(tree.VisibleNodes, n => n.Id == session.Id));
        UiFakeSshTransport transport = await factory.WaitForStartedAsync(0, TimeSpan.FromSeconds(5));
        await WaitUntilAsync(() => sftpVm.IsBoundToSshSession && sftpVm.CurrentPath == "/home/deploy", TimeSpan.FromSeconds(5));

        Assert.True(mainVm.IsSftpPanelActive);
        Assert.Equal(1, transport.OpenSftpCallCount);
        Assert.Contains(sftpVm.VisibleEntries, e => e.Name == "app.conf");
        Assert.DoesNotContain(sftpVm.VisibleEntries, e => e.Name == ".env");
        sftpVm.ToggleHiddenFiles();
        Assert.Contains(sftpVm.VisibleEntries, e => e.Name == ".env");
        return transport;
    }

    private static async Task AssertOsc7FollowAndUploadAsync(
        MainWindow window,
        UiFakeSshTransport transport,
        UiFakeSftpClient sftp,
        string tempDir)
    {
        SftpBrowserViewModel sftpVm = Assert.IsType<SftpBrowserViewModel>(((MainWindowViewModel)window.DataContext!).SftpBrowser);
        SftpFileItemViewModel appConf = Assert.Single(sftpVm.VisibleEntries, e => e.Name == "app.conf");
        string[] headers = window.SftpSidebarView.BuildContextMenu(appConf).Items.OfType<MenuItem>()
            .Select(m => m.Header?.ToString() ?? string.Empty).ToArray();
        Assert.Contains("Edit (Built-in Editor)", headers);
        Assert.Contains("Permissions (chmod/chown)...", headers);

        transport.EmitOutput("\x1b]7;file://prod-sftp.internal/home/deploy/logs\x07");
        await WaitUntilAsync(() => sftpVm.CurrentPath == "/home/deploy/logs", TimeSpan.FromSeconds(5));
        Assert.Equal(string.Empty, transport.WrittenText);

        sftpVm.FollowTerminalFolder = false;
        transport.EmitOutput("\x1b]7;file://prod-sftp.internal/home/deploy\x07");
        await Task.Delay(60);
        Assert.Equal("/home/deploy/logs", sftpVm.CurrentPath);

        string localUpload = Path.Combine(tempDir, "upload-me.txt");
        await File.WriteAllTextAsync(localUpload, "hello-sftp-upload");
        Assert.Single(sftpVm.EnqueueUploadLocalPaths([localUpload]));
        await WaitUntilAsync(() => sftp.ContainsPath("/home/deploy/logs/upload-me.txt"), TimeSpan.FromSeconds(5));
        Assert.True(sftpVm.TransferStrip.HasTransfers);
    }

    private static async Task<UiFakeSshTransport> ConnectTwoHostsAsync(MainWindow window, UiFakeSshTransportFactory factory)
    {
        SessionTreeViewModel tree = Assert.IsType<SessionTreeViewModel>(((MainWindowViewModel)window.DataContext!).SessionTree);
        await tree.LoadAsync();
        var hostA = new SessionDefinition("s-host-a", null, "host-a", ProtocolType.Ssh, "a.internal", 22, new SessionOverrides(Username: "ops"));
        var hostB = new SessionDefinition("s-host-b", null, "host-b", ProtocolType.Ssh, "b.internal", 22, new SessionOverrides(Username: "ops"));
        await tree.SaveSessionAsync(hostA, isNew: true);
        await tree.SaveSessionAsync(hostB, isNew: true);

        await tree.ActivateNodeAsync(Assert.Single(tree.VisibleNodes, n => n.Id == hostA.Id));
        UiFakeSshTransport transportA = await factory.WaitForStartedAsync(0, TimeSpan.FromSeconds(5));
        await tree.ActivateNodeAsync(Assert.Single(tree.VisibleNodes, n => n.Id == hostB.Id));
        _ = await factory.WaitForStartedAsync(1, TimeSpan.FromSeconds(5));
        await WaitUntilAsync(() => window.GetActiveSshBindings().Count == 2, TimeSpan.FromSeconds(5));
        return transportA;
    }

    private static async Task AssertCommanderRelayDeclineAndSelfGuardAsync(
        AppCompositionRoot root,
        MainWindow window,
        UiFakeSshTransport transportA,
        UiFakeSftpClient sftpA,
        UiFakeSftpClient sftpB,
        string tempDir)
    {
        bool directPrompted = false;
        using var vm = new SftpCommanderViewModel(
            root.TransferQueue, window.GetActiveSshBindings(), window.GetActiveSshBindings()[0],
            w => { directPrompted = true; Assert.NotNull(new DirectTransferWarningDialog(new DirectTransferWarningViewModel(w)).ViewModel); return Task.FromResult(false); });
        Assert.NotNull(new SftpCommanderWindow(vm).ViewModel);

        vm.LeftPane.SelectedSource = Assert.Single(vm.LeftPane.AvailableSources, s => s.DisplayName.Contains("host-a", StringComparison.Ordinal));
        vm.RightPane.SelectedSource = Assert.Single(vm.RightPane.AvailableSources, s => s.DisplayName.Contains("host-b", StringComparison.Ordinal));
        await vm.InitializeAsync("/srv/a", "/srv/b");

        vm.SetActivePane(vm.LeftPane);
        vm.LeftPane.SelectedEntry = Assert.Single(vm.LeftPane.VisibleEntries, e => e.Name == "release.tar");
        Assert.NotNull(await vm.CopySelectedAsync());
        await WaitUntilAsync(() => sftpB.ContainsPath("/srv/b/release.tar"), TimeSpan.FromSeconds(5));
        Assert.False(directPrompted);

        vm.IsDirectHostToHostMode = true;
        Assert.Null(await vm.CopySelectedAsync());
        Assert.True(directPrompted);
        Assert.Empty(transportA.ExecutedCommands);

        // Self-move on same session + same path must be rejected without deleting source!
        vm.RightPane.SelectedSource = vm.LeftPane.SelectedSource;
        await vm.RightPane.NavigateToAsync("/srv/a");
        Assert.Null(await vm.MoveSelectedAsync());
        Assert.True(sftpA.ContainsPath("/srv/a/release.tar"));

        // Local directory copy into descendant must also be rejected
        string parentDir = Path.Combine(tempDir, "self-dir");
        string childDir = Path.Combine(parentDir, "nested");
        Directory.CreateDirectory(childDir);
        vm.LeftPane.SelectedSource = CommanderSourceOption.Local;
        vm.RightPane.SelectedSource = CommanderSourceOption.Local;
        await vm.InitializeAsync(tempDir, childDir);
        vm.LeftPane.SelectedEntry = Assert.Single(vm.LeftPane.VisibleEntries, e => e.Name == "self-dir");
        Assert.Null(await vm.CopySelectedAsync());
    }

    private static async Task AssertPermissionsDialogModelAsync(UiFakeSftpClient sftp)
    {
        RemoteFileEntry entry = (await sftp.TryStatAsync("/etc/nginx/site.conf"))!;
        var permVm = new SftpPermissionsViewModel(SftpFileItemViewModel.FromRemote(entry));
        Assert.NotNull(new SftpPermissionsDialog(permVm).ViewModel);
        permVm.OctalText = "0755";
        Assert.Equal("-rwxr-xr-x", permVm.SymbolicPreview);
        permVm.UserIdText = "1000";
        permVm.GroupIdText = "1000";
        Assert.True(permVm.TryBuildResult(out SftpPermissionsResult? permResult));
        Assert.Equal(0x1EDu, permResult!.UnixPermissions);
    }

    private sealed class ThrowingExternalEditorLauncher : IExternalEditorLauncher
    {
        public void Launch(string localFilePath, string? configuredEditorPath = null) =>
            throw new InvalidOperationException("Simulated editor launch failure.");
    }
}
