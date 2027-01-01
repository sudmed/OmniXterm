using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Import;
using OmniXterm.UI.Composition;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.ViewModels.Security;
using OmniXterm.UI.ViewModels.Sessions;
using OmniXterm.UI.Views;
using OmniXterm.UI.Views.Dialogs;
using Xunit;
using static OmniXterm.UiTests.M2OpenSshAndCompiledBindingsQaTests;
using static OmniXterm.UiTests.WorkspaceUiTestHelpers;

namespace OmniXterm.UiTests;

public sealed class M2ImportAndVaultLifecycleQaTests
{
    [AvaloniaFact]
    public async Task ImportSessions_Fixtures_Mxt_PuttyCp1251_Rdp_Persist_And_Surface_Sanitization_Warnings()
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

            ImportSessionsViewModel importVm = root.CreateImportSessionsViewModel();
            Assert.Contains("MXT Sessions (*.mxtsessions)", importVm.AvailableFormats);
            Assert.Equal("MXT Sessions (*.mxtsessions)", MxtSessionsImporter.ImporterFormatName);

            string fixturesDir = Path.Combine(LocateRepoRoot(), "tests", "fixtures", "import");
            var dialog = new ImportSessionsDialog(importVm);
            dialog.Show();
            FlushUi();

            try
            {
                ListBox warningsList = Assert.IsType<ListBox>(dialog.FindControl<ListBox>("ImportWarningsListBox"));

                // 1. Clean-room MXT fixture -> folders, sessions, stripped autocommand warning
                importVm.FilePath = Path.Combine(fixturesDir, "sample.mxtsessions");
                Assert.True(await importVm.PreviewFileAsync());
                FlushUi();
                Assert.True(importVm.HasWarnings);
                Assert.Equal(importVm.Warnings.Count, warningsList.ItemCount);
                Assert.Contains(importVm.Warnings, w => w.Message.Contains("command", StringComparison.OrdinalIgnoreCase));
                Assert.Equal(2, await tree.MergeImportedResultAsync(importVm.LastImportResult!));

                // 2. PuTTY CP1251 REGEDIT4 fixture -> decoded name, stripped RemoteCommand warning
                importVm.FilePath = Path.Combine(fixturesDir, "putty-cp1251-regedit4.reg");
                Assert.True(await importVm.PreviewFileAsync());
                FlushUi();
                Assert.True(importVm.HasWarnings);
                Assert.Contains(importVm.Warnings, w => w.Message.Contains("RemoteCommand", StringComparison.OrdinalIgnoreCase)
                    || w.Message.Contains("command", StringComparison.OrdinalIgnoreCase));
                Assert.Equal(1, await tree.MergeImportedResultAsync(importVm.LastImportResult!));

                // 3. Windows RDP fixture -> stripped password 51 & alternate shell warnings
                importVm.FilePath = Path.Combine(fixturesDir, "sample.rdp");
                Assert.True(await importVm.PreviewFileAsync());
                FlushUi();
                Assert.True(importVm.HasWarnings);
                Assert.Contains(importVm.Warnings, w => w.Message.Contains("password", StringComparison.OrdinalIgnoreCase));
                Assert.Contains(importVm.Warnings, w => w.Message.Contains("shell", StringComparison.OrdinalIgnoreCase));
                Assert.Equal(1, await tree.MergeImportedResultAsync(importVm.LastImportResult!));

                // 4. Invalid/missing file error state
                importVm.FilePath = Path.Combine(tempDir, "does-not-exist.mxtsessions");
                Assert.False(await importVm.PreviewFileAsync());
                Assert.True(importVm.HasError);
                Assert.False(importVm.HasPreviewResult);
            }
            finally
            {
                dialog.Close();
                FlushUi();
            }

            FlushUi();
            Assert.Contains(tree.VisibleNodes, n => n.DisplayName == "web-01");
            Assert.Contains(tree.VisibleNodes, n => n.DisplayName == "db-01");
            Assert.Contains(tree.VisibleNodes, n => n.DisplayName == "Сервер 01");
            Assert.Contains(tree.VisibleNodes, n => n.Session?.Protocol == ProtocolType.Rdp && n.Session.Host == "192.0.2.40");

            SessionTreeSnapshot persisted = await root.SessionRepository.LoadAsync();
            Assert.Equal(4, persisted.Sessions.Count);
            string yaml = await File.ReadAllTextAsync(root.Paths.SessionsFilePath);
            Assert.DoesNotContain("01000000DEADBEEF", yaml, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("uptime; uname -a", yaml, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("show running-config", yaml, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task SessionEditor_Inherited_Defaults_VaultPicker_And_NonSecret_Guard()
    {
        using AppCompositionRoot root = CreateIsolatedCompositionRoot(out string tempDir);
        try
        {
            await root.VaultService.CreateAsync("VaultEditorPass!1".AsMemory());
            await root.VaultService.SetSecretAsync(
                "prod-ssh",
                "Prod SSH",
                SecretKind.Password,
                "ops",
                Encoding.UTF8.GetBytes("Secret123"));
            IReadOnlyList<SecretMetadata> vaultSecrets = await root.VaultService.ListSecretsAsync();

            var parentFolder = new SessionFolder(
                Id: "f-prod",
                ParentId: null,
                Name: "Production",
                ColorHex: "#D32F2F",
                Overrides: new SessionOverrides(
                    Username: "infra-ops",
                    CredentialRef: "vault:prod-ssh",
                    ThemeName: "FluentDark",
                    Tags: ["prod"]));
            var snapshot = new SessionTreeSnapshot(
                SessionTreeSnapshot.CurrentSchemaVersion,
                [parentFolder],
                Array.Empty<SessionDefinition>());

            var editorVm = new SessionEditorViewModel(
                snapshot,
                root.InheritanceResolver,
                existing: null,
                defaultFolderId: parentFolder.Id,
                vaultSecrets: vaultSecrets);
            var dialog = new SessionEditorWindow(editorVm);
            dialog.Show();
            FlushUi();

            try
            {
                Assert.True(editorVm.HasVaultRefs);
                Assert.Contains("vault:prod-ssh", editorVm.AvailableVaultRefs);
                Assert.True(editorVm.IsProductionGuardActive);
                Assert.Contains("infra-ops", editorVm.EffectiveSummary, StringComparison.Ordinal);

                editorVm.Name = "edge-gw-01";
                editorVm.Host = "192.0.2.70";
                editorVm.PortText = "22";

                // Reject plaintext and unsupported schemes
                foreach (string badRef in new[] { "PlaintextPassword!", "http:bad", "raw:secret", "vault:" })
                {
                    editorVm.CredentialRef = badRef;
                    Assert.False(editorVm.TryValidateAndBuild(out _), $"Expected '{badRef}' to be rejected.");
                    Assert.True(editorVm.HasValidationError);
                }

                // Accept all 4 opaque contract schemes
                foreach (string validRef in new[] { "vault:prod-ssh", "wincred:omni-edge", "keepass:entry-1", "cli:op:item" })
                {
                    editorVm.CredentialRef = validRef;
                    Assert.True(editorVm.TryValidateAndBuild(out SessionDefinition? built), $"Expected '{validRef}' to be accepted.");
                    Assert.Equal(validRef, built!.Overrides?.CredentialRef);
                }

                // Vault picker populates CredentialRef
                editorVm.CredentialRef = string.Empty;
                editorVm.SelectedVaultRef = "vault:prod-ssh";
                Assert.Equal("vault:prod-ssh", editorVm.CredentialRef);
            }
            finally
            {
                dialog.Close();
                FlushUi();
            }
        }
        finally
        {
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task VaultDialog_FullLifecycle_Syncs_SessionTree_Status_And_Purges_Backups_On_Rotation()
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
            Assert.Equal("Vault: Setup", tree.VaultStatusLabel);

            VaultModalViewModel vaultVm = root.CreateVaultModalViewModel();
            var dialog = new VaultDialog(vaultVm);
            dialog.Show();
            FlushUi();

            try
            {
                // Mismatched confirmation rejected
                vaultVm.MasterPassword = "FirstMaster!11";
                vaultVm.ConfirmMasterPassword = "Different!22";
                Assert.False(await vaultVm.CreateVaultAsync());
                Assert.True(vaultVm.HasError);

                // Create vault -> SessionTree reflects Unlocked status live
                vaultVm.MasterPassword = "FirstMaster!11";
                vaultVm.ConfirmMasterPassword = "FirstMaster!11";
                Assert.True(await vaultVm.CreateVaultAsync());
                FlushUi();
                Assert.Equal("Vault: Unlocked", tree.VaultStatusLabel);

                // Store multiple secret kinds so rolling .bak* files are produced
                vaultVm.SecretId = "api-token";
                vaultVm.SecretName = "Staging API Token";
                vaultVm.SecretKind = SecretKind.ApiToken;
                vaultVm.SecretUsername = "ci-bot";
                vaultVm.SecretValue = "tok_test_192_0_2_alpha";
                Assert.True(await vaultVm.SaveSecretAsync());

                vaultVm.SecretId = "temp-pass";
                vaultVm.SecretName = "Temporary Password";
                vaultVm.SecretKind = SecretKind.Password;
                vaultVm.SecretValue = "TempSecret#99";
                Assert.True(await vaultVm.SaveSecretAsync());
                Assert.Equal(2, vaultVm.Secrets.Count);
                Assert.NotEmpty(Directory.GetFiles(root.Paths.ConfigDirectory, "vault.oxv.bak*"));

                // Delete one secret
                vaultVm.SelectedSecret = vaultVm.Secrets.First(s => s.Id == "temp-pass");
                Assert.True(await vaultVm.DeleteSelectedSecretAsync());
                Assert.Single(vaultVm.Secrets);

                // Lock -> SessionTree reflects Locked status live
                vaultVm.LockVault();
                FlushUi();
                Assert.Equal("Vault: Locked", tree.VaultStatusLabel);
                Assert.Empty(vaultVm.Secrets);

                // Wrong password fails; correct password unlocks
                vaultVm.MasterPassword = "InvalidMaster!";
                Assert.False(await vaultVm.UnlockVaultAsync());
                Assert.True(vaultVm.HasError);

                vaultVm.MasterPassword = "FirstMaster!11";
                Assert.True(await vaultVm.UnlockVaultAsync());
                FlushUi();
                Assert.Equal("Vault: Unlocked", tree.VaultStatusLabel);

                // Rotate master password -> wrong current rejected, valid rotation purges all .bak* files
                vaultVm.CurrentPasswordForRotate = "WrongCurrent!";
                vaultVm.NewPasswordForRotate = "RotatedMaster!99";
                vaultVm.ConfirmNewPasswordForRotate = "RotatedMaster!99";
                Assert.False(await vaultVm.RotateMasterPasswordAsync());
                Assert.True(vaultVm.HasError);

                vaultVm.CurrentPasswordForRotate = "FirstMaster!11";
                vaultVm.NewPasswordForRotate = "RotatedMaster!99";
                vaultVm.ConfirmNewPasswordForRotate = "RotatedMaster!99";
                Assert.True(await vaultVm.RotateMasterPasswordAsync());
                FlushUi();
                Assert.Empty(Directory.GetFiles(root.Paths.ConfigDirectory, "vault.oxv.bak*"));

                // Lock, verify old fails, new unlocks & decrypts retained secret
                vaultVm.LockVault();
                vaultVm.MasterPassword = "FirstMaster!11";
                Assert.False(await vaultVm.UnlockVaultAsync());

                vaultVm.MasterPassword = "RotatedMaster!99";
                Assert.True(await vaultVm.UnlockVaultAsync());
                using SecretEntry? entry = await root.VaultService.GetSecretAsync("api-token");
                Assert.NotNull(entry);
                Assert.Equal("tok_test_192_0_2_alpha", Encoding.UTF8.GetString(entry!.SecretBytes));
            }
            finally
            {
                dialog.Close();
                FlushUi();
            }
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }
}
