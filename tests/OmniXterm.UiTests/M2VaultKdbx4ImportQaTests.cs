using System.Text;
using Avalonia.Headless.XUnit;
using OmniXterm.Contracts.Security;
using OmniXterm.UI.Composition;
using OmniXterm.UI.ViewModels.Security;
using OmniXterm.UI.Views.Dialogs;
using Xunit;
using static OmniXterm.UiTests.WorkspaceUiTestHelpers;

namespace OmniXterm.UiTests;

public sealed class M2VaultKdbx4ImportQaTests
{
    [AvaloniaFact]
    public async Task VaultDialog_Import_Synthetic_Kdbx4_Database_Imports_Secrets_And_Handles_Errors()
    {
        using AppCompositionRoot root = CreateIsolatedCompositionRoot(out string tempDir);
        try
        {
            string kdbxPath = Path.Combine(tempDir, "synthetic-team.kdbx");
            Guid entry1Id = Guid.Parse("11111111-2222-3333-4444-555555555555");
            Guid entry2Id = Guid.Parse("66666666-7777-8888-9999-aaaaaaaaaaaa");
            Guid emptyEntryId = Guid.Parse("bbbbbbbb-cccc-dddd-eeee-ffffffffffff");

            SyntheticKdbx4TestBuilder.WriteDatabase(
                kdbxPath,
                masterPassword: "KdbxMaster!2027",
                entries:
                [
                    new SyntheticKdbxEntry(entry1Id, "Edge Bastion 192.0.2.80", "ops-edge", "EdgeSecret!1"),
                    new SyntheticKdbxEntry(entry2Id, "DB Replica 192.0.2.81", "dba-ro", "ReplicaSecret!2"),
                    new SyntheticKdbxEntry(emptyEntryId, "Empty Note Entry", "nobody", string.Empty),
                ]);

            VaultModalViewModel vaultVm = root.CreateVaultModalViewModel();
            var dialog = new VaultDialog(vaultVm);
            dialog.Show();
            FlushUi();

            try
            {
                vaultVm.MasterPassword = "VaultMaster!77";
                vaultVm.ConfirmMasterPassword = "VaultMaster!77";
                Assert.True(await vaultVm.CreateVaultAsync());

                // Wrong KDBX master password fails cleanly
                vaultVm.KeePassDatabasePath = kdbxPath;
                vaultVm.KeePassMasterPassword = "WrongKdbxPassword!";
                Assert.False(await vaultVm.ImportKeePassAsync());
                Assert.True(vaultVm.HasError);
                Assert.Empty(vaultVm.Secrets);

                // Correct KDBX master password imports 2 populated entries and skips 1 empty entry
                vaultVm.KeePassDatabasePath = kdbxPath;
                vaultVm.KeePassMasterPassword = "KdbxMaster!2027";
                Assert.True(await vaultVm.ImportKeePassAsync());
                FlushUi();

                Assert.False(vaultVm.HasError);
                Assert.Contains("2 KeePass", vaultVm.StatusMessage, StringComparison.Ordinal);
                Assert.Contains("1 skipped", vaultVm.StatusMessage, StringComparison.Ordinal);
                Assert.Equal(2, vaultVm.Secrets.Count);
                Assert.All(vaultVm.Secrets, s => Assert.StartsWith("kdbx-", s.Id, StringComparison.Ordinal));

                string edgeSecretId = vaultVm.Secrets.Single(s => s.Name.Contains("192.0.2.80", StringComparison.Ordinal)).Id;
                string dbSecretId = vaultVm.Secrets.Single(s => s.Name.Contains("192.0.2.81", StringComparison.Ordinal)).Id;

                using SecretEntry? edgeSecret = await root.VaultService.GetSecretAsync(edgeSecretId);
                using SecretEntry? dbSecret = await root.VaultService.GetSecretAsync(dbSecretId);
                Assert.NotNull(edgeSecret);
                Assert.NotNull(dbSecret);
                Assert.Equal("EdgeSecret!1", Encoding.UTF8.GetString(edgeSecret!.SecretBytes));
                Assert.Equal("ReplicaSecret!2", Encoding.UTF8.GetString(dbSecret!.SecretBytes));

                // Attempting KDBX import while vault is locked fails cleanly
                vaultVm.LockVault();
                vaultVm.KeePassDatabasePath = kdbxPath;
                vaultVm.KeePassMasterPassword = "KdbxMaster!2027";
                Assert.False(await vaultVm.ImportKeePassAsync());
                Assert.True(vaultVm.HasError);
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
}
