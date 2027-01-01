using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.UI.Controls.Terminal;

public sealed partial class TerminalHostView
{
    private ISessionLoggerFactory? _sessionLoggerFactory;
    private string? _defaultLogDirectory;
    private ISecretRedactor? _secretRedactor;

    public ISessionLoggerFactory? SessionLoggerFactory
    {
        get => _sessionLoggerFactory;
        set => _sessionLoggerFactory = value;
    }

    public string? DefaultLogDirectory
    {
        get => _defaultLogDirectory;
        set => _defaultLogDirectory = value;
    }

    public ISecretRedactor? SecretRedactor
    {
        get => _secretRedactor;
        set
        {
            _secretRedactor = value;
            Terminal.SecretRedactor = value;
        }
    }

    public string SessionName { get; set; } = "local";

    public string SessionHost { get; set; } = "localhost";

    public string? SessionUsername { get; set; } = Environment.UserName;

    public string SessionProtocol { get; set; } = "local";

    public string CurrentTitle => _sessionController.CurrentTitle;

    public bool IsSessionLoggingActive => _sessionController.IsLogging;

    public string? ActiveLogFilePath => _sessionController.ActiveLogFilePath;

    public bool IsLoggingIndicatorVisible => SessionLoggingBadge.IsVisible;

    public event Action<bool, string?>? LoggingStateChanged;

    public async Task<string> StartSessionLoggingAsync(
        SessionLogFormat format = SessionLogFormat.PlainText,
        string? outputDirectory = null,
        string? fileNameTemplate = null)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ISessionLoggerFactory factory = _sessionLoggerFactory
            ?? throw new InvalidOperationException("No session logger factory is configured for this terminal host.");

        string targetDirectory = !string.IsNullOrWhiteSpace(outputDirectory)
            ? outputDirectory
            : !string.IsNullOrWhiteSpace(_defaultLogDirectory)
                ? _defaultLogDirectory
                : Path.Combine(Path.GetTempPath(), "OmniXterm", "logs");

        string effectiveTemplate = !string.IsNullOrWhiteSpace(fileNameTemplate)
            ? fileNameTemplate
            : format == SessionLogFormat.Html
                ? "{session}_{host}_{date}_{time}.html"
                : "{session}_{host}_{date}_{time}.log";

        var options = new SessionLogOptions(
            OutputDirectory: targetDirectory,
            Format: format,
            FileNameTemplate: effectiveTemplate,
            RedactSecrets: true);
        var context = new SessionLogContext(SessionName, SessionHost, DateTimeOffset.UtcNow)
        {
            Username = SessionUsername,
            Protocol = SessionProtocol,
        };

        ISessionLogger logger = factory.Create(options, context);
        await _sessionController.StartLoggingAsync(logger).ConfigureAwait(true);
        return logger.FilePath;
    }

    public Task StopSessionLoggingAsync() => _sessionController.StopLoggingAsync();

    public async Task<bool> ToggleSessionLoggingAsync(
        SessionLogFormat format = SessionLogFormat.PlainText,
        string? outputDirectory = null)
    {
        if (IsSessionLoggingActive)
        {
            await StopSessionLoggingAsync().ConfigureAwait(true);
            return false;
        }

        await StartSessionLoggingAsync(format, outputDirectory).ConfigureAwait(true);
        return true;
    }

    public Task FlushSessionLoggingAsync(CancellationToken ct = default) =>
        _sessionController.FlushLoggingAsync(ct);

    public IReadOnlyList<string> GetLastCommandOutputs(int count = 1) =>
        _sessionController.GetLastCommandOutputs(count);

    public async Task<bool> CopyLastCommandOutputsAsync(int count = 1, CancellationToken ct = default)
    {
        if (IsDisposed)
        {
            return false;
        }

        IReadOnlyList<string> outputs = _sessionController.GetLastCommandOutputs(count);
        if (outputs.Count == 0)
        {
            return false;
        }

        string joined = outputs.Count == 1 ? outputs[0] : string.Join("\n\n", outputs);
        if (string.IsNullOrEmpty(joined))
        {
            return false;
        }

        await Terminal.Clipboard.SetTextAsync(joined, ct).ConfigureAwait(true);
        return true;
    }

    private void OnSessionLoggingStateChanged(bool isActive, string? filePath)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            ApplyLoggingBadgeState(isActive, filePath);
            LoggingStateChanged?.Invoke(isActive, filePath);
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (!IsDisposed)
            {
                ApplyLoggingBadgeState(isActive, filePath);
                LoggingStateChanged?.Invoke(isActive, filePath);
            }
        });
    }

    private void ApplyLoggingBadgeState(bool isActive, string? filePath)
    {
        SessionLoggingBadge.IsVisible = isActive;
        ToolTip.SetTip(
            SessionLoggingBadge,
            isActive && !string.IsNullOrWhiteSpace(filePath)
                ? $"Session logging active: {filePath}"
                : null);
    }

    private void OnSynchronizedOutputChanged(bool enabled)
    {
        if (IsDisposed)
        {
            return;
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            Terminal.NotifySynchronizedOutputChanged(enabled);
        }
        else
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsDisposed)
                {
                    Terminal.NotifySynchronizedOutputChanged(enabled);
                }
            });
        }
    }

    private void ApplyTerminalAccessibleTitle(string title)
    {
        string accessibleName = string.IsNullOrWhiteSpace(title) ? "Terminal" : title;
        Terminal.AccessibleName = accessibleName;
        AutomationProperties.SetName(Terminal, accessibleName);
    }
}
