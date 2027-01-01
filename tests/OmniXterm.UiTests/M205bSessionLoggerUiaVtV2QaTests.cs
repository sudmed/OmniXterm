using System.Text;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using OmniXterm.Contracts.Layout;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Config;
using OmniXterm.UI.Composition;
using OmniXterm.UI.Controls.Layout;
using OmniXterm.UI.Controls.Terminal;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.Views;
using Xunit;
using static OmniXterm.UiTests.WorkspaceUiTestHelpers;

namespace OmniXterm.UiTests;

public sealed class M205bSessionLoggerUiaVtV2QaTests : IDisposable
{
    private readonly string _tempDir;

    public M205bSessionLoggerUiaVtV2QaTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"omnixterm-m205b-ui-qa-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        TryDeleteTempDirectory(_tempDir);
    }

    [AvaloniaFact]
    public async Task AutomationPeer_RedactsResolvedVaultSecretEvenAfterVaultLocked_AndHonorsReadOnlyState()
    {
        const string vaultCanary = "VAULT_LOCKED_UIA_CANARY_7731";
        using AppCompositionRoot root = CreateQaCompositionRoot();

        await root.VaultService.CreateAsync("MasterPass#2026".AsMemory());
        await root.VaultService.SetSecretAsync(
            "prod-api",
            "Prod API",
            SecretKind.ApiToken,
            "ops",
            Encoding.UTF8.GetBytes(vaultCanary));

        using (SecretEntry? resolved = await root.SecretResolver.ResolveAsync("vault://prod-api"))
        {
            Assert.NotNull(resolved);
        }

        // Lock vault before terminal output is inspected through UIA AutomationPeer
        root.VaultService.Lock();
        Assert.False(root.VaultService.IsUnlocked);

        MainWindow window = root.CreateMainWindow();
        window.Show();
        FlushUi();

        try
        {
            TerminalHostView host = window.PrimaryTerminalHost;
            TerminalControl terminal = host.TerminalControl;

            host.FeedOutput(Encoding.UTF8.GetBytes($"Token={vaultCanary}\r\nVisibleLine\r\n"));
            FlushUi();

            AutomationPeer peer = ControlAutomationPeer.CreatePeerForElement(terminal);
            var terminalPeer = Assert.IsType<TerminalControlAutomationPeer>(peer);
            Assert.Equal(AutomationControlType.Document, terminalPeer.GetAutomationControlType());
            Assert.Equal("TerminalControl", AutomationProperties.GetAutomationId(terminal));
            Assert.True(terminalPeer.IsContentElement());
            Assert.True(terminalPeer.IsControlElement());

            IValueProvider provider = Assert.IsAssignableFrom<IValueProvider>(terminalPeer);
            string? value = provider.Value;
            Assert.NotNull(value);
            Assert.Contains("Token=[REDACTED]", value, StringComparison.Ordinal);
            Assert.Contains("VisibleLine", value, StringComparison.Ordinal);
            Assert.DoesNotContain(vaultCanary, value, StringComparison.Ordinal);

            // Disabled terminal must report IsReadOnly == true and ignore SetValue
            int inputEvents = 0;
            terminal.InputGenerated += _ => inputEvents++;
            terminal.IsEnabled = false;
            FlushUi();
            Assert.True(provider.IsReadOnly);
            provider.SetValue("should-not-send");
            Assert.Equal(0, inputEvents);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task Osc0AndOsc2_ReflectSanitizedTitleToWorkspaceTabAndAutomationPeer()
    {
        using AppCompositionRoot root = CreateQaCompositionRoot();
        MainWindow window = root.CreateMainWindow();
        window.Show();
        FlushUi();

        try
        {
            WorkspaceTab tab = Assert.Single(window.Workspace.Tabs);
            TerminalHostView host = window.PrimaryTerminalHost;
            TerminalControl terminal = host.TerminalControl;

            host.FeedOutput(Encoding.UTF8.GetBytes("\x1b]0;ops@192.0.2.10\a"));
            FlushUi();

            AutomationPeer peer = ControlAutomationPeer.CreatePeerForElement(terminal);
            Assert.Equal("ops@192.0.2.10", tab.Title);
            Assert.Equal("ops@192.0.2.10", peer.GetName());

            // Send hostile OSC 2 title containing BiDi override and C0/C1 controls
            host.FeedOutput(Encoding.UTF8.GetBytes("\x1b]2;deploy\u202E\u009B-192.0.2.20\x1b\\"));
            FlushUi();

            Assert.Equal("deploy-192.0.2.20", tab.Title);
            Assert.Equal("deploy-192.0.2.20", peer.GetName());
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task CopyLastCommandOutput_CtrlShiftO_ShortcutCopiesLatestSemanticOutputEndToEnd()
    {
        using AppCompositionRoot root = CreateQaCompositionRoot();
        MainWindow window = root.CreateMainWindow();
        window.Show();
        FlushUi();

        try
        {
            TerminalHostView host = window.PrimaryTerminalHost;
            var clipboard = new InMemoryTerminalClipboard();
            host.TerminalControl.Clipboard = clipboard;
            host.TerminalControl.Focus();
            FlushUi();

            host.FeedOutput(Encoding.UTF8.GetBytes(
                "\x1b]133;A\a$ \x1b]133;B\aecho first\r\n\x1b]133;C\afirst-cmd-output\r\n\x1b]133;D;0\a" +
                "\x1b]633;A\a$ \x1b]633;B\aecho second\r\n\x1b]633;C\asecond-cmd-line1\r\nsecond-cmd-line2\r\n\x1b]633;D;0\a"));
            FlushUi();

            window.KeyPressQwerty(PhysicalKey.O, RawInputModifiers.Control | RawInputModifiers.Shift);
            await WaitUntilAsync(() => clipboard.Text is not null, TimeSpan.FromSeconds(2));

            Assert.Equal("second-cmd-line1\nsecond-cmd-line2", clipboard.Text);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task SessionLogging_EnforcesEnterprisePolicyDirectory_IsolatesSplitPanes_AndFlushesOnPaneClose()
    {
        const string paneCanary = "SPLIT_PANE_LOG_CANARY_4242";
        string forcedDir = Path.Combine(_tempDir, "enterprise-forced-logs");
        var policyService = new PolicyService(new EnterprisePolicy(ForceSessionLoggingDirectory: forcedDir));

        using AppCompositionRoot root = CreateQaCompositionRoot(policyService);
        root.SecretRedactor.RegisterSecret(paneCanary);

        MainWindow window = root.CreateMainWindow();
        window.Show();
        FlushUi();

        try
        {
            var vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            WorkspaceTab tab = Assert.Single(window.Workspace.Tabs);
            string pane0 = tab.FocusedPaneId;
            string pane1 = window.Workspace.SplitActivePane(SplitOrientation.Vertical);
            FlushUi();

            TerminalHostView host0 = tab.GetHost(pane0);
            TerminalHostView host1 = tab.GetHost(pane1);

            Assert.True(tab.FocusPane(pane1));
            FlushUi();

            bool started = await window.Workspace.ToggleActiveSessionLoggingAsync(SessionLogFormat.RawAnsi);
            FlushUi();

            Assert.True(started);
            Assert.True(host1.IsSessionLoggingActive);
            Assert.True(host1.IsLoggingIndicatorVisible);
            Assert.False(host0.IsSessionLoggingActive);
            Assert.False(host0.IsLoggingIndicatorVisible);
            Assert.True(vm.IsSessionLoggingActive);

            string logPath = Assert.IsType<string>(host1.ActiveLogFilePath);
            Assert.Equal(Path.GetFullPath(forcedDir), Path.GetDirectoryName(logPath), StringComparer.OrdinalIgnoreCase);

            host1.FeedOutput(Encoding.UTF8.GetBytes("\x1b[33mSecret: SPLIT_PANE_LOG_"));
            host1.FeedOutput(Encoding.UTF8.GetBytes("CANARY_4242\x1b[0m\r\n"));

            // Closing pane1 must flush and dispose pane1's logger cleanly while keeping pane0 live
            Assert.True(await tab.ClosePaneAsync(pane1));
            FlushUi();

            Assert.Equal(1, tab.PaneCount);
            Assert.False(host0.IsSessionLoggingActive);
            Assert.False(vm.IsSessionLoggingActive);

            string content = await File.ReadAllTextAsync(logPath);
            Assert.Contains("\x1b[33mSecret: [REDACTED]\x1b[0m", content, StringComparison.Ordinal);
            Assert.DoesNotContain(paneCanary, content, StringComparison.Ordinal);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task SynchronizedOutput2026_Default250msTimeoutRecoversAndReEntryRestartsDeferral()
    {
        using AppCompositionRoot root = CreateQaCompositionRoot();
        MainWindow window = root.CreateMainWindow();
        window.Show();
        FlushUi();

        try
        {
            TerminalHostView host = window.PrimaryTerminalHost;
            TerminalControl terminal = host.TerminalControl;

            Assert.Equal(TimeSpan.FromMilliseconds(250), terminal.SynchronizedOutputTimeout);

            // Stuck ?2026h without ?2026l must recover via the 250ms safety timeout
            host.FeedOutput(Encoding.UTF8.GetBytes("\x1b[?2026hFrameWithoutEnd"));
            FlushUi();
            Assert.True(terminal.IsSynchronizedOutputDeferred);

            await WaitUntilAsync(() => !terminal.IsSynchronizedOutputDeferred, TimeSpan.FromSeconds(2));
            Assert.False(terminal.IsSynchronizedOutputDeferred);

            // Re-entering ?2026h must activate deferral again and ?2026l must end it immediately
            host.FeedOutput(Encoding.UTF8.GetBytes("\x1b[?2026hNextFrame"));
            FlushUi();
            Assert.True(terminal.IsSynchronizedOutputDeferred);

            host.FeedOutput(Encoding.UTF8.GetBytes("\x1b[?2026l"));
            FlushUi();
            Assert.False(terminal.IsSynchronizedOutputDeferred);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
        }
    }

    private AppCompositionRoot CreateQaCompositionRoot(IPolicyService? policyService = null)
    {
        string portableDir = Path.Combine(_tempDir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(portableDir);
        File.WriteAllText(Path.Combine(portableDir, "portable.marker"), "portable");

        return new AppCompositionRoot(new AppCompositionOptions
        {
            BaseDirectory = portableDir,
            RoamingAppDataDirectory = Path.Combine(portableDir, "roaming"),
            LocalAppDataDirectory = Path.Combine(portableDir, "local"),
            OpenSshConfigPath = Path.Combine(portableDir, "empty-ssh-config"),
            EnableSystemLockMonitor = false,
            EnableOpenSshWatcher = false,
            InitializeScrollbackSecurity = false,
            AutoStartLocalShell = false,
            VaultArgon2MemoryKiB = 8_192,
            VaultArgon2Iterations = 1,
            VaultArgon2Parallelism = 1,
            PolicyService = policyService,
        });
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (!condition() && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(15);
        }

        Dispatcher.UIThread.RunJobs();
    }

    private sealed class InMemoryTerminalClipboard : ITerminalClipboard
    {
        public string? Text { get; private set; }

        public Task<string?> GetTextAsync(CancellationToken ct = default) => Task.FromResult(Text);

        public Task SetTextAsync(string text, CancellationToken ct = default)
        {
            Text = text;
            return Task.CompletedTask;
        }
    }
}
