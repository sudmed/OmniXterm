using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using OmniXterm.Contracts.Protocols;
using OmniXterm.UI.Composition;
using OmniXterm.UI.ViewModels.Protocols;
using OmniXterm.UI.Views;
using OmniXterm.UI.Views.Dialogs;
using Xunit;
using static OmniXterm.UiTests.WorkspaceUiTestHelpers;

namespace OmniXterm.UiTests;

public sealed class M302SshKeyManagerAndAgentQaUiTests
{
    [AvaloniaFact]
    public async Task MainWindow_Opens_KeyManagerDialog_From_Activity_And_Status_Buttons_Generates_Inspects_Converts_And_Syncs_VaultAgent()
    {
        string tempDir = CreateIsolatedTempDir();
        using var root = CreateIsolatedRoot(tempDir);
        await root.VaultService.CreateAsync("QaUiMaster#M302!".AsMemory());

        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            SshKeyManagerDialog dialog = await OpenKeyManagerViaButtonAsync(window, "ActivityKeysButton");
            try
            {
                SshKeyManagerViewModel vm = Assert.IsType<SshKeyManagerViewModel>(dialog.ViewModel);
                await VerifyGenerateAndVaultSaveAsync(vm);
                VerifyInspectConvertAndWrongPassphrase(vm);
                await VerifyEcdsaAndVaultLockAsync(root, vm);
            }
            finally
            {
                dialog.Close();
                FlushUi();
            }

            SshKeyManagerDialog secondDialog = await OpenKeyManagerViaButtonAsync(window, "StatusKeysButton");
            try
            {
                Assert.NotNull(secondDialog.ViewModel);
            }
            finally
            {
                secondDialog.Close();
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
    public async Task MainWindow_KeyManagerDialog_Handles_LockedVault_And_MalformedInput_Without_Exceptions()
    {
        string tempDir = CreateIsolatedTempDir();
        using var root = CreateIsolatedRoot(tempDir);

        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            SshKeyManagerDialog dialog = await OpenKeyManagerViaButtonAsync(window, "ActivityKeysButton");
            try
            {
                SshKeyManagerViewModel vm = Assert.IsType<SshKeyManagerViewModel>(dialog.ViewModel);
                Assert.False(vm.IsVaultUnlocked);

                vm.SelectedAlgorithm = SshKeyAlgorithm.Rsa2048;
                vm.GenerateOutputFormat = SshKeyFormat.OpenSsh;
                vm.GenerateKeyPair();
                FlushUi();

                Assert.True(vm.HasGeneratedKey);
                Assert.False(vm.CanSaveGeneratedToVault);

                await vm.SaveGeneratedKeyToVaultAsync();
                FlushUi();
                Assert.True(vm.HasError);

                vm.InputPrivateKeyText = "-----BEGIN GARBAGE KEY-----\nnot-valid\n-----END GARBAGE KEY-----";
                vm.InspectInputKey();
                FlushUi();
                Assert.True(vm.HasError);

                vm.ConvertInputKey();
                FlushUi();
                Assert.True(vm.HasError);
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
    public async Task AgentSignConfirmDialog_Displays_TargetHost_And_Fingerprint_And_Supports_Approve_And_Deny()
    {
        string tempDir = CreateIsolatedTempDir();
        using var root = CreateIsolatedRoot(tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            var req = new SshAgentSignRequest(new byte[] { 1, 2, 3, 4 }, new byte[] { 5, 6, 7, 8 }, 0, "192.0.2.55", true);
            const string expectedFingerprint = "SHA256:QA112233445566778899AABBCCDDEEFF00112233445";
            var vm = new AgentSignConfirmViewModel(req, expectedFingerprint);

            Assert.Contains("192.0.2.55", vm.HostSummary, StringComparison.Ordinal);
            Assert.Contains(expectedFingerprint, vm.KeyFingerprint, StringComparison.Ordinal);

            Assert.True(await ShowAndCloseConfirmDialogAsync(window, vm, approve: true));
            Assert.False(await ShowAndCloseConfirmDialogAsync(window, vm, approve: false));
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task SshKeyManager_ProtectSavedPrivateKeyFile_Applies_UserOnly_Ntfs_Acl_On_Windows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string tempDir = CreateIsolatedTempDir();
        using var root = CreateIsolatedRoot(tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            SshKeyManagerDialog dialog = await OpenKeyManagerViaButtonAsync(window, "ActivityKeysButton");
            try
            {
                SshKeyManagerViewModel vm = Assert.IsType<SshKeyManagerViewModel>(dialog.ViewModel);
                vm.SelectedAlgorithm = SshKeyAlgorithm.Ed25519;
                vm.GenerateKeyPair();
                FlushUi();

                string savedPath = Path.Combine(tempDir, "id_ed25519_acl");
                await File.WriteAllTextAsync(savedPath, vm.GeneratedPrivateKey);
                vm.ProtectSavedPrivateKeyFile(savedPath);

                FileSecurity sec = new FileInfo(savedPath).GetAccessControl();
                Assert.True(sec.AreAccessRulesProtected, "Saved private key file MUST disable inherited NTFS ACLs.");
                AuthorizationRuleCollection rules = sec.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));
                SecurityIdentifier? currentSid = WindowsIdentity.GetCurrent().User;
                Assert.NotNull(currentSid);
                FileSystemAccessRule rule = Assert.Single(rules.Cast<FileSystemAccessRule>());
                Assert.Equal(currentSid, rule.IdentityReference);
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

    private static async Task VerifyGenerateAndVaultSaveAsync(SshKeyManagerViewModel vm)
    {
        vm.SelectedAlgorithm = SshKeyAlgorithm.Ed25519;
        vm.GenerateOutputFormat = SshKeyFormat.OpenSsh;
        vm.KeyComment = "qa-ui@192.0.2.10";
        vm.GeneratePassphrase = "ui-key-pass";
        vm.VaultKeyName = "QA UI Ed25519";
        vm.GenerateKeyPair();
        FlushUi();

        Assert.False(vm.HasError);
        Assert.True(vm.HasGeneratedKey);
        Assert.True(vm.CanSaveGeneratedToVault);
        Assert.StartsWith("SHA256:", vm.GeneratedFingerprint, StringComparison.Ordinal);
        Assert.StartsWith("ssh-ed25519 ", vm.GeneratedPublicKey, StringComparison.Ordinal);
        Assert.Contains("BEGIN OPENSSH PRIVATE KEY", vm.GeneratedPrivateKey, StringComparison.Ordinal);

        await vm.SaveGeneratedKeyToVaultAsync();
        FlushUi();
        Assert.False(vm.HasError);
        Assert.Contains(vm.AgentIdentities, id => id.Sha256Fingerprint == vm.GeneratedFingerprint);
    }

    private static void VerifyInspectConvertAndWrongPassphrase(SshKeyManagerViewModel vm)
    {
        vm.InputPrivateKeyText = vm.GeneratedPrivateKey;
        vm.InputPassphrase = "ui-key-pass";
        vm.InspectInputKey();
        FlushUi();
        Assert.False(vm.HasError);
        Assert.Equal(vm.GeneratedFingerprint, vm.InspectedFingerprint);

        vm.TargetConvertFormat = SshKeyFormat.Pkcs8Pem;
        vm.OutputPassphrase = "p8-ui-pass";
        vm.ConvertInputKey();
        FlushUi();
        Assert.False(vm.HasError);
        Assert.Contains("BEGIN ENCRYPTED PRIVATE KEY", vm.ConvertedPrivateKey, StringComparison.Ordinal);

        vm.InputPrivateKeyText = vm.ConvertedPrivateKey;
        vm.InputPassphrase = "p8-ui-pass";
        vm.TargetConvertFormat = SshKeyFormat.PuttyPpkV3;
        vm.OutputPassphrase = string.Empty;
        vm.ConvertInputKey();
        FlushUi();
        Assert.Contains("PuTTY-User-Key-File-3: ssh-ed25519", vm.ConvertedPrivateKey, StringComparison.Ordinal);
        Assert.Equal(vm.GeneratedFingerprint, vm.InspectedFingerprint);

        vm.InputPrivateKeyText = vm.GeneratedPrivateKey;
        vm.InputPassphrase = "wrong-passphrase";
        vm.ConvertInputKey();
        FlushUi();
        Assert.True(vm.HasError);
    }

    private static async Task VerifyEcdsaAndVaultLockAsync(AppCompositionRoot root, SshKeyManagerViewModel vm)
    {
        vm.SelectedAlgorithm = SshKeyAlgorithm.EcdsaP384;
        vm.GenerateOutputFormat = SshKeyFormat.OpenSsh;
        vm.GeneratePassphrase = string.Empty;
        vm.GenerateKeyPair();
        FlushUi();

        Assert.False(vm.HasError);
        Assert.StartsWith("ecdsa-sha2-nistp384 ", vm.GeneratedPublicKey, StringComparison.Ordinal);

        root.VaultService.Lock();
        await vm.RefreshAgentIdentitiesAsync();
        FlushUi();

        Assert.False(vm.IsVaultUnlocked);
        Assert.False(vm.CanSaveGeneratedToVault);
        Assert.DoesNotContain(vm.AgentIdentities, id => id.SourceLabel.Contains("Vault", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<bool> ShowAndCloseConfirmDialogAsync(
        MainWindow window,
        AgentSignConfirmViewModel vm,
        bool approve)
    {
        var dialog = new AgentSignConfirmDialog(vm);
        Task<bool> dialogTask = dialog.ShowDialog<bool>(window);
        FlushUi();
        dialog.Close(approve);
        FlushUi();
        return await dialogTask.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static async Task<SshKeyManagerDialog> OpenKeyManagerViaButtonAsync(MainWindow window, string buttonName)
    {
        Button btn = Assert.IsType<Button>(window.FindControl<Button>(buttonName));
        btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 4_000)
        {
            FlushUi();
            SshKeyManagerDialog? match = window.OwnedWindows.OfType<SshKeyManagerDialog>().FirstOrDefault(w => w.IsVisible);
            if (match is not null)
            {
                return match;
            }

            await Task.Delay(15);
        }

        throw new TimeoutException($"Timed out waiting for SshKeyManagerDialog from {buttonName}.");
    }

    private static AppCompositionRoot CreateIsolatedRoot(string tempDir) => new(new AppCompositionOptions
    {
        BaseDirectory = tempDir,
        RoamingAppDataDirectory = Path.Combine(tempDir, "roaming"),
        LocalAppDataDirectory = Path.Combine(tempDir, "local"),
        OpenSshConfigPath = Path.Combine(tempDir, "empty-ssh-config"),
        EnableSystemLockMonitor = false,
        EnableOpenSshWatcher = false,
        InitializeScrollbackSecurity = false,
        AutoStartLocalShell = false,
        VaultArgon2MemoryKiB = 8_192,
        VaultArgon2Iterations = 1,
        VaultArgon2Parallelism = 1,
        PageantTransport = new UnavailablePageantTransport(),
    });

    private static string CreateIsolatedTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), $"oxt-ui-m302-qa-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "portable.marker"), string.Empty);
        return path;
    }

    private sealed class UnavailablePageantTransport : IPageantTransport
    {
        public bool IsAvailable => false;
        public Task<byte[]> SendRequestAsync(ReadOnlyMemory<byte> requestPayload, CancellationToken ct = default) =>
            throw new InvalidOperationException("Pageant unavailable in headless UI test.");
    }
}
