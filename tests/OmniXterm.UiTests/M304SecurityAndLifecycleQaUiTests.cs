using System.Text;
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
using Xunit;
using static OmniXterm.UiTests.M304UiQaTestHelpers;
using static OmniXterm.UiTests.WorkspaceUiTestHelpers;

namespace OmniXterm.UiTests;

public sealed class M304SecurityAndLifecycleQaUiTests
{
    [AvaloniaFact]
    public async Task ProcessExternalEditorLauncher_BlocksSiblingPrefix_Traversal_AndDirectoryLaunch()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"ox-m304-launch-{Guid.NewGuid():N}");
        string allowedDir = Path.Combine(tempRoot, "temp-edit");
        string siblingPrefixDir = Path.Combine(tempRoot, "temp-edit-evil");
        Directory.CreateDirectory(allowedDir);
        Directory.CreateDirectory(siblingPrefixDir);
        try
        {
            string siblingFile = Path.Combine(siblingPrefixDir, "payload.txt");
            string parentFile = Path.Combine(tempRoot, "escape.txt");
            await File.WriteAllTextAsync(siblingFile, "evil");
            await File.WriteAllTextAsync(parentFile, "escape");

            var launcher = new ProcessExternalEditorLauncher(allowedDir);

            Assert.Throws<UnauthorizedAccessException>(() => launcher.Launch(siblingFile));
            Assert.Throws<UnauthorizedAccessException>(() => launcher.Launch(Path.Combine(allowedDir, "..", "escape.txt")));
            Assert.ThrowsAny<Exception>(() => launcher.Launch(allowedDir));
            Assert.ThrowsAny<Exception>(() => launcher.Launch("   "));
        }
        finally
        {
            TryDeleteTempDirectory(tempRoot);
        }
    }

    [AvaloniaFact]
    public async Task ClosingOneOfTwoSshTabs_CleansOnlyClosedTabBindingAndTempDir_PreservesOtherTab()
    {
        var sftpA = new QaFakeSftpClient("/srv/a");
        sftpA.SeedFile("/srv/a/a.conf", Encoding.UTF8.GetBytes("A\n"));
        var sftpB = new QaFakeSftpClient("/srv/b");
        sftpB.SeedFile("/srv/b/b.conf", Encoding.UTF8.GetBytes("B\n"));

        int idx = 0;
        var factory = new QaFakeSshTransportFactory(_ => Interlocked.Increment(ref idx) == 1 ? sftpA : sftpB);
        using AppCompositionRoot root = CreateSftpCompositionRoot(factory, autoOpenSftpOnSshConnect: true, out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();
            (QaFakeSshTransport tA, WorkspaceTab tabA, QaFakeSshTransport tB) = await OpenTwoSshTabsAsync(window, factory);

            RemoteFileEditHandle hA = await root.RemoteFileEditSyncService.OpenForExternalEditAsync(tA.SessionId, sftpA, "/srv/a/a.conf");
            RemoteFileEditHandle hB = await root.RemoteFileEditSyncService.OpenForExternalEditAsync(tB.SessionId, sftpB, "/srv/b/b.conf");

            Assert.True(await window.Workspace.CloseTabAsync(tabA.TabId));
            FlushUi();

            Assert.Single(window.GetActiveSshBindings());
            Assert.False(root.TransferSessionRegistry.TryGet(tA.SessionId, out _));
            Assert.True(root.TransferSessionRegistry.TryGet(tB.SessionId, out _));
            Assert.False(File.Exists(hA.LocalPath));
            Assert.False(Directory.Exists(Path.GetDirectoryName(hA.LocalDirectory)!));
            Assert.True(File.Exists(hB.LocalPath));
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task Commander_BlocksRemoteDescendantAndLocalSelfMove_AllowsSiblingPrefixCopy()
    {
        var sftp = new QaFakeSftpClient("/srv/app");
        sftp.SeedDirectory("/srv");
        sftp.SeedDirectory("/srv/app/nested");
        sftp.SeedFile("/srv/app/nested/keep.txt", Encoding.UTF8.GetBytes("keep"));
        sftp.SeedDirectory("/srv/app2");

        var factory = new QaFakeSshTransportFactory(_ => sftp);
        using AppCompositionRoot root = CreateSftpCompositionRoot(factory, autoOpenSftpOnSshConnect: true, out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();
            await ConnectSingleHostAsync(window, factory, "s-guard", "host-guard", "192.0.2.30");

            using var vm = new SftpCommanderViewModel(
                root.TransferQueue, window.GetActiveSshBindings(), window.GetActiveSshBindings()[0], _ => Task.FromResult(false));

            await AssertRemoteDescendantBlockedAsync(vm, sftp);
            await AssertLocalSelfMoveBlockedAndSiblingAllowedAsync(vm, tempDir);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    private static async Task<(QaFakeSshTransport TransportA, WorkspaceTab TabA, QaFakeSshTransport TransportB)> OpenTwoSshTabsAsync(
        MainWindow window,
        QaFakeSshTransportFactory factory)
    {
        MainWindowViewModel mainVm = Assert.IsType<MainWindowViewModel>(window.DataContext);
        SessionTreeViewModel tree = Assert.IsType<SessionTreeViewModel>(mainVm.SessionTree);
        await tree.LoadAsync();

        var hostA = new SessionDefinition("s-tab-a", null, "tab-a", ProtocolType.Ssh, "192.0.2.31", 22, new SessionOverrides(Username: "ops", SftpAutoOpen: true));
        var hostB = new SessionDefinition("s-tab-b", null, "tab-b", ProtocolType.Ssh, "192.0.2.32", 22, new SessionOverrides(Username: "ops", SftpAutoOpen: true));
        await tree.SaveSessionAsync(hostA, isNew: true);
        await tree.SaveSessionAsync(hostB, isNew: true);

        await tree.ActivateNodeAsync(Assert.Single(tree.VisibleNodes, n => n.Id == hostA.Id));
        QaFakeSshTransport tA = await factory.WaitForStartedAsync(0, TimeSpan.FromSeconds(5));
        WorkspaceTab tabA = Assert.IsType<WorkspaceTab>(window.Workspace.ActiveTab);

        await tree.ActivateNodeAsync(Assert.Single(tree.VisibleNodes, n => n.Id == hostB.Id));
        QaFakeSshTransport tB = await factory.WaitForStartedAsync(1, TimeSpan.FromSeconds(5));
        await WaitUntilAsync(() => window.GetActiveSshBindings().Count == 2, TimeSpan.FromSeconds(5));
        return (tA, tabA, tB);
    }

    private static async Task ConnectSingleHostAsync(
        MainWindow window,
        QaFakeSshTransportFactory factory,
        string id,
        string name,
        string host)
    {
        MainWindowViewModel mainVm = Assert.IsType<MainWindowViewModel>(window.DataContext);
        SessionTreeViewModel tree = Assert.IsType<SessionTreeViewModel>(mainVm.SessionTree);
        await tree.LoadAsync();
        var def = new SessionDefinition(id, null, name, ProtocolType.Ssh, host, 22, new SessionOverrides(Username: "ops", SftpAutoOpen: true));
        await tree.SaveSessionAsync(def, isNew: true);
        await tree.ActivateNodeAsync(Assert.Single(tree.VisibleNodes, n => n.Id == id));
        _ = await factory.WaitForStartedAsync(0, TimeSpan.FromSeconds(5));
        await WaitUntilAsync(() => window.GetActiveSshBindings().Count == 1, TimeSpan.FromSeconds(5));
    }

    private static async Task AssertRemoteDescendantBlockedAsync(SftpCommanderViewModel vm, QaFakeSftpClient sftp)
    {
        CommanderSourceOption remoteSrc = Assert.Single(vm.LeftPane.AvailableSources, s => !s.IsLocal);
        vm.LeftPane.SelectedSource = remoteSrc;
        vm.RightPane.SelectedSource = remoteSrc;
        await vm.InitializeAsync("/srv", "/srv/app/nested");

        vm.SetActivePane(vm.LeftPane);
        vm.LeftPane.SelectedEntry = Assert.Single(vm.LeftPane.VisibleEntries, e => e.Name == "app");
        Assert.Null(await vm.CopySelectedAsync());
        Assert.Null(await vm.MoveSelectedAsync());
        Assert.True(sftp.ContainsPath("/srv/app/nested/keep.txt"));
    }

    private static async Task AssertLocalSelfMoveBlockedAndSiblingAllowedAsync(SftpCommanderViewModel vm, string tempDir)
    {
        string localRoot = Path.Combine(tempDir, "local-guard");
        string appDir = Path.Combine(localRoot, "app");
        string nestedDir = Path.Combine(appDir, "nested");
        string siblingDir = Path.Combine(localRoot, "app2");
        Directory.CreateDirectory(nestedDir);
        Directory.CreateDirectory(siblingDir);
        string selfFile = Path.Combine(appDir, "keep.txt");
        await File.WriteAllTextAsync(selfFile, "keep-local");

        vm.LeftPane.SelectedSource = CommanderSourceOption.Local;
        vm.RightPane.SelectedSource = CommanderSourceOption.Local;
        await vm.InitializeAsync(appDir, appDir);

        vm.SetActivePane(vm.LeftPane);
        vm.LeftPane.SelectedEntry = Assert.Single(vm.LeftPane.VisibleEntries, e => e.Name == "keep.txt");
        Assert.Null(await vm.MoveSelectedAsync());
        Assert.True(File.Exists(selfFile));

        // Directory move into descendant rejected
        await vm.InitializeAsync(localRoot, nestedDir);
        vm.LeftPane.SelectedEntry = Assert.Single(vm.LeftPane.VisibleEntries, e => e.Name == "app");
        Assert.Null(await vm.MoveSelectedAsync());
        Assert.True(File.Exists(selfFile));

        // Sibling prefix (/local-guard/app -> /local-guard/app2) MUST NOT be false-positive blocked
        await vm.InitializeAsync(localRoot, siblingDir);
        vm.LeftPane.SelectedEntry = Assert.Single(vm.LeftPane.VisibleEntries, e => e.Name == "app");
        _ = await vm.CopySelectedAsync();
        Assert.True(File.Exists(Path.Combine(siblingDir, "app", "keep.txt")));
    }
}
