using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Sessions;
using OmniXterm.UI.Composition;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.ViewModels.Sessions;
using OmniXterm.UI.ViewModels.Sftp;
using OmniXterm.UI.Views;
using OmniXterm.UI.Views.Dialogs;
using Xunit;
using static OmniXterm.UiTests.M304UiQaTestHelpers;
using static OmniXterm.UiTests.WorkspaceUiTestHelpers;

namespace OmniXterm.UiTests;

public sealed class M304CommanderAndTransfersQaUiTests
{
    [AvaloniaFact]
    public async Task Commander_LocalToRemote_CopyDownloadAndMove_WorkEndToEnd()
    {
        var sftp = new QaFakeSftpClient("/srv/remote");
        sftp.SeedFile("/srv/remote/download-me.txt", Encoding.UTF8.GetBytes("dl-body"));

        var factory = new QaFakeSshTransportFactory(_ => sftp);
        using AppCompositionRoot root = CreateSftpCompositionRoot(factory, autoOpenSftpOnSshConnect: true, out string tempDir);
        string localDir = await SeedLocalPaneFilesAsync(tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();
            await ConnectHostsAsync(window, factory, [("s-loc-a", "host-a", "192.0.2.21")]);

            using var commanderVm = new SftpCommanderViewModel(
                root.TransferQueue, window.GetActiveSshBindings(), window.GetActiveSshBindings()[0], _ => Task.FromResult(false));
            Assert.NotNull(new SftpCommanderWindow(commanderVm).ViewModel);

            commanderVm.LeftPane.SelectedSource = Assert.Single(commanderVm.LeftPane.AvailableSources, s => s.IsLocal);
            commanderVm.RightPane.SelectedSource = Assert.Single(commanderVm.RightPane.AvailableSources, s => !s.IsLocal);
            await commanderVm.InitializeAsync(localDir, "/srv/remote");

            await VerifyLocalRemoteCopyDownloadMoveAsync(commanderVm, sftp, localDir);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task Commander_RemoteToRemote_ClientRelayMove_AndDirectHostToHostConfirmed()
    {
        var sftpA = new QaFakeSftpClient("/srv/a");
        sftpA.SeedFile("/srv/a/move-me.bin", Encoding.UTF8.GetBytes("relay-move-data"));
        sftpA.SeedFile("/srv/a/direct.bin", Encoding.UTF8.GetBytes("direct-data"));
        var sftpB = new QaFakeSftpClient("/srv/b");

        int idx = 0;
        var factory = new QaFakeSshTransportFactory(_ => Interlocked.Increment(ref idx) == 1 ? sftpA : sftpB);
        using AppCompositionRoot root = CreateSftpCompositionRoot(factory, autoOpenSftpOnSshConnect: true, out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();
            QaFakeSshTransport[] transports = await ConnectHostsAsync(
                window, factory, [("s-r-a", "host-a", "192.0.2.21"), ("s-r-b", "host-b", "192.0.2.22")]);

            await VerifyRemoteRelayMoveAndDirectConfirmAsync(root, window, transports[0], sftpA, sftpB);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task SftpSidebar_DirectoryUpload_AndTransferStrip_PauseResumeCancel_WorkCleanly()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sftp = new QaFakeSftpClient("/home/deploy");
        var factory = new QaFakeSshTransportFactory(_ => sftp);
        using AppCompositionRoot root = CreateSftpCompositionRoot(factory, autoOpenSftpOnSshConnect: true, out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();
            await ConnectHostsAsync(window, factory, [("s-dnd", "host-dnd", "192.0.2.23")]);
            MainWindowViewModel mainVm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            SftpBrowserViewModel sftpVm = Assert.IsType<SftpBrowserViewModel>(mainVm.SftpBrowser);
            await WaitUntilAsync(() => sftpVm.IsBoundToSshSession && sftpVm.CurrentPath == "/home/deploy", TimeSpan.FromSeconds(5));

            await VerifyDirectoryUploadAsync(sftpVm, sftp, tempDir);
            await VerifyTransferStripPauseResumeCancelAsync(root, window, sftpVm, sftp, tempDir, gate);
        }
        finally
        {
            gate.TrySetResult();
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    private static async Task<string> SeedLocalPaneFilesAsync(string tempDir)
    {
        string localDir = Path.Combine(tempDir, "local-pane");
        Directory.CreateDirectory(localDir);
        await File.WriteAllTextAsync(Path.Combine(localDir, "upload-copy.txt"), "copy-body");
        await File.WriteAllTextAsync(Path.Combine(localDir, "upload-move.txt"), "move-body");
        return localDir;
    }

    private static async Task VerifyLocalRemoteCopyDownloadMoveAsync(
        SftpCommanderViewModel commanderVm,
        QaFakeSftpClient sftp,
        string localDir)
    {
        commanderVm.SetActivePane(commanderVm.LeftPane);
        commanderVm.LeftPane.SelectedEntry = Assert.Single(commanderVm.LeftPane.VisibleEntries, e => e.Name == "upload-copy.txt");
        Assert.NotNull(await commanderVm.CopySelectedAsync());
        await WaitUntilAsync(() => sftp.ContainsPath("/srv/remote/upload-copy.txt"), TimeSpan.FromSeconds(5));
        Assert.Equal("copy-body", Encoding.UTF8.GetString(sftp.ReadBytes("/srv/remote/upload-copy.txt")));
        Assert.True(File.Exists(Path.Combine(localDir, "upload-copy.txt")));

        commanderVm.SetActivePane(commanderVm.RightPane);
        commanderVm.RightPane.SelectedEntry = Assert.Single(commanderVm.RightPane.VisibleEntries, e => e.Name == "download-me.txt");
        Assert.NotNull(await commanderVm.CopySelectedAsync());
        string localDl = Path.Combine(localDir, "download-me.txt");
        await WaitUntilAsync(() => File.Exists(localDl), TimeSpan.FromSeconds(5));
        Assert.Equal("dl-body", await File.ReadAllTextAsync(localDl));

        string localMove = Path.Combine(localDir, "upload-move.txt");
        commanderVm.SetActivePane(commanderVm.LeftPane);
        commanderVm.LeftPane.SelectedEntry = Assert.Single(commanderVm.LeftPane.VisibleEntries, e => e.Name == "upload-move.txt");
        Assert.NotNull(await commanderVm.MoveSelectedAsync());
        await WaitUntilAsync(() => sftp.ContainsPath("/srv/remote/upload-move.txt") && !File.Exists(localMove), TimeSpan.FromSeconds(5));
        Assert.Equal("move-body", Encoding.UTF8.GetString(sftp.ReadBytes("/srv/remote/upload-move.txt")));
    }

    private static async Task VerifyRemoteRelayMoveAndDirectConfirmAsync(
        AppCompositionRoot root,
        MainWindow window,
        QaFakeSshTransport transportA,
        QaFakeSftpClient sftpA,
        QaFakeSftpClient sftpB)
    {
        DirectTransferSecurityWarning? capturedWarning = null;
        using var commanderVm = new SftpCommanderViewModel(
            root.TransferQueue,
            window.GetActiveSshBindings(),
            window.GetActiveSshBindings()[0],
            warning =>
            {
                capturedWarning = warning;
                Assert.NotNull(new DirectTransferWarningDialog(new DirectTransferWarningViewModel(warning)).ViewModel);
                return Task.FromResult(true);
            });

        commanderVm.LeftPane.SelectedSource = Assert.Single(commanderVm.LeftPane.AvailableSources, s => s.DisplayName.Contains("host-a", StringComparison.Ordinal));
        commanderVm.RightPane.SelectedSource = Assert.Single(commanderVm.RightPane.AvailableSources, s => s.DisplayName.Contains("host-b", StringComparison.Ordinal));
        await commanderVm.InitializeAsync("/srv/a", "/srv/b");

        commanderVm.SetActivePane(commanderVm.LeftPane);
        commanderVm.LeftPane.SelectedEntry = Assert.Single(commanderVm.LeftPane.VisibleEntries, e => e.Name == "move-me.bin");
        Assert.NotNull(await commanderVm.MoveSelectedAsync());
        await WaitUntilAsync(() => sftpB.ContainsPath("/srv/b/move-me.bin") && !sftpA.ContainsPath("/srv/a/move-me.bin"), TimeSpan.FromSeconds(5));
        Assert.Equal("relay-move-data", Encoding.UTF8.GetString(sftpB.ReadBytes("/srv/b/move-me.bin")));
        Assert.Null(capturedWarning);
        Assert.Empty(transportA.ExecutedCommands);

        commanderVm.IsDirectHostToHostMode = true;
        commanderVm.LeftPane.SelectedEntry = Assert.Single(commanderVm.LeftPane.VisibleEntries, e => e.Name == "direct.bin");
        string? directId = await commanderVm.CopySelectedAsync();
        Assert.NotNull(directId);
        await WaitUntilAsync(
            () => transportA.ExecutedCommands.Count > 0,
            TimeSpan.FromSeconds(5),
            $"Direct transfer did not execute command. All transfers: [{string.Join("; ", root.TransferQueue.GetSnapshot())}]");
        Assert.NotNull(capturedWarning);
        Assert.Equal("192.0.2.21", capturedWarning!.SourceHost);
        Assert.Equal("192.0.2.22", capturedWarning.DestinationHost);
        Assert.Contains("scp", transportA.ExecutedCommands[0], StringComparison.OrdinalIgnoreCase);
    }

    private static async Task VerifyDirectoryUploadAsync(
        SftpBrowserViewModel sftpVm,
        QaFakeSftpClient sftp,
        string tempDir)
    {
        string localBundle = Path.Combine(tempDir, "bundle");
        Directory.CreateDirectory(Path.Combine(localBundle, "sub"));
        await File.WriteAllTextAsync(Path.Combine(localBundle, "sub", "item.txt"), "nested-ok");
        IReadOnlyList<string> dirIds = sftpVm.EnqueueUploadLocalPaths([localBundle]);
        Assert.Single(dirIds);
        await WaitUntilAsync(() => sftp.ContainsPath("/home/deploy/bundle/sub/item.txt"), TimeSpan.FromSeconds(5));
        Assert.Equal("nested-ok", Encoding.UTF8.GetString(sftp.ReadBytes("/home/deploy/bundle/sub/item.txt")));
    }

    private static async Task VerifyTransferStripPauseResumeCancelAsync(
        AppCompositionRoot root,
        MainWindow window,
        SftpBrowserViewModel sftpVm,
        QaFakeSftpClient sftp,
        string tempDir,
        TaskCompletionSource gate)
    {
        var uploadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        sftp.OnUploadChunkAsync = async ct =>
        {
            uploadStarted.TrySetResult();
            await gate.Task.WaitAsync(ct);
        };

        string slowFile = Path.Combine(tempDir, "slow.bin");
        await File.WriteAllBytesAsync(slowFile, new byte[4096]);
        string transferId = Assert.Single(sftpVm.EnqueueUploadLocalPaths([slowFile]));
        await uploadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitUntilAsync(() => sftpVm.TransferStrip.PrimaryTransfer?.TransferId == transferId, TimeSpan.FromSeconds(5));
        FlushUi();

        FindTransferStripButton(window.SftpSidebarView, "Pause").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        FlushUi();
        await WaitUntilAsync(() => root.TransferQueue.GetTransfer(transferId)?.State == TransferState.Paused, TimeSpan.FromSeconds(5));

        FindTransferStripButton(window.SftpSidebarView, "Resume").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        FlushUi();
        await WaitUntilAsync(
            () => root.TransferQueue.GetTransfer(transferId)?.State is TransferState.Queued or TransferState.Running,
            TimeSpan.FromSeconds(5));

        FindTransferStripButton(window.SftpSidebarView, "Cancel").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        FlushUi();
        await WaitUntilAsync(() => root.TransferQueue.GetTransfer(transferId)?.State == TransferState.Canceled, TimeSpan.FromSeconds(5));
        gate.TrySetResult();
    }

    private static async Task<QaFakeSshTransport[]> ConnectHostsAsync(
        MainWindow window,
        QaFakeSshTransportFactory factory,
        (string Id, string Name, string Host)[] hosts)
    {
        MainWindowViewModel mainVm = Assert.IsType<MainWindowViewModel>(window.DataContext);
        SessionTreeViewModel tree = Assert.IsType<SessionTreeViewModel>(mainVm.SessionTree);
        await tree.LoadAsync();

        var result = new QaFakeSshTransport[hosts.Length];
        for (int i = 0; i < hosts.Length; i++)
        {
            var def = new SessionDefinition(
                hosts[i].Id, null, hosts[i].Name, ProtocolType.Ssh, hosts[i].Host, 22,
                new SessionOverrides(Username: "ops", SftpAutoOpen: true));
            await tree.SaveSessionAsync(def, isNew: true);
            await tree.ActivateNodeAsync(Assert.Single(tree.VisibleNodes, n => n.Id == def.Id));
            result[i] = await factory.WaitForStartedAsync(i, TimeSpan.FromSeconds(5));
        }

        await WaitUntilAsync(() => window.GetActiveSshBindings().Count == hosts.Length, TimeSpan.FromSeconds(5));
        FlushUi();
        return result;
    }

    private static Button FindTransferStripButton(Control sidebarView, params string[] keywords)
    {
        Button? match = sidebarView.GetVisualDescendants().OfType<Button>().FirstOrDefault(b =>
        {
            string label = (b.Content?.ToString() ?? string.Empty) + " "
                + (ToolTip.GetTip(b)?.ToString() ?? string.Empty) + " " + (b.Name ?? string.Empty);
            return keywords.Any(k => label.Contains(k, StringComparison.OrdinalIgnoreCase));
        });
        Assert.NotNull(match);
        return match!;
    }
}
