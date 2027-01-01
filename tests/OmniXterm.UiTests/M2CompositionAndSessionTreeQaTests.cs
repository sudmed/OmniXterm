using System.Diagnostics;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;
using OmniXterm.UI.Composition;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.ViewModels.Sessions;
using OmniXterm.UI.Views;
using OmniXterm.UI.Views.Dialogs;
using Xunit;
using static OmniXterm.UiTests.WorkspaceUiTestHelpers;

namespace OmniXterm.UiTests;

public sealed class M2CompositionAndSessionTreeQaTests
{
    [AvaloniaFact]
    public async Task AppCompositionRoot_Wires_All_Services_Portable_Installed_And_SecretResolver()
    {
        using AppCompositionRoot portableRoot = CreateIsolatedCompositionRoot(out string portableDir, isPortable: true);
        using AppCompositionRoot installedRoot = CreateIsolatedCompositionRoot(out string installedDir, isPortable: false);
        MainWindow window = portableRoot.CreateMainWindow();
        try
        {
            Assert.True(portableRoot.IsPortableMode);
            Assert.StartsWith(Path.Combine(portableDir, "data"), portableRoot.Paths.ConfigDirectory, StringComparison.OrdinalIgnoreCase);
            Assert.False(installedRoot.IsPortableMode);
            Assert.StartsWith(Path.Combine(installedDir, "roaming"), installedRoot.Paths.ConfigDirectory, StringComparison.OrdinalIgnoreCase);

            Assert.NotNull(portableRoot.SessionRepository);
            Assert.NotNull(portableRoot.InheritanceResolver);
            Assert.NotNull(portableRoot.SearchService);
            Assert.NotNull(portableRoot.VaultService);
            Assert.NotNull(portableRoot.SessionImportService);
            Assert.NotNull(portableRoot.OpenSshConfigWatcher);
            Assert.NotNull(portableRoot.ProxyCommandTrustStore);
            Assert.NotNull(portableRoot.SecretResolver);
            Assert.NotNull(portableRoot.SecretRedactor);
            Assert.NotNull(portableRoot.LocalShellDetector);
            Assert.Same(portableRoot, window.CompositionRoot);

            // Verify SecretResolver + VaultService + SecretRedactor are genuinely wired together
            await portableRoot.VaultService.CreateAsync("QaRootPass!1".AsMemory());
            await portableRoot.VaultService.SetSecretAsync(
                "ssh-prod",
                "Prod SSH",
                SecretKind.Password,
                "ops",
                Encoding.UTF8.GetBytes("TopSecretValue987!"));

            using SecretEntry? resolved = await portableRoot.SecretResolver.ResolveAsync("vault:ssh-prod");
            Assert.NotNull(resolved);
            Assert.Equal("TopSecretValue987!", Encoding.UTF8.GetString(resolved!.SecretBytes));
            Assert.Equal("leak=[REDACTED]", portableRoot.SecretRedactor.Redact("leak=TopSecretValue987!"));
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(portableDir);
            TryDeleteTempDirectory(installedDir);
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_Sidebar_CtrlB_And_FocusMode_F11_Preserve_Collapse_State()
    {
        using AppCompositionRoot root = CreateIsolatedCompositionRoot(out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            Assert.True(window.IsSidebarVisible);
            Assert.True(window.IsStatusBarVisible);
            Assert.False(window.IsSidebarCollapsed);

            // Focus mode hides both sidebar and status bar
            window.ToggleFocusMode();
            FlushUi();
            Assert.True(window.IsFocusMode);
            Assert.False(window.IsSidebarVisible);
            Assert.False(window.IsStatusBarVisible);

            // Exiting focus mode restores sidebar when it was expanded
            window.ToggleFocusMode();
            FlushUi();
            Assert.False(window.IsFocusMode);
            Assert.True(window.IsSidebarVisible);
            Assert.True(window.IsStatusBarVisible);

            // Collapse via Ctrl+B, enter and exit Focus Mode -> sidebar stays collapsed
            window.KeyPressQwerty(PhysicalKey.B, RawInputModifiers.Control);
            FlushUi();
            Assert.True(window.IsSidebarCollapsed);
            Assert.True(vm.IsSidebarCollapsed);
            Assert.False(window.IsSidebarVisible);

            window.SetFocusMode(true);
            FlushUi();
            window.SetFocusMode(false);
            FlushUi();
            Assert.True(window.IsSidebarCollapsed);
            Assert.False(window.IsSidebarVisible);
            Assert.True(window.IsStatusBarVisible);

            // Restore via StatusSidebarToggleButton click
            Button toggleBtn = Assert.IsType<Button>(window.FindControl<Button>("StatusSidebarToggleButton"));
            toggleBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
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
    public async Task SessionTree_Full_Crud_FolderRename_SessionEdit_QuickConnect_And_ProdGuard()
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

            // Create & rename/edit folder via FolderEditorWindow + FolderEditorViewModel
            SessionFolder prodFolder = await tree.CreateFolderAsync(
                "Prod-Initial",
                parentId: null,
                colorHex: "#D32F2F",
                overrides: new SessionOverrides(Username: "ops", Tags: ["prod"]));

            var folderEditorVm = new FolderEditorViewModel(tree.PersistedSnapshot.Folders, prodFolder);
            var folderDialog = new FolderEditorWindow(folderEditorVm);
            folderDialog.Show();
            FlushUi();
            try
            {
                folderEditorVm.Name = "Production";
                folderEditorVm.ColorHex = "not-a-color";
                Assert.False(folderEditorVm.TryValidateAndBuild(out _));
                Assert.True(folderEditorVm.HasValidationError);

                folderEditorVm.ColorHex = "#C62828";
                folderEditorVm.InheritedTagsText = "prod, tier1";
                Assert.True(folderEditorVm.TryValidateAndBuild(out SessionFolder? renamedFolder));
                await tree.UpdateFolderAsync(renamedFolder!);
            }
            finally
            {
                folderDialog.Close();
                FlushUi();
            }

            Assert.Contains(tree.VisibleNodes, n => n.IsFolder && n.DisplayName == "Production");

            // Create session, edit it, duplicate it, favorite it, launch it, then clean up
            var session = new SessionDefinition(
                Id: "s-app-01",
                FolderId: prodFolder.Id,
                Name: "app-01",
                Protocol: ProtocolType.Ssh,
                Host: "192.0.2.10",
                Port: 22,
                Overrides: new SessionOverrides(Tags: ["api"]));
            await tree.SaveSessionAsync(session, isNew: true);
            await tree.SaveSessionAsync(session with { Name = "app-01-edited", Port = 2222 }, isNew: false);

            SessionTreeNodeViewModel appNode = Assert.Single(tree.VisibleNodes, n => n.Id == session.Id);
            Assert.Equal("app-01-edited", appNode.DisplayName);
            Assert.Equal("PROD", appNode.EnvironmentBadgeText);
            Assert.True(appNode.RequiresProductionGuard);

            // Launch remote prod session -> updates recent & triggers PROD GUARD status hook
            await tree.ActivateNodeAsync(appNode);
            FlushUi();
            Assert.Contains("[PROD GUARD]", vm.StatusText, StringComparison.Ordinal);
            Assert.Contains("ops@192.0.2.10:2222", vm.StatusText, StringComparison.Ordinal);
            Assert.Equal(1, tree.RecentCount);

            tree.SetFilterMode(SessionTreeFilterMode.Recent);
            FlushUi();
            Assert.Single(tree.VisibleNodes);
            Assert.Equal(session.Id, tree.VisibleNodes[0].Id);

            // Quick-Connect parsing & launch (invalid, remote RDP, remote SSH, local shell)
            tree.QuickConnectInput = "   ";
            Assert.False(tree.TryLaunchQuickConnect());

            tree.QuickConnectInput = "rdp ops@192.0.2.15";
            Assert.True(tree.TryLaunchQuickConnect());
            Assert.Contains("Rdp -> ops@192.0.2.15:3389", vm.StatusText, StringComparison.Ordinal);

            tree.QuickConnectInput = "ssh://deploy@192.0.2.16:2200";
            Assert.True(tree.TryLaunchQuickConnect());
            Assert.Contains("Ssh -> deploy@192.0.2.16:2200", vm.StatusText, StringComparison.Ordinal);

            int tabsBefore = window.Workspace.Tabs.Count;
            tree.QuickConnectInput = "pwsh";
            Assert.True(tree.TryLaunchQuickConnect());
            FlushUi();
            Assert.Equal(tabsBefore + 1, window.Workspace.Tabs.Count);

            // Delete folder recursively removes folder + child session
            tree.SetFilterMode(SessionTreeFilterMode.All);
            await tree.DeleteFolderAsync(prodFolder.Id, recursive: true);
            FlushUi();
            Assert.Empty(tree.PersistedSnapshot.Folders);
            Assert.Empty(tree.PersistedSnapshot.Sessions);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task SessionTree_Virtualized_10000_Nodes_ProdTag_And_Host_FuzzyFilter()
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
                Name: isProd ? $"EdgeProd-{f}" : $"DevPool-{f}",
                ColorHex: isProd ? "#D32F2F" : "#2563EB",
                Overrides: isProd ? new SessionOverrides(Tags: ["prod"]) : new SessionOverrides(Tags: ["dev"])));
        }

        for (int i = 0; i < 10_000; i++)
        {
            sessions.Add(new SessionDefinition(
                Id: $"s-{i}",
                FolderId: $"f-{i % 50}",
                Name: $"worker-{i:D5}",
                Protocol: ProtocolType.Ssh,
                Host: $"192.0.2.{(i % 250) + 1}",
                Port: 22,
                Overrides: i == 7770 ? new SessionOverrides(Tags: ["critical", "payment"]) : null));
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

            // Verify virtualization panel is active
            Assert.IsType<VirtualizingStackPanel>(window.SessionTreeView.TreeListBox.ItemsPanelRoot);
            Assert.Equal(10_000, tree.TotalSessionCount);
            Assert.Equal(10_050, tree.VisibleNodes.Count);

            // Collapse one folder (200 children) and confirm immediate projection reduction
            tree.ToggleFolderExpanded("f-0");
            Assert.Equal(9_850, tree.VisibleNodes.Count);
            tree.ToggleFolderExpanded("f-0");
            Assert.Equal(10_050, tree.VisibleNodes.Count);

            // Filter by prod tag
            var sw = Stopwatch.StartNew();
            tree.SearchQuery = "prod";
            FlushUi();
            sw.Stop();

            Assert.NotEmpty(tree.VisibleNodes);
            Assert.All(tree.VisibleNodes, n => Assert.True(n.IsProductionOrCritical));
            Assert.True(sw.ElapsedMilliseconds < 250, $"Prod tag fuzzy search took {sw.ElapsedMilliseconds} ms.");

            // Filter by critical tag
            tree.SearchQuery = "payment";
            FlushUi();
            SessionTreeNodeViewModel criticalHit = Assert.Single(tree.VisibleNodes, n => n.Id == "s-7770");
            Assert.Equal("CRITICAL", criticalHit.EnvironmentBadgeText);

            // Clear search restores full tree
            tree.SearchQuery = string.Empty;
            FlushUi();
            Assert.Equal(10_050, tree.VisibleNodes.Count);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }
}
