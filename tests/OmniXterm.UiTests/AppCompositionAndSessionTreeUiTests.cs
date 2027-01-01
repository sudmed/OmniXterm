using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using OmniXterm.Contracts.Sessions;
using OmniXterm.UI.Composition;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.ViewModels.Sessions;
using OmniXterm.UI.Views;
using Xunit;
using static OmniXterm.UiTests.WorkspaceUiTestHelpers;

namespace OmniXterm.UiTests;

public sealed class AppCompositionAndSessionTreeUiTests
{
    [AvaloniaFact]
    public async Task AppCompositionRoot_Wires_All_M2_Services_And_Supports_Sidebar_Collapse_Shortcut()
    {
        using AppCompositionRoot root = CreateIsolatedCompositionRoot(out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            Assert.True(root.IsPortableMode);
            Assert.NotNull(root.PathResolver);
            Assert.NotNull(root.SessionRepository);
            Assert.NotNull(root.InheritanceResolver);
            Assert.NotNull(root.SearchService);
            Assert.NotNull(root.VaultService);
            Assert.NotNull(root.WindowsCredentialProvider);
            Assert.NotNull(root.CliHookProvider);
            Assert.NotNull(root.SecretRedactor);
            Assert.NotNull(root.SecretResolver);
            Assert.NotNull(root.ProxyCommandTrustStore);
            Assert.NotNull(root.SessionImportService);
            Assert.NotNull(root.OpenSshConfigParser);
            Assert.NotNull(root.OpenSshConfigWatcher);
            Assert.NotNull(root.LocalShellDetector);
            Assert.Same(root, window.CompositionRoot);
            Assert.Same(root.LocalShellDetector, window.ShellDetector);
            Assert.Same(root.PtySessionFactory, window.PtySessionFactory);

            MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            Assert.NotNull(vm.SessionTree);

            window.Show();
            FlushUi();
            Assert.True(window.IsSidebarVisible);
            Assert.False(window.IsSidebarCollapsed);

            window.KeyPressQwerty(PhysicalKey.B, RawInputModifiers.Control);
            FlushUi();
            Assert.True(window.IsSidebarCollapsed);
            Assert.False(window.IsSidebarVisible);

            window.KeyPressQwerty(PhysicalKey.B, RawInputModifiers.Control);
            FlushUi();
            Assert.False(window.IsSidebarCollapsed);
            Assert.True(window.IsSidebarVisible);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task SessionTree_Crud_ProdBadges_Favorites_Recent_And_QuickConnect_Persist_Cleanly()
    {
        using AppCompositionRoot root = CreateIsolatedCompositionRoot(out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            SessionTreeViewModel tree = Assert.IsType<SessionTreeViewModel>(vm.SessionTree);
            await tree.LoadAsync();

            SessionFolder prodFolder = await tree.CreateFolderAsync(
                "Production",
                parentId: null,
                colorHex: "#D32F2F",
                overrides: new SessionOverrides(Username: "ops", Tags: ["prod"]));
            SessionFolder dbFolder = await tree.CreateFolderAsync(
                "Databases",
                parentId: prodFolder.Id,
                colorHex: null,
                overrides: new SessionOverrides(Tags: ["critical"]));

            var dbSession = new SessionDefinition(
                Id: "s-pg-01",
                FolderId: dbFolder.Id,
                Name: "pg-primary-01",
                Protocol: ProtocolType.Ssh,
                Host: "10.20.0.10",
                Port: 22,
                Overrides: new SessionOverrides(CredentialRef: "vault:pg-key", Tags: ["postgres"]));
            await tree.SaveSessionAsync(dbSession, isNew: true);
            FlushUi();

            SessionTreeNodeViewModel dbNode = Assert.Single(tree.VisibleNodes, n => n.Id == dbSession.Id);
            Assert.Equal("CRITICAL", dbNode.EnvironmentBadgeText);
            Assert.True(dbNode.IsProductionOrCritical);
            Assert.True(dbNode.RequiresProductionGuard);

            // Duplicate, favorite, and verify filter pills
            SessionDefinition copy = await tree.DuplicateSessionAsync(dbSession.Id);
            await tree.ToggleFavoriteAsync(dbSession.Id);
            Assert.Equal(1, tree.FavoriteCount);

            tree.SetFilterMode(SessionTreeFilterMode.Favorites);
            FlushUi();
            Assert.Single(tree.VisibleNodes);
            Assert.Equal(dbSession.Id, tree.VisibleNodes[0].Id);

            // Activate remote session -> records recent and shows informational status notice (no throw)
            tree.SetFilterMode(SessionTreeFilterMode.All);
            await tree.ActivateNodeAsync(dbNode);
            FlushUi();
            Assert.Equal(1, tree.RecentCount);
            Assert.Contains("CRITICAL GUARD", vm.StatusText, StringComparison.Ordinal);
            Assert.Contains("10.20.0.10:22", vm.StatusText, StringComparison.Ordinal);

            // Quick connect local shell -> opens new tab
            int tabsBefore = window.Workspace.Tabs.Count;
            tree.QuickConnectInput = "local";
            Assert.True(tree.TryLaunchQuickConnect());
            FlushUi();
            Assert.Equal(tabsBefore + 1, window.Workspace.Tabs.Count);

            // Delete copy and verify persistence in sessions.yaml
            await tree.DeleteSessionAsync(copy.Id);
            string yaml = await File.ReadAllTextAsync(root.Paths.SessionsFilePath);
            Assert.Contains("pg-primary-01", yaml, StringComparison.Ordinal);
            Assert.Contains("vault:pg-key", yaml, StringComparison.Ordinal);
            Assert.DoesNotContain("password:", yaml, StringComparison.OrdinalIgnoreCase);

            // Reload from repository into a fresh view model
            SessionTreeSnapshot reloaded = await root.SessionRepository.LoadAsync();
            Assert.Equal(2, reloaded.Folders.Count);
            Assert.Single(reloaded.Sessions);
            Assert.True(reloaded.Sessions[0].IsFavorite);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task SessionTree_Virtualized_Projection_And_FuzzySearch_Handle_10000_Sessions_Quickly()
    {
        using AppCompositionRoot root = CreateIsolatedCompositionRoot(out string tempDir);
        var folders = new List<SessionFolder>(50);
        var sessions = new List<SessionDefinition>(10_000);

        for (int f = 0; f < 50; f++)
        {
            bool isProd = f % 10 == 0;
            folders.Add(new SessionFolder(
                Id: $"f-{f}",
                ParentId: null,
                Name: isProd ? $"Prod-Cluster-{f}" : $"Cluster-{f}",
                ColorHex: isProd ? "#D32F2F" : "#3B82F6",
                Overrides: isProd ? new SessionOverrides(Tags: ["prod"]) : null));
        }

        for (int i = 0; i < 10_000; i++)
        {
            sessions.Add(new SessionDefinition(
                Id: $"s-{i}",
                FolderId: $"f-{i % 50}",
                Name: $"svc-node-{i:D5}",
                Protocol: ProtocolType.Ssh,
                Host: $"10.{(i / 256) % 255}.{i % 255}.10",
                Port: 22));
        }

        await root.SessionRepository.SaveAsync(new SessionTreeSnapshot(
            SessionTreeSnapshot.CurrentSchemaVersion,
            folders,
            sessions));

        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            SessionTreeViewModel tree = Assert.IsType<SessionTreeViewModel>(vm.SessionTree);

            await tree.LoadAsync();
            FlushUi();

            Assert.Equal(10_000, tree.TotalSessionCount);
            Assert.Equal(10_051, tree.VisibleNodes.Count);
            Assert.Equal(SessionTreeNodeKind.UserSessionsRoot, tree.VisibleNodes[0].Kind);

            // Warmup & measure fuzzy search
            tree.SearchQuery = "svc-node-09942";
            FlushUi();
            tree.SearchQuery = string.Empty;
            FlushUi();

            var sw = Stopwatch.StartNew();
            tree.SearchQuery = "svc-node-09942";
            FlushUi();
            sw.Stop();

            Assert.Contains(tree.VisibleNodes, n => n.DisplayName == "svc-node-09942");
            Assert.True(sw.ElapsedMilliseconds < 250, $"Expected fast virtualized fuzzy filter, took {sw.ElapsedMilliseconds} ms.");
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }
}
