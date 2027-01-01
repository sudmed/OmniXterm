using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;
using OmniXterm.UI.Controls.Terminal;

namespace OmniXterm.UI.Controls.Layout;

public sealed partial class WorkspaceHostView
{
    private static readonly IBrush LoggingActiveBackground = new SolidColorBrush(Color.Parse("#8B1E1E"));
    private static readonly IBrush LoggingActiveBorder = new SolidColorBrush(Color.Parse("#F1707A"));
    private static readonly IBrush LoggingInactiveBackground = new SolidColorBrush(Color.Parse("#2D2D30"));
    private static readonly IBrush LoggingInactiveBorder = new SolidColorBrush(Color.Parse("#3F3F46"));

    private readonly Dictionary<string, Action<bool, string?>> _tabLoggingHandlers = new(StringComparer.Ordinal);

    public ISessionLoggerFactory? SessionLoggerFactory
    {
        get => _sessionManager.SessionLoggerFactory;
        set
        {
            _sessionManager.SessionLoggerFactory = value;
            PropagateLoggingConfigToExistingPanes();
        }
    }

    public string? DefaultLogDirectory
    {
        get => _sessionManager.DefaultLogDirectory;
        set
        {
            _sessionManager.DefaultLogDirectory = value;
            PropagateLoggingConfigToExistingPanes();
        }
    }

    public ISecretRedactor? SecretRedactor
    {
        get => _sessionManager.SecretRedactor;
        set
        {
            _sessionManager.SecretRedactor = value;
            PropagateLoggingConfigToExistingPanes();
        }
    }

    public bool HasActiveSessionLoggers => _tabs.Any(t => t.HasActiveSessionLoggers);

    public bool IsActiveSessionLogging => ActiveTerminalHost?.IsSessionLoggingActive ?? false;

    public string? ActiveSessionLogFilePath => ActiveTerminalHost?.ActiveLogFilePath;

    public Button SessionLoggingToggleButton => LogToggleButton;

    public Button CopyCommandOutputButton => CopyOutputButton;

    public event Action<bool, string?>? ActiveSessionLoggingStateChanged;

    public event Action<string>? StatusNotificationRequested;

    public async Task<bool> ToggleActiveSessionLoggingAsync(
        SessionLogFormat format = SessionLogFormat.PlainText,
        string? outputDirectory = null)
    {
        ThrowIfDisposed();
        TerminalHostView? host = ActiveTerminalHost;
        if (host is null)
        {
            return false;
        }

        _sessionManager.ConfigurePaneHost(host, explicitShell: null, sessionName: _activeTab?.Title);
        bool isNowActive = await host.ToggleSessionLoggingAsync(format, outputDirectory).ConfigureAwait(true);
        UpdateLoggingToolbarIndicator(isNowActive, host.ActiveLogFilePath);

        string message = isNowActive && !string.IsNullOrWhiteSpace(host.ActiveLogFilePath)
            ? $"Session logging started: {Path.GetFileName(host.ActiveLogFilePath)}"
            : "Session logging stopped.";
        StatusNotificationRequested?.Invoke(message);
        return isNowActive;
    }

    public async Task<bool> CopyActiveCommandOutputsAsync(int count = 1, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        TerminalHostView? host = ActiveTerminalHost;
        if (host is null)
        {
            return false;
        }

        bool copied = await host.CopyLastCommandOutputsAsync(count, ct).ConfigureAwait(true);
        StatusNotificationRequested?.Invoke(
            copied
                ? count == 1
                    ? "Copied last command output to clipboard."
                    : $"Copied last {count} command outputs to clipboard."
                : "No semantic command output available to copy.");
        return copied;
    }

    private void SubscribeTabLogging(WorkspaceTab tab)
    {
        Action<bool, string?> handler = (isActive, path) => OnTabLoggingStateChanged(tab, isActive, path);
        _tabLoggingHandlers[tab.TabId] = handler;
        tab.ActivePaneLoggingStateChanged += handler;
    }

    private void UnsubscribeTabLogging(WorkspaceTab tab)
    {
        if (_tabLoggingHandlers.Remove(tab.TabId, out Action<bool, string?>? handler))
        {
            tab.ActivePaneLoggingStateChanged -= handler;
        }
    }

    private void OnTabLoggingStateChanged(WorkspaceTab tab, bool isActive, string? filePath)
    {
        if (ReferenceEquals(tab, _activeTab))
        {
            UpdateLoggingToolbarIndicator(isActive, filePath);
            ActiveSessionLoggingStateChanged?.Invoke(isActive, filePath);
        }
    }

    private void SyncActiveTabLoggingIndicator()
    {
        TerminalHostView? active = ActiveTerminalHost;
        bool isActive = active?.IsSessionLoggingActive ?? false;
        string? filePath = active?.ActiveLogFilePath;
        UpdateLoggingToolbarIndicator(isActive, filePath);
        ActiveSessionLoggingStateChanged?.Invoke(isActive, filePath);
    }

    private void UpdateLoggingToolbarIndicator(bool isActive, string? filePath)
    {
        LogToggleButton.Content = isActive ? "● Logging" : "Log";
        LogToggleButton.Background = isActive ? LoggingActiveBackground : LoggingInactiveBackground;
        LogToggleButton.BorderBrush = isActive ? LoggingActiveBorder : LoggingInactiveBorder;
        ToolTip.SetTip(
            LogToggleButton,
            isActive && !string.IsNullOrWhiteSpace(filePath)
                ? $"Stop Session Logging ({filePath})"
                : "Toggle Per-Session Logging");
    }

    private void PropagateLoggingConfigToExistingPanes()
    {
        foreach (WorkspaceTab tab in _tabs)
        {
            foreach (TerminalHostView host in tab.Hosts.Values)
            {
                _sessionManager.ConfigurePaneHost(host, explicitShell: null, sessionName: tab.Title);
            }
        }
    }

    private void OnToggleSessionLoggingClick(object? sender, RoutedEventArgs e) =>
        RunUiAsync(() => ToggleActiveSessionLoggingAsync(), "ToggleSessionLogging");

    private void OnCopyLastCommandOutputClick(object? sender, RoutedEventArgs e) =>
        RunUiAsync(() => CopyActiveCommandOutputsAsync(1), "CopyLastCommandOutput");
}
