using System.Text;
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
using static OmniXterm.UiTests.WorkspaceUiTestHelpers;

namespace OmniXterm.UiTests;

public sealed class SessionEditorImportAndVaultUiTests
{
    [AvaloniaFact]
    public void SessionEditor_Rejects_Plaintext_CredentialRef_And_Shows_Inherited_Folder_Defaults()
    {
        using AppCompositionRoot root = CreateIsolatedCompositionRoot(out string tempDir);
        try
        {
            var prodFolder = new SessionFolder(
                Id: "f-prod",
                ParentId: null,
                Name: "Production",
                ColorHex: "#D32F2F",
                Overrides: new SessionOverrides(
                    Username: "deploy-ops",
                    CredentialRef: "vault:prod-default",
                    ThemeName: "FluentDark",
                    Tags: ["prod"]));
            var snapshot = new SessionTreeSnapshot(
                SessionTreeSnapshot.CurrentSchemaVersion,
                [prodFolder],
                Array.Empty<SessionDefinition>());

            var vm = new SessionEditorViewModel(
                snapshot,
                root.InheritanceResolver,
                existing: null,
                defaultFolderId: prodFolder.Id);

            var dialog = new SessionEditorWindow(vm);
            dialog.Show();
            FlushUi();

            try
            {
                Assert.True(vm.IsProductionGuardActive);
                Assert.Contains("deploy-ops", vm.EffectiveSummary, StringComparison.Ordinal);
                Assert.Contains("vault:prod-default", vm.EffectiveSummary, StringComparison.Ordinal);

                // Plaintext password in CredentialRef MUST be rejected
                vm.Name = "prod-web-01";
                vm.Host = "10.0.1.15";
                vm.PortText = "22";
                vm.CredentialRef = "SuperSecretPlaintext123!";
                Assert.False(vm.TryValidateAndBuild(out SessionDefinition? rejected));
                Assert.Null(rejected);
                Assert.True(vm.HasValidationError);
                Assert.Contains("vault:", vm.ValidationError, StringComparison.Ordinal);

                // Opaque vault reference succeeds
                vm.CredentialRef = "vault:web-01-key";
                vm.TagsText = "nginx";
                Assert.True(vm.TryValidateAndBuild(out SessionDefinition? built));
                Assert.NotNull(built);
                Assert.Equal("vault:web-01-key", built!.Overrides?.CredentialRef);
                Assert.Equal(prodFolder.Id, built.FolderId);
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
    public async Task ImportSessionsDialog_Uses_Neutral_Mxt_Label_Surfaces_Warnings_And_Saves_To_Tree()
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
            Assert.Contains(MxtSessionsImporter.ImporterFormatName, importVm.AvailableFormats);
            Assert.Equal("MXT Sessions (*.mxtsessions)", MxtSessionsImporter.ImporterFormatName);

            var dialog = new ImportSessionsDialog(importVm);
            dialog.Show();
            FlushUi();

            try
            {
                const string mxtPayload = """
                    [Bookmarks]
                    SubRep=Ops\Web
                    ImgNum=42
                    web-01=#109#0%10.10.0.15%22%ops%%-1%-1%%%%%0%0%0%%%-1%0%0%0%%1080%%0%0%1#Consolas%10#0#0#whoami#0
                    [Passwords]
                    ops@10.10.0.15=PlaintextLeakedPassword
                    """;

                await using var ms = new MemoryStream(Encoding.UTF8.GetBytes(mxtPayload));
                bool ok = await importVm.PreviewStreamAsync(ms, "export.mxtsessions");
                FlushUi();

                Assert.True(ok);
                Assert.True(importVm.HasPreviewResult);
                Assert.NotNull(importVm.LastImportResult);
                Assert.True(importVm.HasWarnings);
                Assert.Contains(importVm.Warnings, w => w.Message.Contains("password", StringComparison.OrdinalIgnoreCase));
                Assert.Contains(importVm.Warnings, w => w.Message.Contains("command", StringComparison.OrdinalIgnoreCase));

                int count = await tree.MergeImportedResultAsync(importVm.LastImportResult!);
                FlushUi();
                Assert.Equal(1, count);
                Assert.Contains(tree.VisibleNodes, n => n.DisplayName == "web-01");

                // Confirm zero plaintext password persisted to sessions.yaml
                string yaml = await File.ReadAllTextAsync(root.Paths.SessionsFilePath);
                Assert.DoesNotContain("PlaintextLeakedPassword", yaml, StringComparison.Ordinal);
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

    [AvaloniaFact]
    public async Task VaultDialog_Create_StoreSecret_Lock_Unlock_And_RotateMasterPassword_Purges_Backups()
    {
        using AppCompositionRoot root = CreateIsolatedCompositionRoot(out string tempDir);
        try
        {
            VaultModalViewModel vaultVm = root.CreateVaultModalViewModel();
            var dialog = new VaultDialog(vaultVm);
            dialog.Show();
            FlushUi();

            try
            {
                Assert.True(vaultVm.IsCreateMode);
                Assert.False(vaultVm.IsUnlocked);

                // Create vault
                vaultVm.MasterPassword = "OldMasterPassword!42";
                vaultVm.ConfirmMasterPassword = "OldMasterPassword!42";
                Assert.True(await vaultVm.CreateVaultAsync());
                FlushUi();

                Assert.True(vaultVm.VaultExists);
                Assert.True(vaultVm.IsUnlocked);
                Assert.Empty(vaultVm.MasterPassword);

                // Store secret (creates backup .bak1 on subsequent save)
                vaultVm.SecretId = "db-prod";
                vaultVm.SecretName = "Prod DB";
                vaultVm.SecretUsername = "postgres";
                vaultVm.SecretValue = "DbSecretValue#1";
                Assert.True(await vaultVm.SaveSecretAsync());
                Assert.Empty(vaultVm.SecretValue);
                Assert.Single(vaultVm.Secrets);

                vaultVm.SecretId = "temp-key";
                vaultVm.SecretName = "Temp Key";
                vaultVm.SecretValue = "TemporaryToken#2";
                Assert.True(await vaultVm.SaveSecretAsync());
                Assert.Equal(2, vaultVm.Secrets.Count);
                Assert.True(File.Exists(root.Paths.VaultFilePath + ".bak1"));

                // Delete temp secret
                vaultVm.SelectedSecret = vaultVm.Secrets.First(s => s.Id == "temp-key");
                Assert.True(await vaultVm.DeleteSelectedSecretAsync());
                Assert.Single(vaultVm.Secrets);

                // Lock vault
                vaultVm.LockVault();
                FlushUi();
                Assert.False(vaultVm.IsUnlocked);
                Assert.True(vaultVm.IsLockedMode);
                Assert.Empty(vaultVm.Secrets);

                // Wrong password rejected
                vaultVm.MasterPassword = "WrongPassword!";
                Assert.False(await vaultVm.UnlockVaultAsync());
                Assert.False(vaultVm.IsUnlocked);
                Assert.True(vaultVm.HasError);

                // Correct password unlocks
                vaultVm.MasterPassword = "OldMasterPassword!42";
                Assert.True(await vaultVm.UnlockVaultAsync());
                Assert.True(vaultVm.IsUnlocked);
                Assert.Single(vaultVm.Secrets);

                // Rotate master password -> purges all .bak* files
                vaultVm.CurrentPasswordForRotate = "OldMasterPassword!42";
                vaultVm.NewPasswordForRotate = "NewMasterPassword!99";
                vaultVm.ConfirmNewPasswordForRotate = "NewMasterPassword!99";
                Assert.True(await vaultVm.RotateMasterPasswordAsync());
                FlushUi();

                string[] remainingBackups = Directory.GetFiles(root.Paths.ConfigDirectory, "vault.oxv.bak*");
                Assert.Empty(remainingBackups);

                // Verify old password fails and new password decrypts existing secret
                vaultVm.LockVault();
                vaultVm.MasterPassword = "OldMasterPassword!42";
                Assert.False(await vaultVm.UnlockVaultAsync());

                vaultVm.MasterPassword = "NewMasterPassword!99";
                Assert.True(await vaultVm.UnlockVaultAsync());
                using SecretEntry? secret = await root.VaultService.GetSecretAsync("db-prod");
                Assert.NotNull(secret);
                Assert.Equal("DbSecretValue#1", Encoding.UTF8.GetString(secret!.SecretBytes));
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
    public async Task VaultDialog_External_Lock_Clears_Secrets_And_SensitiveInputs_Immediately()
    {
        using AppCompositionRoot root = CreateIsolatedCompositionRoot(out string tempDir);
        try
        {
            VaultModalViewModel vaultVm = root.CreateVaultModalViewModel();
            var dialog = new VaultDialog(vaultVm);
            dialog.Show();
            FlushUi();

            try
            {
                vaultVm.MasterPassword = "ExternalLockTest!1";
                vaultVm.ConfirmMasterPassword = "ExternalLockTest!1";
                Assert.True(await vaultVm.CreateVaultAsync());

                vaultVm.SecretId = "api-key";
                vaultVm.SecretName = "API Key";
                vaultVm.SecretValue = "SensitiveSecret#99";
                Assert.True(await vaultVm.SaveSecretAsync());
                Assert.Single(vaultVm.Secrets);

                // Populate sensitive input fields prior to external lock
                vaultVm.SecretValue = "InProgressTypingSecret";
                vaultVm.NewPasswordForRotate = "PendingRotationPassword";
                vaultVm.KeePassMasterPassword = "PendingKeePassPassword";

                // Simulate external lock (e.g., Windows session lock or idle timeout)
                root.VaultService.Lock();
                FlushUi();

                Assert.False(vaultVm.IsUnlocked);
                Assert.True(vaultVm.IsLockedMode);
                Assert.Empty(vaultVm.Secrets);
                Assert.Empty(vaultVm.SecretValue);
                Assert.Empty(vaultVm.NewPasswordForRotate);
                Assert.Empty(vaultVm.KeePassMasterPassword);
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
    public void FolderEditor_Excludes_Self_And_All_Descendants_From_Parent_Choices()
    {
        var folders = new List<SessionFolder>
        {
            new("f-root", null, "Root"),
            new("f-child", "f-root", "Child"),
            new("f-grandchild", "f-child", "Grandchild"),
            new("f-sibling", null, "Sibling"),
        };

        var vm = new FolderEditorViewModel(folders, existing: folders[0]);
        Assert.Contains(vm.AvailableParents, static p => p.Id is null);
        Assert.Contains(vm.AvailableParents, static p => p.Id == "f-sibling");
        Assert.DoesNotContain(vm.AvailableParents, static p => p.Id == "f-root");
        Assert.DoesNotContain(vm.AvailableParents, static p => p.Id == "f-child");
        Assert.DoesNotContain(vm.AvailableParents, static p => p.Id == "f-grandchild");

        // Even if SelectedParent is forcibly set to a descendant, validation rejects the cycle
        vm.SelectedParent = new FolderChoice("f-grandchild", "Grandchild");
        Assert.False(vm.TryValidateAndBuild(out SessionFolder? built));
        Assert.Null(built);
        Assert.True(vm.HasValidationError);
    }
}
