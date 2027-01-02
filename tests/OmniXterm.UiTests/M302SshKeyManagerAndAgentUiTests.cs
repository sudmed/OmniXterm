using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;
using OmniXterm.UI.Composition;
using OmniXterm.UI.ViewModels.Protocols;
using OmniXterm.UI.ViewModels.Sessions;
using OmniXterm.UI.Views;
using OmniXterm.UI.Views.Dialogs;
using Xunit;
using static OmniXterm.UiTests.WorkspaceUiTestHelpers;

namespace OmniXterm.UiTests;

public sealed class M302SshKeyManagerAndAgentUiTests
{
    [AvaloniaFact]
    public async Task SshKeyManagerDialog_Generates_Converts_SavesToVault_And_Lists_Agent_Identities()
    {
        string tempDir = CreateIsolatedTempDir();
        using var root = new AppCompositionRoot(new AppCompositionOptions
        {
            BaseDirectory = tempDir,
            RoamingAppDataDirectory = Path.Combine(tempDir, "roaming"),
            LocalAppDataDirectory = Path.Combine(tempDir, "local"),
            EnableSystemLockMonitor = false,
            EnableOpenSshWatcher = false,
            InitializeScrollbackSecurity = false,
            AutoStartLocalShell = false,
            VaultArgon2MemoryKiB = 16_384,
            VaultArgon2Iterations = 2,
            VaultArgon2Parallelism = 1,
            PageantTransport = new UnavailablePageantTransport(),
        });

        try
        {
            await root.VaultService.CreateAsync("UiTestMaster!123".AsMemory());

            SshKeyManagerViewModel vm = root.CreateSshKeyManagerViewModel();
            var dialog = new SshKeyManagerDialog(vm);
            dialog.Show();
            FlushUi();

            try
            {
                // Generate Ed25519 key
                vm.SelectedAlgorithm = SshKeyAlgorithm.Ed25519;
                vm.GenerateOutputFormat = SshKeyFormat.OpenSsh;
                vm.KeyComment = "ui-test@omnixterm";
                vm.VaultKeyName = "UI Test Ed25519";
                vm.GenerateKeyPair();
                FlushUi();

                Assert.True(vm.HasGeneratedKey);
                Assert.StartsWith("SHA256:", vm.GeneratedFingerprint, StringComparison.Ordinal);
                Assert.StartsWith("ssh-ed25519 ", vm.GeneratedPublicKey, StringComparison.Ordinal);
                Assert.Contains("BEGIN OPENSSH PRIVATE KEY", vm.GeneratedPrivateKey, StringComparison.Ordinal);

                // Save generated key to Vault & Built-in Agent
                await vm.SaveGeneratedKeyToVaultAsync();
                FlushUi();
                Assert.False(vm.HasError);
                Assert.Contains(vm.AgentIdentities, id => id.Sha256Fingerprint == vm.GeneratedFingerprint);

                // Convert generated OpenSSH key -> PuTTY PPK v3
                vm.InputPrivateKeyText = vm.GeneratedPrivateKey;
                vm.TargetConvertFormat = SshKeyFormat.PuttyPpkV3;
                vm.ConvertInputKey();
                FlushUi();

                Assert.True(vm.HasConvertedKey);
                Assert.Contains("PuTTY-User-Key-File-3: ssh-ed25519", vm.ConvertedPrivateKey, StringComparison.Ordinal);
                Assert.Equal(vm.GeneratedFingerprint, vm.InspectedFingerprint);

                // Verify forwarding confirmation toggle syncs with bridge & built-in vault agent.
                vm.RequireForwardingConfirmation = false;
                Assert.False(root.SshAgentBridge.RequireForwardingConfirmation);
                Assert.False(root.BuiltInVaultSshAgent.RequireForwardingConfirmation);

                // Verify NTFS ACL protector is invoked when saving a private key file.
                string dummyKeyPath = Path.Combine(tempDir, "saved_key.pem");
                File.WriteAllText(dummyKeyPath, vm.GeneratedPrivateKey);
                vm.ProtectSavedPrivateKeyFile(dummyKeyPath);
            }
            finally
            {
                dialog.Close();
                FlushUi();
            }

            // Locking vault from a background thread after dialog/VM disposal must not throw.
            await Task.Run(() => root.VaultService.Lock());
            FlushUi();
        }
        finally
        {
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_Exposes_Keys_EntryPoints_And_SessionEditor_Saves_Agent_Options()
    {
        string tempDir = CreateIsolatedTempDir();
        using var root = new AppCompositionRoot(new AppCompositionOptions
        {
            BaseDirectory = tempDir,
            RoamingAppDataDirectory = Path.Combine(tempDir, "roaming"),
            LocalAppDataDirectory = Path.Combine(tempDir, "local"),
            EnableSystemLockMonitor = false,
            EnableOpenSshWatcher = false,
            InitializeScrollbackSecurity = false,
            AutoStartLocalShell = false,
            PageantTransport = new UnavailablePageantTransport(),
        });

        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            Assert.NotNull(window.FindControl<Button>("ActivityKeysButton"));
            Assert.NotNull(window.FindControl<Button>("StatusKeysButton"));

            var editorVm = new SessionEditorViewModel(
                SessionTreeSnapshot.Empty,
                root.InheritanceResolver)
            {
                Name = "agent-host",
                Protocol = ProtocolType.Ssh,
                Host = "bastion.example.internal",
                PortText = "22",
                UseSshAgent = true,
                ForwardSshAgent = true,
            };

            Assert.True(editorVm.TryValidateAndBuild(out SessionDefinition? built));
            Assert.NotNull(built);
            Assert.NotNull(built!.ProtocolOptions);
            Assert.Equal("true", built.ProtocolOptions![ProtocolOptionKeys.UseAgent]);
            Assert.Equal("true", built.ProtocolOptions[ProtocolOptionKeys.ForwardAgent]);

            // Reloading existing session restores checkboxes.
            var reloadVm = new SessionEditorViewModel(
                SessionTreeSnapshot.Empty,
                root.InheritanceResolver,
                existing: built);
            Assert.True(reloadVm.UseSshAgent);
            Assert.True(reloadVm.ForwardSshAgent);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    private sealed class UnavailablePageantTransport : IPageantTransport
    {
        public bool IsAvailable => false;
        public Task<byte[]> SendRequestAsync(ReadOnlyMemory<byte> requestPayload, CancellationToken ct = default) =>
            throw new InvalidOperationException("Pageant unavailable in headless UI test.");
    }

    private static string CreateIsolatedTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), $"oxt-ui-m302-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}
