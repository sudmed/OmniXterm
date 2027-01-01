using System.Text;
using Avalonia.Headless.XUnit;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;
using OmniXterm.UI.Composition;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.ViewModels.Protocols;
using OmniXterm.UI.ViewModels.Sessions;
using OmniXterm.UI.Views;
using OmniXterm.UI.Views.Dialogs;
using Xunit;
using static OmniXterm.UiTests.WorkspaceUiTestHelpers;

namespace OmniXterm.UiTests;

public sealed class M301SshTransportAndModalsUiTests
{
    [AvaloniaFact]
    public async Task MainWindow_SessionTree_And_QuickConnect_Open_Live_Ssh_Terminal_Tab()
    {
        var factory = new FakeSshTransportFactory();
        using AppCompositionRoot root = CreateIsolatedCompositionRootWithSsh(factory, out string tempDir);
        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();

            MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            SessionTreeViewModel tree = Assert.IsType<SessionTreeViewModel>(vm.SessionTree);
            await tree.LoadAsync();

            var sshSession = new SessionDefinition(
                Id: "s-live-ssh",
                FolderId: null,
                Name: "app-prod-01",
                Protocol: ProtocolType.Ssh,
                Host: "app-prod-01.internal",
                Port: 2222,
                Overrides: new SessionOverrides(Username: "deploy"));
            await tree.SaveSessionAsync(sshSession, isNew: true);
            FlushUi();

            int tabsBefore = window.Workspace.Tabs.Count;
            SessionTreeNodeViewModel node = Assert.Single(tree.VisibleNodes, n => n.Id == sshSession.Id);
            await tree.ActivateNodeAsync(node);

            FakeSshTransport transport = await factory.WaitForStartedTransportAsync(0, TimeSpan.FromSeconds(5));
            FlushUi();

            Assert.Equal(tabsBefore + 1, window.Workspace.Tabs.Count);
            Assert.NotNull(transport.ConnectedOptions);
            Assert.Equal("app-prod-01.internal", transport.ConnectedOptions!.Host);
            Assert.Equal(2222, transport.ConnectedOptions.Port);
            Assert.Equal("deploy", transport.ConnectedOptions.Username);

            // Simulate remote SSH banner output -> verify rendered in TerminalHostView screen buffer.
            transport.EmitOutput("Welcome to OmniXterm SSH\r\n");
            await Task.Delay(60);
            FlushUi();

            var host = window.Workspace.ActiveTerminalHost;
            Assert.NotNull(host);
            string screenText = ReadScreenBufferText(host!);
            Assert.Contains("Welcome to OmniXterm SSH", screenText, StringComparison.Ordinal);

            // Send input through TerminalSessionController -> verify forwarded to SSH transport.
            await host!.SessionController.SendInputAsync(Encoding.UTF8.GetBytes("uptime\n"));
            Assert.Contains("uptime\n", transport.WrittenText, StringComparison.Ordinal);

            // Quick connect user@host:port -> opens second live SSH tab.
            tree.QuickConnectInput = "ops@edge-02.internal:2200";
            Assert.True(tree.TryLaunchQuickConnect());

            FakeSshTransport quickTransport = await factory.WaitForStartedTransportAsync(1, TimeSpan.FromSeconds(5));
            FlushUi();
            Assert.Equal(tabsBefore + 2, window.Workspace.Tabs.Count);
            Assert.Equal("edge-02.internal", quickTransport.ConnectedOptions!.Host);
            Assert.Equal(2200, quickTransport.ConnectedOptions.Port);
            Assert.Equal("ops", quickTransport.ConnectedOptions.Username);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [AvaloniaFact]
    public void HostKeyVerificationDialog_Enforces_Tofu_And_HardBlock_On_Mitm_Mismatch()
    {
        var tofuChallenge = new HostKeyChallenge(
            "srv01.internal",
            22,
            "ssh-ed25519",
            "SHA256:AAAA1111BBBB2222CCCC3333DDDD4444EEEE5555FFF",
            IsKeyMismatch: false,
            ExpectedFingerprint: null);
        var tofuVm = new HostKeyVerificationViewModel(tofuChallenge);
        var tofuDialog = new HostKeyVerificationDialog(tofuVm);

        Assert.False(tofuVm.IsKeyMismatch);
        Assert.True(tofuVm.CanAccept);
        Assert.Equal("srv01.internal", tofuVm.Endpoint);
        Assert.NotNull(tofuDialog.ViewModel);

        var mitmChallenge = new HostKeyChallenge(
            "prod-db.internal",
            2222,
            "ssh-ed25519",
            "SHA256:EVIL0000KEY0000FINGERPRINT00000000000000000",
            IsKeyMismatch: true,
            ExpectedFingerprint: "SHA256:GOOD1111KEY1111FINGERPRINT11111111111111111");
        var mitmVm = new HostKeyVerificationViewModel(mitmChallenge);
        var mitmDialog = new HostKeyVerificationDialog(mitmVm);

        Assert.True(mitmVm.IsKeyMismatch);
        Assert.False(mitmVm.CanAccept);
        Assert.Contains("MITM", mitmVm.DialogTitle, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("prod-db.internal:2222", mitmVm.Endpoint);
        Assert.NotNull(mitmDialog.ViewModel);
    }

    [AvaloniaFact]
    public void SshAuthPromptDialog_And_ProxyCommandConsentDialog_Bind_And_Clear_Sensitive_Input()
    {
        var authVm = new SshAuthPromptViewModel(
            "SSH Authentication",
            "Password for ops@srv01:",
            isEchoed: false,
            canSaveToVault: true,
            endpointLabel: "ops@srv01:22");
        var authDialog = new SshAuthPromptDialog(authVm);
        Assert.Equal('•', authVm.PasswordMaskChar);
        Assert.True(authVm.CanSaveToVault);

        authVm.Response = "super-secret-password-test-only";
        authVm.SaveToVault = true;
        authVm.ToggleReveal();
        Assert.Equal('\0', authVm.PasswordMaskChar);

        SshAuthPromptResult result = authVm.BuildResult();
        Assert.Equal("super-secret-password-test-only", result.Response);
        Assert.True(result.SaveToVault);

        authVm.ClearSensitiveInputs();
        Assert.Equal(string.Empty, authVm.Response);
        Assert.NotNull(authDialog.ViewModel);

        var pcChallenge = new SshProxyCommandConsentChallenge(
            "ncat --proxy 10.0.0.1:8080 %h %p",
            "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
            "corp-jump");
        var pcVm = new ProxyCommandConsentViewModel(pcChallenge);
        var pcDialog = new ProxyCommandConsentDialog(pcVm);
        Assert.Equal("corp-jump", pcVm.HostLabel);
        Assert.Equal(pcChallenge.CommandTemplate, pcVm.CommandTemplate);
        Assert.Equal(pcChallenge.Sha256Hash, pcVm.Sha256Hash);
        Assert.NotNull(pcDialog.ViewModel);
    }

    private static AppCompositionRoot CreateIsolatedCompositionRootWithSsh(
        ISshTransportFactory sshFactory,
        out string tempDir)
    {
        tempDir = Path.Combine(Path.GetTempPath(), $"ox-m301-ui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        File.WriteAllText(Path.Combine(tempDir, "portable.marker"), string.Empty);

        string isolatedSshConfig = Path.Combine(tempDir, "empty-ssh-config");
        return new AppCompositionRoot(new AppCompositionOptions
        {
            BaseDirectory = tempDir,
            RoamingAppDataDirectory = Path.Combine(tempDir, "roaming"),
            LocalAppDataDirectory = Path.Combine(tempDir, "local"),
            OpenSshConfigPath = isolatedSshConfig,
            EnableSystemLockMonitor = false,
            EnableOpenSshWatcher = false,
            InitializeScrollbackSecurity = false,
            AutoStartLocalShell = false,
            SshTransportFactory = sshFactory,
            VaultArgon2MemoryKiB = 8192,
            VaultArgon2Iterations = 1,
            VaultArgon2Parallelism = 1,
        });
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

    private sealed class FakeSshTransportFactory : ISshTransportFactory
    {
        private readonly object _gate = new();
        private readonly List<FakeSshTransport> _created = [];

        public ISshTransport Create(Func<SshProxyCommandConsentChallenge, Task<bool>>? proxyCommandConsentCallback = null)
        {
            var transport = new FakeSshTransport();
            lock (_gate)
            {
                _created.Add(transport);
            }

            return transport;
        }

        public async Task<FakeSshTransport> WaitForStartedTransportAsync(int index, TimeSpan timeout)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                FakeSshTransport? candidate = null;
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

            throw new TimeoutException($"Timed out waiting for FakeSshTransport[{index}] to start.");
        }
    }

    private sealed class FakeSshTransport : ISshTransport
    {
        private readonly StringBuilder _written = new();
        private readonly TaskCompletionSource<bool> _startedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string SessionId { get; } = $"fake-ssh-{Guid.NewGuid():N}";
        public bool IsConnected { get; private set; }
        public bool IsRunning { get; private set; }
        public int? ProcessId => null;
        public int? ExitCode => null;
        public SshConnectionOptions? ConnectedOptions { get; private set; }
        public Task StartedTask => _startedTcs.Task;
        public string WrittenText => _written.ToString();

        public event Action<ReadOnlyMemory<byte>>? DataReceived;
        public event Action<int>? Exited;
        public event Action<bool, string?>? ConnectionStateChanged;

        public Task ConnectAsync(
            SshConnectionOptions options,
            Func<HostKeyChallenge, Task<HostKeyDecision>> hostKeyVerifier,
            Func<string, string, bool, Task<string?>> interactivePrompt,
            CancellationToken ct = default)
        {
            ConnectedOptions = options;
            IsConnected = true;
            ConnectionStateChanged?.Invoke(true, null);
            return Task.CompletedTask;
        }

        public Task StartAsync(int columns, int rows, CancellationToken ct = default)
        {
            IsRunning = true;
            _startedTcs.TrySetResult(true);
            return Task.CompletedTask;
        }

        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
        {
            _written.Append(Encoding.UTF8.GetString(data.Span));
            return ValueTask.CompletedTask;
        }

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

        public Task<SshExecResult> ExecuteCommandAsync(string command, TimeSpan timeout, int maxOutputBytes = 65536, CancellationToken ct = default) =>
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
