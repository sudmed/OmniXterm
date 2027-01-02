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
using Xunit;
using static OmniXterm.UiTests.M304UiQaTestHelpers;
using static OmniXterm.UiTests.WorkspaceUiTestHelpers;

namespace OmniXterm.UiTests;

public sealed class M304SftpSidebarQaUiTests
{
    [AvaloniaFact]
    public async Task ActivityRail_SftpButton_IsEnabled_AndSwitchesBetweenSessionsAndSftpPanels()
    {
        var factory = new QaFakeSshTransportFactory(_ => new QaFakeSftpClient("/home/deploy"));
        using AppCompositionRoot root = CreateSftpCompositionRoot(factory, autoOpenSftpOnSshConnect: true, out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            MainWindowViewModel mainVm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            Button sftpRailBtn = FindRailButton(window, "SFTP");
            Button sessionsRailBtn = FindRailButton(window, "Sessions");

            Assert.True(sftpRailBtn.IsEnabled);
            Assert.False(mainVm.IsSftpPanelActive);

            sftpRailBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            FlushUi();
            Assert.True(mainVm.IsSftpPanelActive);
            Assert.True(window.SftpSidebarView.IsVisible);

            sessionsRailBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            FlushUi();
            Assert.False(mainVm.IsSftpPanelActive);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task SftpSidebar_DoesNotAutoOpen_WhenGlobalOptionFalse_OrSessionOverrideFalse()
    {
        await AssertDoesNotAutoOpenAsync(globalAutoOpen: false, sessionOverride: null, host: "192.0.2.11");
        await AssertDoesNotAutoOpenAsync(globalAutoOpen: true, sessionOverride: false, host: "192.0.2.12");
    }

    [AvaloniaFact]
    public async Task SftpSidebar_VisualTree_HasCompactToolbar_PathBar_DenseRowsAndColumns_AndFollowCheckbox()
    {
        var sftp = new QaFakeSftpClient("/home/deploy");
        sftp.SeedFile("/home/deploy/service.conf", Encoding.UTF8.GetBytes("port=8080\n"));

        var factory = new QaFakeSshTransportFactory(_ => sftp);
        using AppCompositionRoot root = CreateSftpCompositionRoot(factory, autoOpenSftpOnSshConnect: true, out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            MainWindowViewModel mainVm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            SftpBrowserViewModel sftpVm = Assert.IsType<SftpBrowserViewModel>(mainVm.SftpBrowser);
            await ConnectSshSessionAsync(mainVm, factory, "s-ui-tree", "192.0.2.13", sftpOverride: true);
            await WaitUntilAsync(() => sftpVm.IsBoundToSshSession && sftpVm.VisibleEntries.Count > 0, TimeSpan.FromSeconds(5));
            FlushUi();

            AssertCompactToolbarButtons(window.SftpSidebarView);
            AssertPathBarColumnsAndDenseRows(window.SftpSidebarView, "/home/deploy");

            CheckBox followBox = Assert.Single(
                window.SftpSidebarView.GetVisualDescendants().OfType<CheckBox>(),
                cb => (cb.Content?.ToString() ?? string.Empty).Contains("Follow", StringComparison.OrdinalIgnoreCase));
            Assert.True(followBox.IsChecked);
            followBox.IsChecked = false;
            FlushUi();
            Assert.False(sftpVm.FollowTerminalFolder);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task FollowTerminalFolder_HandlesPercentEncodedOsc7_RejectsInvalidSchemes_AndPassiveFallbackZeroStdin()
    {
        var sftp = new QaFakeSftpClient("/home/deploy");
        sftp.SeedDirectory("/home/deploy/my logs");
        sftp.SeedDirectory("/home/deploy/my logs/app dir");
        sftp.SeedFile("/home/deploy/my logs/app dir/notes.txt", Encoding.UTF8.GetBytes("ok\n"));
        sftp.SeedDirectory("/var");
        sftp.SeedDirectory("/var/log");
        sftp.SeedDirectory("/var/log/app");
        sftp.SeedFile("/var/log/app/access.log", Encoding.UTF8.GetBytes("200\n"));

        var factory = new QaFakeSshTransportFactory(_ => sftp);
        using AppCompositionRoot root = CreateSftpCompositionRoot(factory, autoOpenSftpOnSshConnect: true, out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            MainWindowViewModel mainVm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            SftpBrowserViewModel sftpVm = Assert.IsType<SftpBrowserViewModel>(mainVm.SftpBrowser);
            QaFakeSshTransport transport = await ConnectSshSessionAsync(mainVm, factory, "s-follow", "192.0.2.10", sftpOverride: true);
            await WaitUntilAsync(() => sftpVm.IsBoundToSshSession && sftpVm.CurrentPath == "/home/deploy", TimeSpan.FromSeconds(5));

            // 1) Percent-encoded OSC 7 path with spaces
            transport.EmitOutput("\x1b]7;file://192.0.2.10/home/deploy/my%20logs/app%20dir\x07");
            await WaitUntilAsync(() => sftpVm.CurrentPath == "/home/deploy/my logs/app dir", TimeSpan.FromSeconds(5));
            Assert.Contains(sftpVm.VisibleEntries, e => e.Name == "notes.txt");

            // 2) Invalid / non-file schemes rejected cleanly without crash
            transport.EmitOutput("\x1b]7;http://192.0.2.10/var/log/app\x07");
            transport.EmitOutput("\x1b]7;file:///C:/Windows/System32\x07");
            await Task.Delay(100);
            FlushUi();
            Assert.Equal("/home/deploy/my logs/app dir", sftpVm.CurrentPath);
            Assert.Equal(string.Empty, transport.WrittenText);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task FollowTerminalFolder_PassivePromptFallback_FollowsWithoutOsc7_AndZeroStdinInjection()
    {
        var sftp = new QaFakeSftpClient("/home/deploy");
        sftp.SeedDirectory("/var");
        sftp.SeedDirectory("/var/log");
        sftp.SeedDirectory("/var/log/app");
        sftp.SeedFile("/var/log/app/access.log", Encoding.UTF8.GetBytes("200\n"));

        var factory = new QaFakeSshTransportFactory(_ => sftp);
        using AppCompositionRoot root = CreateSftpCompositionRoot(factory, autoOpenSftpOnSshConnect: true, out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            MainWindowViewModel mainVm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            SftpBrowserViewModel sftpVm = Assert.IsType<SftpBrowserViewModel>(mainVm.SftpBrowser);
            QaFakeSshTransport transport = await ConnectSshSessionAsync(mainVm, factory, "s-fallback", "192.0.2.14", sftpOverride: true);
            await WaitUntilAsync(() => sftpVm.IsBoundToSshSession && sftpVm.CurrentPath == "/home/deploy", TimeSpan.FromSeconds(5));

            // Shell without OSC 7 emits prompt with working directory
            transport.EmitOutput("deploy@app-01:/var/log/app$ \r\n");
            await Task.Delay(100);
            FlushUi();
            if (sftpVm.CurrentPath != "/var/log/app")
            {
                transport.EmitOutput("deploy@app-01:/var/log/app$ ");
            }

            await WaitUntilAsync(() => sftpVm.CurrentPath == "/var/log/app", TimeSpan.FromSeconds(3),
                $"Expected passive prompt fallback to navigate to /var/log/app, actual: '{sftpVm.CurrentPath}'.");
            Assert.Contains(sftpVm.VisibleEntries, e => e.Name == "access.log");
            Assert.Equal(string.Empty, transport.WrittenText);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    private static async Task AssertDoesNotAutoOpenAsync(bool globalAutoOpen, bool? sessionOverride, string host)
    {
        var sftp = new QaFakeSftpClient("/home/deploy");
        var factory = new QaFakeSshTransportFactory(_ => sftp);
        using AppCompositionRoot root = CreateSftpCompositionRoot(factory, autoOpenSftpOnSshConnect: globalAutoOpen, out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            MainWindowViewModel mainVm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            SftpBrowserViewModel sftpVm = Assert.IsType<SftpBrowserViewModel>(mainVm.SftpBrowser);
            QaFakeSshTransport transport = await ConnectSshSessionAsync(mainVm, factory, $"s-noauto-{host}", host, sessionOverride);
            await WaitUntilAsync(() => transport.IsRunning, TimeSpan.FromSeconds(5));
            await Task.Delay(120);
            FlushUi();

            Assert.False(mainVm.IsSftpPanelActive);

            // Clicking the SFTP activity-rail button manually opens and binds SFTP to the active SSH tab
            FindRailButton(window, "SFTP").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(() => mainVm.IsSftpPanelActive && sftpVm.IsBoundToSshSession, TimeSpan.FromSeconds(5),
                $"Manual SFTP open failed: IsSftpPanelActive={mainVm.IsSftpPanelActive}, IsBound={sftpVm.IsBoundToSshSession}");
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    private static async Task<QaFakeSshTransport> ConnectSshSessionAsync(
        MainWindowViewModel mainVm,
        QaFakeSshTransportFactory factory,
        string id,
        string host,
        bool? sftpOverride)
    {
        SessionTreeViewModel tree = Assert.IsType<SessionTreeViewModel>(mainVm.SessionTree);
        await tree.LoadAsync();
        var def = new SessionDefinition(
            Id: id,
            FolderId: null,
            Name: $"ssh-{host}",
            Protocol: ProtocolType.Ssh,
            Host: host,
            Port: 22,
            Overrides: new SessionOverrides(Username: "deploy", SftpAutoOpen: sftpOverride));
        await tree.SaveSessionAsync(def, isNew: true);
        SessionTreeNodeViewModel node = Assert.Single(tree.VisibleNodes, n => n.Id == id);
        await tree.ActivateNodeAsync(node);
        return await factory.WaitForStartedAsync(0, TimeSpan.FromSeconds(5));
    }

    private static Button FindRailButton(MainWindow window, string keyword)
    {
        Button? match = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b =>
        {
            string tip = ToolTip.GetTip(b)?.ToString() ?? string.Empty;
            string name = b.Name ?? string.Empty;
            return tip.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || name.Contains(keyword, StringComparison.OrdinalIgnoreCase);
        });
        Assert.NotNull(match);
        return match!;
    }

    private static void AssertCompactToolbarButtons(Control sidebarView)
    {
        string[] tips = sidebarView.GetVisualDescendants().OfType<Button>()
            .Select(b => (ToolTip.GetTip(b)?.ToString() ?? string.Empty) + " " + (b.Name ?? string.Empty))
            .ToArray();

        string[] required = ["Up", "Refresh", "Upload", "Download", "Folder", "File", "Delete", "Permission", "Commander", "Hidden"];
        foreach (string token in required)
        {
            Assert.Contains(tips, t => t.Contains(token, StringComparison.OrdinalIgnoreCase));
        }
    }

    private static void AssertPathBarColumnsAndDenseRows(Control sidebarView, string expectedPath)
    {
        TextBox pathBox = Assert.Single(
            sidebarView.GetVisualDescendants().OfType<TextBox>(),
            tb => string.Equals(tb.Text, expectedPath, StringComparison.Ordinal));
        Assert.False(pathBox.IsReadOnly);

        string[] textBlocks = sidebarView.GetVisualDescendants().OfType<TextBlock>()
            .Select(tb => tb.Text ?? string.Empty)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct()
            .ToArray();
        foreach (string col in new[] { "Name", "Size", "Modified", "Perm", "Owner" })
        {
            Assert.True(
                textBlocks.Any(t => t.Contains(col, StringComparison.OrdinalIgnoreCase)),
                $"Missing column '{col}'. Actual TextBlocks: [{string.Join(", ", textBlocks)}]");
        }

        ListBoxItem rowItem = Assert.Single(sidebarView.GetVisualDescendants().OfType<ListBoxItem>());
        double rowHeight = rowItem.Bounds.Height > 0 ? rowItem.Bounds.Height : rowItem.MinHeight;
        Assert.InRange(rowHeight, 19.0, 23.0);
    }
}
