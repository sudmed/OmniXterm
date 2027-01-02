using System.Diagnostics;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using OmniXterm.Contracts.Protocols;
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

public sealed class M301SshTransportQaUiTests
{
    [AvaloniaFact]
    public async Task OpenSshConfig_Entry_Launches_Live_Ssh_Tab_With_JumpChain_ProxyCommand_And_Zero_MatchExec()
    {
        var factory = new ScriptedSshTransportFactory();
        string tempDir = Path.Combine(Path.GetTempPath(), $"ox-m301-qa-sshcfg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        File.WriteAllText(Path.Combine(tempDir, "portable.marker"), string.Empty);

        string canaryFile = Path.Combine(tempDir, "match-exec-should-not-exist.txt");
        string sshConfigPath = Path.Combine(tempDir, "ssh_config");
        await File.WriteAllTextAsync(sshConfigPath, $"""
            Match exec "cmd /c echo pwned > {canaryFile}"
                User evil

            Host bastion-qa
                HostName 192.0.2.10
                Port 2223
                User jumpops

            Host app-via-jump
                HostName 192.0.2.20
                Port 2200
                User deploy
                ProxyJump bastion-qa
                ProxyCommand ssh -W %h:%p bastion-qa
            """);

        using var root = new AppCompositionRoot(new AppCompositionOptions
        {
            BaseDirectory = tempDir,
            RoamingAppDataDirectory = Path.Combine(tempDir, "roaming"),
            LocalAppDataDirectory = Path.Combine(tempDir, "local"),
            OpenSshConfigPath = sshConfigPath,
            EnableSystemLockMonitor = false,
            EnableOpenSshWatcher = true,
            InitializeScrollbackSecurity = false,
            AutoStartLocalShell = false,
            SshTransportFactory = factory,
            VaultArgon2MemoryKiB = 8_192,
            VaultArgon2Iterations = 1,
            VaultArgon2Parallelism = 1,
        });

        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();
            await root.StartBackgroundServicesAsync();

            MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            SessionTreeViewModel tree = Assert.IsType<SessionTreeViewModel>(vm.SessionTree);

            Assert.True(await WaitUntilAsync(() => tree.VisibleNodes.Any(n => n.DisplayName == "app-via-jump")));
            Assert.False(File.Exists(canaryFile), "OpenSSH Match exec must NEVER be executed.");

            SessionTreeNodeViewModel sshNode = Assert.Single(tree.VisibleNodes, n => n.DisplayName == "app-via-jump");
            Assert.True(sshNode.IsReadOnly);

            int tabsBefore = window.Workspace.Tabs.Count;
            await tree.ActivateNodeAsync(sshNode);

            ScriptedSshTransport transport = await factory.WaitForStartedTransportAsync(0, TimeSpan.FromSeconds(5));
            FlushUi();

            Assert.Equal(tabsBefore + 1, window.Workspace.Tabs.Count);
            Assert.NotNull(transport.ConnectedOptions);
            Assert.Equal("192.0.2.20", transport.ConnectedOptions!.Host);
            Assert.Equal(2200, transport.ConnectedOptions.Port);
            Assert.Equal("deploy", transport.ConnectedOptions.Username);
            Assert.Equal("ssh -W %h:%p bastion-qa", transport.ConnectedOptions.ProxyCommand);
            Assert.NotNull(transport.ConnectedOptions.JumpChain);
            Assert.Single(transport.ConnectedOptions.JumpChain!);
            Assert.Equal("192.0.2.10", transport.ConnectedOptions.JumpChain![0].Host);
            Assert.Equal(2223, transport.ConnectedOptions.JumpChain[0].Port);
            Assert.Equal("jumpops", transport.ConnectedOptions.JumpChain[0].Username);

            // Emit live SSH output and assert no M2 placeholder text appears in TerminalControl buffer.
            transport.EmitOutput("OpenSSH-Config-Live-Shell-Ready\r\n");
            await Task.Delay(60);
            FlushUi();

            var host = window.Workspace.ActiveTerminalHost;
            Assert.NotNull(host);
            string screen = ReadScreenBufferText(host!);
            Assert.Contains("OpenSSH-Config-Live-Shell-Ready", screen, StringComparison.Ordinal);
            Assert.DoesNotContain("M3", screen, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("not yet implemented", screen, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("placeholder", screen, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task QuickConnect_DefaultPort_And_CustomPort_Open_Live_Ssh_Terminal_Tabs()
    {
        var factory = new ScriptedSshTransportFactory();
        using AppCompositionRoot root = CreateIsolatedRoot(factory, out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            SessionTreeViewModel tree = Assert.IsType<SessionTreeViewModel>(vm.SessionTree);
            await tree.LoadAsync();

            // user@host without explicit port -> defaults to port 22
            tree.QuickConnectInput = "netops@192.0.2.41";
            Assert.True(tree.TryLaunchQuickConnect());

            ScriptedSshTransport t1 = await factory.WaitForStartedTransportAsync(0, TimeSpan.FromSeconds(5));
            FlushUi();
            Assert.Equal("192.0.2.41", t1.ConnectedOptions!.Host);
            Assert.Equal(22, t1.ConnectedOptions.Port);
            Assert.Equal("netops", t1.ConnectedOptions.Username);

            // user@host:port -> uses explicit port
            tree.QuickConnectInput = "secops@192.0.2.42:2222";
            Assert.True(tree.TryLaunchQuickConnect());

            ScriptedSshTransport t2 = await factory.WaitForStartedTransportAsync(1, TimeSpan.FromSeconds(5));
            FlushUi();
            Assert.Equal("192.0.2.42", t2.ConnectedOptions!.Host);
            Assert.Equal(2222, t2.ConnectedOptions.Port);
            Assert.Equal("secops", t2.ConnectedOptions.Username);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_Wires_Tofu_Mitm_AuthVaultSave_And_ProxyCommand_Modals_EndToEnd()
    {
        HostKeyDecision? observedTofuDecision = null;
        HostKeyDecision? observedMitmDecision = null;
        string? observedPassword = null;
        bool? observedProxyConsent = null;

        var factory = new ScriptedSshTransportFactory(async (transport, options, hostKeyVerifier, interactivePrompt, proxyConsent) =>
        {
            // 1. TOFU challenge -> expect HostKeyVerificationDialog (AcceptAndSave)
            observedTofuDecision = await hostKeyVerifier(new HostKeyChallenge(
                options.Host,
                options.Port,
                "ssh-ed25519",
                "SHA256:TOFU111122223333444455556666777788889999AAA",
                IsKeyMismatch: false,
                ExpectedFingerprint: null));

            // 2. MITM mismatch challenge -> expect HostKeyVerificationDialog (hard block -> Reject)
            observedMitmDecision = await hostKeyVerifier(new HostKeyChallenge(
                options.Host,
                options.Port,
                "ssh-ed25519",
                "SHA256:EVIL999988887777666655554444333322221111BBB",
                IsKeyMismatch: true,
                ExpectedFingerprint: "SHA256:GOOD111122223333444455556666777788889999AAA"));

            // 3. Interactive password prompt with Vault unlocked -> Save password to Vault
            observedPassword = await interactivePrompt(
                "SSH Authentication",
                $"Password for {options.Username}@{options.Host}:",
                false);

            // 4. ProxyCommand SHA-256 consent callback
            Assert.NotNull(proxyConsent);
            observedProxyConsent = await proxyConsent!(new SshProxyCommandConsentChallenge(
                "ncat --proxy 192.0.2.1:8080 %h %p",
                "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789",
                options.Host));
        });

        using AppCompositionRoot root = CreateIsolatedRoot(factory, out string tempDir);
        // Unlock vault before launching SSH so "Save password to Vault" is enabled and persists.
        await root.VaultService.CreateAsync("TestMaster#M301!Pass".AsMemory());
        Assert.True(root.VaultService.IsUnlocked);

        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            SessionTreeViewModel tree = Assert.IsType<SessionTreeViewModel>(vm.SessionTree);
            await tree.LoadAsync();

            var sshSession = new SessionDefinition(
                Id: "s-modal-e2e",
                FolderId: null,
                Name: "modal-target",
                Protocol: ProtocolType.Ssh,
                Host: "192.0.2.99",
                Port: 2222,
                Overrides: new SessionOverrides(Username: "ops"));
            await tree.SaveSessionAsync(sshSession, isNew: true);
            FlushUi();

            SessionTreeNodeViewModel node = Assert.Single(tree.VisibleNodes, n => n.Id == sshSession.Id);
            Task activateTask = tree.ActivateNodeAsync(node);

            // Step 1: Wait for TOFU HostKeyVerificationDialog and click Accept & Save
            HostKeyVerificationDialog tofuDialog = await WaitForOwnedDialogAsync<HostKeyVerificationDialog>(window);
            Assert.NotNull(tofuDialog.ViewModel);
            Assert.False(tofuDialog.ViewModel!.IsKeyMismatch);
            Assert.True(tofuDialog.ViewModel.CanAccept);
            Assert.True(tofuDialog.Width <= 620, "Host key dialog should remain a compact desktop modal.");
            tofuDialog.Close(HostKeyDecision.AcceptAndSave);
            FlushUi();

            // Step 2: Wait for MITM HostKeyVerificationDialog and verify hard block
            HostKeyVerificationDialog mitmDialog = await WaitForOwnedDialogAsync<HostKeyVerificationDialog>(window);
            Assert.NotNull(mitmDialog.ViewModel);
            Assert.True(mitmDialog.ViewModel!.IsKeyMismatch);
            Assert.False(mitmDialog.ViewModel.CanAccept);
            List<Button> mitmButtons = mitmDialog.GetVisualDescendants().OfType<Button>().ToList();
            Assert.DoesNotContain(
                mitmButtons,
                b => b.IsVisible && b.IsEffectivelyEnabled
                    && (b.Content?.ToString()?.Contains("Accept", StringComparison.OrdinalIgnoreCase) == true
                        || b.Content?.ToString()?.Contains("Trust", StringComparison.OrdinalIgnoreCase) == true));
            mitmDialog.Close(HostKeyDecision.Reject);
            FlushUi();

            // Step 3: Wait for SshAuthPromptDialog, enter password + SaveToVault = true
            SshAuthPromptDialog authDialog = await WaitForOwnedDialogAsync<SshAuthPromptDialog>(window);
            Assert.NotNull(authDialog.ViewModel);
            Assert.True(authDialog.ViewModel!.CanSaveToVault);
            Assert.Equal('•', authDialog.ViewModel.PasswordMaskChar);
            authDialog.ViewModel.Response = "ModalEnteredSecret#42";
            authDialog.ViewModel.SaveToVault = true;
            authDialog.Close(authDialog.ViewModel.BuildResult());
            FlushUi();

            // Step 4: Wait for ProxyCommandConsentDialog, verify SHA-256 and approve
            ProxyCommandConsentDialog pcDialog = await WaitForOwnedDialogAsync<ProxyCommandConsentDialog>(window);
            Assert.NotNull(pcDialog.ViewModel);
            Assert.Equal("ncat --proxy 192.0.2.1:8080 %h %p", pcDialog.ViewModel!.CommandTemplate);
            Assert.Equal("abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789", pcDialog.ViewModel.Sha256Hash);
            pcDialog.Close(true);
            FlushUi();

            await activateTask.WaitAsync(TimeSpan.FromSeconds(5));
            _ = await factory.WaitForStartedTransportAsync(0, TimeSpan.FromSeconds(5));
            FlushUi();

            Assert.Equal(HostKeyDecision.AcceptAndSave, observedTofuDecision);
            Assert.Equal(HostKeyDecision.Reject, observedMitmDecision);
            Assert.Equal("ModalEnteredSecret#42", observedPassword);
            Assert.True(observedProxyConsent);

            // Verify password was saved into the unlocked Vault.
            IReadOnlyList<SecretMetadata> secrets = await root.VaultService.ListSecretsAsync();
            Assert.NotEmpty(secrets);
            using SecretEntry? stored = await root.VaultService.GetSecretAsync(secrets[0].Id);
            Assert.NotNull(stored);
            Assert.Equal("ModalEnteredSecret#42", Encoding.UTF8.GetString(stored!.SecretBytes));
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_Ssh_VaultSave_Uses_Distinct_SecretIds_Per_Username_On_Same_HostPort()
    {
        var factory = new ScriptedSshTransportFactory(async (_, options, _, interactivePrompt, _) =>
        {
            _ = await interactivePrompt(
                "SSH Authentication",
                $"Password for {options.Username}@{options.Host}:",
                false);
        });

        using AppCompositionRoot root = CreateIsolatedRoot(factory, out string tempDir);
        await root.VaultService.CreateAsync("TestMaster#M301!Users".AsMemory());
        Assert.True(root.VaultService.IsUnlocked);

        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            SessionTreeViewModel tree = Assert.IsType<SessionTreeViewModel>(vm.SessionTree);
            await tree.LoadAsync();

            var aliceSession = new SessionDefinition(
                Id: "s-vault-alice",
                FolderId: null,
                Name: "shared-host-alice",
                Protocol: ProtocolType.Ssh,
                Host: "192.0.2.77",
                Port: 2222,
                Overrides: new SessionOverrides(Username: "alice"));
            var bobSession = new SessionDefinition(
                Id: "s-vault-bob",
                FolderId: null,
                Name: "shared-host-bob",
                Protocol: ProtocolType.Ssh,
                Host: "192.0.2.77",
                Port: 2222,
                Overrides: new SessionOverrides(Username: "bob"));

            await tree.SaveSessionAsync(aliceSession, isNew: true);
            await tree.SaveSessionAsync(bobSession, isNew: true);
            FlushUi();

            SessionTreeNodeViewModel aliceNode = Assert.Single(tree.VisibleNodes, n => n.Id == aliceSession.Id);
            Task aliceTask = tree.ActivateNodeAsync(aliceNode);
            SshAuthPromptDialog aliceDialog = await WaitForOwnedDialogAsync<SshAuthPromptDialog>(window);
            Assert.NotNull(aliceDialog.ViewModel);
            aliceDialog.ViewModel!.Response = "AlicePassword#1";
            aliceDialog.ViewModel.SaveToVault = true;
            aliceDialog.Close(aliceDialog.ViewModel.BuildResult());
            FlushUi();
            await aliceTask.WaitAsync(TimeSpan.FromSeconds(5));
            _ = await factory.WaitForStartedTransportAsync(0, TimeSpan.FromSeconds(5));

            SessionTreeNodeViewModel bobNode = Assert.Single(tree.VisibleNodes, n => n.Id == bobSession.Id);
            Task bobTask = tree.ActivateNodeAsync(bobNode);
            SshAuthPromptDialog bobDialog = await WaitForOwnedDialogAsync<SshAuthPromptDialog>(window);
            Assert.NotNull(bobDialog.ViewModel);
            bobDialog.ViewModel!.Response = "BobPassword#2";
            bobDialog.ViewModel.SaveToVault = true;
            bobDialog.Close(bobDialog.ViewModel.BuildResult());
            FlushUi();
            await bobTask.WaitAsync(TimeSpan.FromSeconds(5));
            _ = await factory.WaitForStartedTransportAsync(1, TimeSpan.FromSeconds(5));

            IReadOnlyList<SecretMetadata> secrets = await root.VaultService.ListSecretsAsync();
            Assert.Equal(2, secrets.Count);
            Assert.NotEqual(secrets[0].Id, secrets[1].Id);

            SecretMetadata aliceMeta = Assert.Single(secrets, s => s.Username == "alice");
            SecretMetadata bobMeta = Assert.Single(secrets, s => s.Username == "bob");
            Assert.Contains("alice", aliceMeta.Id, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("bob", bobMeta.Id, StringComparison.OrdinalIgnoreCase);

            using SecretEntry? aliceEntry = await root.VaultService.GetSecretAsync(aliceMeta.Id);
            using SecretEntry? bobEntry = await root.VaultService.GetSecretAsync(bobMeta.Id);
            Assert.Equal("AlicePassword#1", Encoding.UTF8.GetString(aliceEntry!.SecretBytes));
            Assert.Equal("BobPassword#2", Encoding.UTF8.GetString(bobEntry!.SecretBytes));
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    private static AppCompositionRoot CreateIsolatedRoot(ISshTransportFactory sshFactory, out string tempDir)
    {
        tempDir = Path.Combine(Path.GetTempPath(), $"ox-m301-qa-ui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        File.WriteAllText(Path.Combine(tempDir, "portable.marker"), string.Empty);

        return new AppCompositionRoot(new AppCompositionOptions
        {
            BaseDirectory = tempDir,
            RoamingAppDataDirectory = Path.Combine(tempDir, "roaming"),
            LocalAppDataDirectory = Path.Combine(tempDir, "local"),
            OpenSshConfigPath = Path.Combine(tempDir, "empty-ssh-config"),
            EnableSystemLockMonitor = false,
            EnableOpenSshWatcher = false,
            InitializeScrollbackSecurity = false,
            AutoStartLocalShell = false,
            SshTransportFactory = sshFactory,
            VaultArgon2MemoryKiB = 8_192,
            VaultArgon2Iterations = 1,
            VaultArgon2Parallelism = 1,
        });
    }

    private static async Task<TDialog> WaitForOwnedDialogAsync<TDialog>(MainWindow owner, int timeoutMs = 4_000)
        where TDialog : Window
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            FlushUi();
            TDialog? match = owner.OwnedWindows.OfType<TDialog>().FirstOrDefault(w => w.IsVisible);
            if (match is not null)
            {
                return match;
            }

            await Task.Delay(15);
        }

        throw new TimeoutException($"Timed out waiting for owned dialog of type {typeof(TDialog).Name}.");
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> predicate, int timeoutMs = 2_500)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            FlushUi();
            if (predicate())
            {
                return true;
            }

            await Task.Delay(30);
        }

        FlushUi();
        return predicate();
    }

    private static string ReadScreenBufferText(UI.Controls.Terminal.TerminalHostView host)
    {
        var sb = new StringBuilder();
        var buf = host.SessionController.ScreenBuffer;
        for (int r = 0; r < buf.Rows; r++)
        {
            ReadOnlySpan<Contracts.Terminal.TerminalCell> row = buf.GetViewportRowSpan(r);
            for (int c = 0; c < row.Length; c++)
            {
                char ch = (char)row[c].Rune;
                sb.Append(ch == '\0' ? ' ' : ch);
            }

            sb.AppendLine();
        }

        return sb.ToString();
    }

    private sealed class ScriptedSshTransportFactory : ISshTransportFactory
    {
        private readonly Func<
            ScriptedSshTransport,
            SshConnectionOptions,
            Func<HostKeyChallenge, Task<HostKeyDecision>>,
            Func<string, string, bool, Task<string?>>,
            Func<SshProxyCommandConsentChallenge, Task<bool>>?,
            Task>? _onConnect;

        private readonly object _gate = new();
        private readonly List<ScriptedSshTransport> _created = [];

        public ScriptedSshTransportFactory(
            Func<
                ScriptedSshTransport,
                SshConnectionOptions,
                Func<HostKeyChallenge, Task<HostKeyDecision>>,
                Func<string, string, bool, Task<string?>>,
                Func<SshProxyCommandConsentChallenge, Task<bool>>?,
                Task>? onConnect = null)
        {
            _onConnect = onConnect;
        }

        public ISshTransport Create(Func<SshProxyCommandConsentChallenge, Task<bool>>? proxyCommandConsentCallback = null)
        {
            var transport = new ScriptedSshTransport(proxyCommandConsentCallback, _onConnect);
            lock (_gate)
            {
                _created.Add(transport);
            }

            return transport;
        }

        public async Task<ScriptedSshTransport> WaitForStartedTransportAsync(int index, TimeSpan timeout)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                FlushUi();
                ScriptedSshTransport? candidate = null;
                lock (_gate)
                {
                    if (index < _created.Count)
                    {
                        candidate = _created[index];
                    }
                }

                if (candidate is not null && candidate.StartedTask.IsCompleted)
                {
                    return candidate;
                }

                await Task.Delay(15);
            }

            throw new TimeoutException($"Timed out waiting for ScriptedSshTransport[{index}] to start.");
        }
    }

    private sealed class ScriptedSshTransport : ISshTransport
    {
        private readonly Func<SshProxyCommandConsentChallenge, Task<bool>>? _proxyConsent;
        private readonly Func<
            ScriptedSshTransport,
            SshConnectionOptions,
            Func<HostKeyChallenge, Task<HostKeyDecision>>,
            Func<string, string, bool, Task<string?>>,
            Func<SshProxyCommandConsentChallenge, Task<bool>>?,
            Task>? _onConnect;

        private readonly TaskCompletionSource<bool> _startedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ScriptedSshTransport(
            Func<SshProxyCommandConsentChallenge, Task<bool>>? proxyConsent,
            Func<
                ScriptedSshTransport,
                SshConnectionOptions,
                Func<HostKeyChallenge, Task<HostKeyDecision>>,
                Func<string, string, bool, Task<string?>>,
                Func<SshProxyCommandConsentChallenge, Task<bool>>?,
                Task>? onConnect)
        {
            _proxyConsent = proxyConsent;
            _onConnect = onConnect;
        }

        public string SessionId { get; } = $"scripted-ssh-{Guid.NewGuid():N}";
        public bool IsConnected { get; private set; }
        public bool IsRunning { get; private set; }
        public int? ProcessId => null;
        public int? ExitCode => null;
        public SshConnectionOptions? ConnectedOptions { get; private set; }
        public Task StartedTask => _startedTcs.Task;

        public event Action<ReadOnlyMemory<byte>>? DataReceived;
        public event Action<int>? Exited;
        public event Action<bool, string?>? ConnectionStateChanged;

        public async Task ConnectAsync(
            SshConnectionOptions options,
            Func<HostKeyChallenge, Task<HostKeyDecision>> hostKeyVerifier,
            Func<string, string, bool, Task<string?>> interactivePrompt,
            CancellationToken ct = default)
        {
            ConnectedOptions = options;
            if (_onConnect is not null)
            {
                await _onConnect(this, options, hostKeyVerifier, interactivePrompt, _proxyConsent);
            }

            IsConnected = true;
            ConnectionStateChanged?.Invoke(true, null);
        }

        public Task StartAsync(int columns, int rows, CancellationToken ct = default)
        {
            IsRunning = true;
            _startedTcs.TrySetResult(true);
            return Task.CompletedTask;
        }

        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default) => ValueTask.CompletedTask;

        public Task ResizeAsync(int columns, int rows, CancellationToken ct = default) => Task.CompletedTask;

        public Task TerminateAsync(CancellationToken ct = default)
        {
            IsRunning = false;
            IsConnected = false;
            Exited?.Invoke(0);
            return Task.CompletedTask;
        }

        public Task<ISftpClient> OpenSftpAsync(CancellationToken ct = default) =>
            throw new InvalidOperationException("Not used in this UI test.");

        public Task<SshExecResult> ExecuteCommandAsync(
            string command,
            TimeSpan timeout,
            int maxOutputBytes = 65536,
            CancellationToken ct = default) =>
            Task.FromResult(new SshExecResult(0, string.Empty, string.Empty));

        public ValueTask DisposeAsync()
        {
            IsRunning = false;
            IsConnected = false;
            return ValueTask.CompletedTask;
        }

        public void EmitOutput(string text) => DataReceived?.Invoke(Encoding.UTF8.GetBytes(text));
    }
}
