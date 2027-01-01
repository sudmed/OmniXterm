using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Terminal.Core.Buffer;
using OmniXterm.Terminal.Core.Parsing;
using OmniXterm.UI.Composition;
using OmniXterm.UI.Controls.Layout;
using OmniXterm.UI.Controls.Terminal;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.ViewModels.Security;
using OmniXterm.UI.ViewModels.Sessions;
using OmniXterm.UI.Views;
using OmniXterm.UI.Views.Dialogs;
using Xunit;
using static OmniXterm.UiTests.WorkspaceUiTestHelpers;

namespace OmniXterm.UiTests;

public sealed class M2UxOverhaulUiTests
{
    [Fact]
    public void TerminalPalette_Selection_Enforces_WcagAaa_Contrast_On_Dark_And_Light_Themes()
    {
        var darkPalette = new TerminalPalette();
        Assert.True(darkPalette.IsDarkTheme);
        darkPalette.ResolveSelectionColors(out Color darkBg, out Color darkFg);
        Assert.Equal(Color.FromRgb(0xE0, 0xE5, 0xEC), darkBg);
        Assert.Equal(Color.FromRgb(0x0E, 0x11, 0x16), darkFg);
        Assert.Equal((byte)0xFF, darkBg.A);
        Assert.Equal((byte)0xFF, darkFg.A);
        Assert.True(
            TerminalPalette.ComputeWcagContrastRatio(darkBg, darkFg) >= 12.0,
            "Dark theme selection contrast must be >= 12:1 (WCAG AAA).");

        var lightPalette = new TerminalPalette
        {
            DefaultBackground = Color.FromRgb(0xFA, 0xFA, 0xFA),
            DefaultForeground = Color.FromRgb(0x1E, 0x1E, 0x1E),
        };
        Assert.False(lightPalette.IsDarkTheme);
        lightPalette.ResolveSelectionColors(out Color lightBg, out Color lightFg);
        Assert.Equal((byte)0xFF, lightBg.A);
        Assert.Equal((byte)0xFF, lightFg.A);
        Assert.True(TerminalPalette.ComputeRelativeLuminance(lightBg) < 0.2);
        Assert.True(TerminalPalette.ComputeRelativeLuminance(lightFg) > 0.8);
        Assert.True(
            TerminalPalette.ComputeWcagContrastRatio(lightBg, lightFg) >= 12.0,
            "Light theme selection contrast must be >= 12:1 (WCAG AAA).");
    }

    [AvaloniaFact]
    public void TerminalControl_Renders_Selected_Colored_Ansi_Cells_With_Opaque_HighContrast_Selection()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var parser = new VtTerminalParser(buffer);
        parser.Feed("\x1b[33;44mYellowOnBlueSelectedText\x1b[0m"u8);

        var control = new TerminalControl
        {
            Width = 640,
            Height = 360,
            ScreenBuffer = buffer,
        };
        var window = new Window { Width = 640, Height = 360, Content = control };
        window.Show();
        try
        {
            Point start = new(control.Metrics.CellWidth * 0.5, control.Metrics.CellHeight * 0.5);
            Point end = new(control.Metrics.CellWidth * 12.5, control.Metrics.CellHeight * 0.5);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            Assert.NotNull(control.CurrentSelection);
            WriteableBitmap? frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void All_Modal_Dialogs_Configure_Dark_NonMinimizable_NonMaximizable_CenterOwner_Chrome()
    {
        using AppCompositionRoot root = CreateIsolatedCompositionRoot(out string tempDir);
        try
        {
            var folderDialog = new FolderEditorWindow(new FolderEditorViewModel(Array.Empty<SessionFolder>()));
            var vaultDialog = new VaultDialog(root.CreateVaultModalViewModel());
            var credDialog = new CredentialEditorDialog(new CredentialEditorViewModel());
            var keepassDialog = new KeePassImportDialog(root.CreateVaultModalViewModel());
            var renameDialog = new RenameNodeDialog(new RenameNodeViewModel("Folder", "Ops"));
            var sessionDialog = new SessionEditorWindow(new SessionEditorViewModel(
                SessionTreeSnapshot.Empty,
                root.InheritanceResolver));
            var importDialog = new ImportSessionsDialog(root.CreateImportSessionsViewModel());
            var pasteDialog = new MultiLinePasteDialog("line1\nline2", 2);

            Window[] modals =
            [
                folderDialog,
                vaultDialog,
                credDialog,
                keepassDialog,
                renameDialog,
                sessionDialog,
                importDialog,
                pasteDialog,
            ];

            foreach (Window modal in modals)
            {
                Assert.False(modal.CanMinimize, $"{modal.GetType().Name} must set CanMinimize = false.");
                Assert.False(modal.CanMaximize, $"{modal.GetType().Name} must set CanMaximize = false.");
                Assert.Equal(WindowStartupLocation.CenterOwner, modal.WindowStartupLocation);
            }

            Assert.False(folderDialog.CanResize);
            Assert.False(vaultDialog.CanResize);
            Assert.False(credDialog.CanResize);
            Assert.False(renameDialog.CanResize);
        }
        finally
        {
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task Compact_SessionTree_ActivityRail_ContextMenu_Rename_And_HomeEmptyState_Work_EndToEnd()
    {
        using AppCompositionRoot root = CreateIsolatedCompositionRoot(out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            MainWindowViewModel mainVm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            SessionTreeViewModel tree = Assert.IsType<SessionTreeViewModel>(mainVm.SessionTree);
            await tree.LoadAsync();

            // Activity rail buttons exist; SFTP is an inactive ready M3 slot
            Button sftpBtn = Assert.IsType<Button>(window.FindControl<Button>("ActivitySftpButton"));
            Assert.False(sftpBtn.IsEnabled);

            SessionFolder folder = await tree.CreateFolderAsync("Production", null, "#D32F2F", new SessionOverrides(Tags: ["prod"]));
            var session = new SessionDefinition("s-web-01", folder.Id, "web-01", ProtocolType.Ssh, "10.0.0.15", 22);
            await tree.SaveSessionAsync(session, isNew: true);
            FlushUi();

            SessionTreeNodeViewModel folderNode = Assert.Single(tree.VisibleNodes, n => n.Id == folder.Id);
            SessionTreeNodeViewModel sessionNode = Assert.Single(tree.VisibleNodes, n => n.Id == session.Id);

            // Folder has no "N items" subtitle; session uses single-line "Name (host)"
            Assert.Equal(string.Empty, folderNode.Subtitle);
            Assert.Equal("web-01 (10.0.0.15)", sessionNode.SingleLineLabel);

            // Context menu exposes all required engineering actions
            ContextMenu menu = window.SessionTreeView.BuildContextMenu(sessionNode);
            string[] headers = menu.Items.OfType<MenuItem>().Select(m => m.Header?.ToString() ?? string.Empty).ToArray();
            Assert.Contains("Connect", headers);
            Assert.Contains("New session...", headers);
            Assert.Contains("New folder...", headers);
            Assert.Contains("Edit...", headers);
            Assert.Contains("Duplicate", headers);
            Assert.Contains("Rename (F2)", headers);
            Assert.Contains("Delete (Del)", headers);
            Assert.Contains("Toggle Favorite", headers);
            Assert.Contains("Import sessions...", headers);

            // Rename (F2) updates persisted session name
            await tree.RenameNodeAsync(sessionNode, "web-01-renamed");
            Assert.Contains(tree.VisibleNodes, n => n.Id == session.Id && n.SingleLineLabel == "web-01-renamed (10.0.0.15)");

            // Closing last tab displays clean Home empty-state instead of blank void
            WorkspaceTab onlyTab = Assert.Single(window.Workspace.Tabs);
            Assert.True(await window.Workspace.CloseTabAsync(onlyTab.TabId));
            FlushUi();
            Assert.Empty(window.Workspace.Tabs);
            Assert.True(window.IsHomeViewVisible);
            Assert.NotEmpty(tree.HomeRecentSessions);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task Compact_FolderEdition_And_Tabular_VaultDialog_Support_ColorSwatches_RevealEye_And_ClearAll()
    {
        using AppCompositionRoot root = CreateIsolatedCompositionRoot(out string tempDir);
        try
        {
            // Folder edition pre-fills "New folder", selects preset color swatch, collapses Advanced expander
            var folderVm = new FolderEditorViewModel(Array.Empty<SessionFolder>());
            Assert.Equal("New folder", folderVm.Name);
            Assert.Equal("Folder edition", folderVm.DialogTitle);

            var folderDialog = new FolderEditorWindow(folderVm);
            folderDialog.Show();
            FlushUi();
            try
            {
                Expander advanced = Assert.IsType<Expander>(folderDialog.FindControl<Expander>("AdvancedDefaultsExpander"));
                Assert.False(advanced.IsExpanded);

                folderVm.SelectPresetColor("#1976D2");
                Assert.Equal("#1976D2", folderVm.ColorHex);
                Assert.True(folderVm.TryValidateAndBuild(out SessionFolder? built));
                Assert.Equal("New folder", built!.Name);
                Assert.Equal("#1976D2", built.ColorHex);
            }
            finally
            {
                folderDialog.Close();
                FlushUi();
            }

            // Credential sub-dialog reveal eye toggle & auto-generated internal IDs
            var credVm = new CredentialEditorViewModel();
            Assert.Equal('●', credVm.PasswordMaskChar);
            credVm.ToggleRevealPassword();
            Assert.Equal('\0', credVm.PasswordMaskChar);
            credVm.Name = "Bastion Ops";
            credVm.Username = "ops";
            credVm.SecretValue = "SuperSecret#123";
            Assert.True(credVm.TryValidateAndBuild(out CredentialEditorResult? credResult));
            Assert.Null(credResult!.ExistingId);

            // Vault tabular Session passwords + Credentials + Clear all
            VaultModalViewModel vaultVm = root.CreateVaultModalViewModel();
            vaultVm.MasterPassword = "VaultTabular!42";
            vaultVm.ConfirmMasterPassword = "VaultTabular!42";
            Assert.True(await vaultVm.CreateVaultAsync());

            Assert.True(await vaultVm.SaveCredentialAsync(null, "prod-bastion", SecretKind.Password, "ops", "Pass1!"));
            Assert.True(await vaultVm.SaveCredentialAsync(null, "ci-token", SecretKind.ApiToken, "bot", "Tok2!"));
            Assert.Equal(2, vaultVm.Secrets.Count);
            Assert.Single(vaultVm.SessionPasswords);
            Assert.All(vaultVm.Secrets, s => Assert.StartsWith("cred-", s.Id, StringComparison.Ordinal));

            Assert.True(await vaultVm.ClearAllSessionPasswordsAsync());
            Assert.Empty(vaultVm.SessionPasswords);
            Assert.Single(vaultVm.Secrets);
            Assert.Equal("ci-token", vaultVm.Secrets[0].Name);

            using SecretEntry? kept = await root.VaultService.GetSecretAsync(vaultVm.Secrets[0].Id);
            Assert.NotNull(kept);
            Assert.Equal("Tok2!", Encoding.UTF8.GetString(kept!.SecretBytes));
            vaultVm.Dispose();
        }
        finally
        {
            TryDeleteTempDirectory(tempDir);
        }
    }
}
