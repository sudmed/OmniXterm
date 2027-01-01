using System.Text;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using OmniXterm.Contracts.Sessions;
using OmniXterm.UI.Composition;
using OmniXterm.UI.Controls.Terminal;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.Views;
using Xunit;

namespace OmniXterm.UiTests;

public sealed class SessionLoggerUiaAndVtV2UiTests : IDisposable
{
    private readonly string _tempDir;

    public SessionLoggerUiaAndVtV2UiTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"omnixterm-m205b-ui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task SessionLogging_ToggleIndicatorRedactionAndCleanFlushWorkViaCompositionRoot()
    {
        const string canary = "UI_CANARY_SECRET_66123";
        using AppCompositionRoot root = CreateTestCompositionRoot();
        root.SecretRedactor.RegisterSecret(canary);

        MainWindow window = root.CreateMainWindow();
        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            var vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            TerminalHostView host = window.PrimaryTerminalHost;

            Assert.False(host.IsSessionLoggingActive);
            Assert.False(host.IsLoggingIndicatorVisible);
            Assert.False(vm.IsSessionLoggingActive);

            bool started = await window.Workspace.ToggleActiveSessionLoggingAsync(SessionLogFormat.PlainText);
            Dispatcher.UIThread.RunJobs();

            Assert.True(started);
            Assert.True(host.IsSessionLoggingActive);
            Assert.True(host.IsLoggingIndicatorVisible);
            Assert.True(vm.IsSessionLoggingActive);
            Assert.Contains("Logging", window.Workspace.SessionLoggingToggleButton.Content?.ToString() ?? string.Empty);

            string logPath = Assert.IsType<string>(host.ActiveLogFilePath);

            host.FeedOutput(Encoding.UTF8.GetBytes("\x1b[32mOutput:\x1b[0m UI_CANARY_"));
            host.FeedOutput(Encoding.UTF8.GetBytes("SECRET_66123 Bearer tok_9876543210\r\n"));
            await host.FlushSessionLoggingAsync();

            bool stillActive = await window.Workspace.ToggleActiveSessionLoggingAsync();
            Dispatcher.UIThread.RunJobs();

            Assert.False(stillActive);
            Assert.False(host.IsSessionLoggingActive);
            Assert.False(host.IsLoggingIndicatorVisible);
            Assert.False(vm.IsSessionLoggingActive);

            string content = await File.ReadAllTextAsync(logPath);
            Assert.Contains("Output: [REDACTED] Bearer [REDACTED]", content);
            Assert.DoesNotContain(canary, content);
            Assert.DoesNotContain("tok_9876543210", content);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task MainWindowClose_CleanlyFlushesAndDisposesActiveSessionLogger()
    {
        using AppCompositionRoot root = CreateTestCompositionRoot();
        MainWindow window = root.CreateMainWindow();
        window.Show();
        Dispatcher.UIThread.RunJobs();

        bool started = await window.Workspace.ToggleActiveSessionLoggingAsync(SessionLogFormat.Html);
        Assert.True(started);
        string logPath = Assert.IsType<string>(window.PrimaryTerminalHost.ActiveLogFilePath);

        window.PrimaryTerminalHost.FeedOutput(Encoding.UTF8.GetBytes("\x1b[36mclosing-flush-check\x1b[0m\r\n"));

        window.Close();
        await WaitUntilAsync(() => !window.IsVisible, TimeSpan.FromSeconds(3));

        string html = await File.ReadAllTextAsync(logPath);
        Assert.Contains("closing-flush-check", html);
        Assert.Contains("</pre></body>", html);
    }

    [AvaloniaFact]
    public void TerminalControlAutomationPeer_ExposesDocumentMetadataRedactedViewportTextAndInputBridge()
    {
        const string vaultCanary = "LOCKED_VAULT_SECRET_9001";
        using AppCompositionRoot root = CreateTestCompositionRoot();
        root.SecretRedactor.RegisterSecret(vaultCanary);

        MainWindow window = root.CreateMainWindow();
        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            TerminalHostView host = window.PrimaryTerminalHost;
            TerminalControl terminal = host.TerminalControl;

            host.FeedOutput(Encoding.UTF8.GetBytes($"\x1b]2;Safe\u202ETitle\aWelcome {vaultCanary}\r\nLineTwo"));
            Dispatcher.UIThread.RunJobs();

            AutomationPeer peer = ControlAutomationPeer.CreatePeerForElement(terminal);
            var terminalPeer = Assert.IsType<TerminalControlAutomationPeer>(peer);
            Assert.Equal(AutomationControlType.Document, terminalPeer.GetAutomationControlType());
            Assert.Equal("TerminalControl", AutomationProperties.GetAutomationId(terminal));
            Assert.Equal("SafeTitle", terminalPeer.GetName());

            IValueProvider valueProvider = Assert.IsAssignableFrom<IValueProvider>(terminalPeer);
            Assert.False(valueProvider.IsReadOnly);
            string? accessibleText = valueProvider.Value;
            Assert.NotNull(accessibleText);
            Assert.Contains("Welcome [REDACTED]", accessibleText);
            Assert.Contains("LineTwo", accessibleText);
            Assert.DoesNotContain(vaultCanary, accessibleText);

            byte[]? capturedInput = null;
            terminal.InputGenerated += data => capturedInput = data.ToArray();
            valueProvider.SetValue("pwd");
            Assert.Equal("pwd", Encoding.UTF8.GetString(capturedInput ?? []));
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task SynchronizedOutput2026_DefersRedrawUntilEndAndRecoversOnSafetyTimeout()
    {
        using AppCompositionRoot root = CreateTestCompositionRoot();
        MainWindow window = root.CreateMainWindow();
        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            TerminalHostView host = window.PrimaryTerminalHost;
            TerminalControl terminal = host.TerminalControl;
            terminal.SynchronizedOutputTimeout = TimeSpan.FromMilliseconds(40);

            host.FeedOutput(Encoding.UTF8.GetBytes("\x1b[?2026hFramePart1"));
            Dispatcher.UIThread.RunJobs();
            Assert.True(terminal.IsSynchronizedOutputDeferred);

            host.FeedOutput(Encoding.UTF8.GetBytes("FramePart2\x1b[?2026l"));
            Dispatcher.UIThread.RunJobs();
            Assert.False(terminal.IsSynchronizedOutputDeferred);

            // Broken app sends ?2026h without ?2026l -> safety timeout must release rendering deferral.
            host.FeedOutput(Encoding.UTF8.GetBytes("\x1b[?2026hStuckFrame"));
            Dispatcher.UIThread.RunJobs();
            Assert.True(terminal.IsSynchronizedOutputDeferred);

            await WaitUntilAsync(() => !terminal.IsSynchronizedOutputDeferred, TimeSpan.FromSeconds(2));
            Assert.False(terminal.IsSynchronizedOutputDeferred);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task CopyLastCommandOutputs_CopiesSemanticCommandResultsToClipboard()
    {
        using AppCompositionRoot root = CreateTestCompositionRoot();
        MainWindow window = root.CreateMainWindow();
        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            TerminalHostView host = window.PrimaryTerminalHost;
            var clipboard = new InMemoryTerminalClipboard();
            host.TerminalControl.Clipboard = clipboard;

            host.FeedOutput(Encoding.UTF8.GetBytes(
                "\x1b]133;A\a$ \x1b]133;B\acmd1\r\n\x1b]133;C\afirst-result\r\n\x1b]133;D;0\a" +
                "\x1b]633;A\a$ \x1b]633;B\acmd2\r\n\x1b]633;C\asecond-result\r\n\x1b]633;D;0\a"));
            Dispatcher.UIThread.RunJobs();

            bool copiedOne = await window.Workspace.CopyActiveCommandOutputsAsync(1);
            Assert.True(copiedOne);
            Assert.Equal("second-result", clipboard.Text);

            bool copiedTwo = await window.Workspace.CopyActiveCommandOutputsAsync(2);
            Assert.True(copiedTwo);
            Assert.Equal("first-result\n\nsecond-result", clipboard.Text);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private AppCompositionRoot CreateTestCompositionRoot()
    {
        string portableDir = Path.Combine(_tempDir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(portableDir);
        File.WriteAllText(Path.Combine(portableDir, "portable.marker"), "portable");

        return new AppCompositionRoot(new AppCompositionOptions
        {
            BaseDirectory = portableDir,
            EnableSystemLockMonitor = false,
            EnableOpenSshWatcher = false,
            InitializeScrollbackSecurity = false,
            AutoStartLocalShell = false,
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
