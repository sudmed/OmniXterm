using OmniXterm.Contracts.Protocols;

namespace OmniXterm.Contracts.Terminal;

public enum ShellKind
{
    PowerShellCore = 0,
    WindowsPowerShell = 1,
    CommandPrompt = 2,
    GitBash = 3,
    Wsl = 4,
    BusyBox = 5,
    Custom = 6,
}

public sealed record PtyOptions(
    string ExecutablePath,
    string Arguments = "",
    string? WorkingDirectory = null,
    IReadOnlyDictionary<string, string>? EnvironmentVariables = null,
    string Term = "xterm-256color",
    bool KillProcessTreeOnClose = true)
{
    public static PtyOptions FromShell(LocalShellInfo shell, string? workingDirectory = null) => new(
        shell.ExecutablePath,
        shell.Arguments,
        workingDirectory ?? shell.WorkingDirectory);
}

public interface IPtySession : IAsyncDisposable
{
    string SessionId { get; }

    bool IsRunning { get; }

    int? ProcessId { get; }

    int? ExitCode { get; }

    Task StartAsync(int columns, int rows, CancellationToken ct = default);

    ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default);

    Task ResizeAsync(int columns, int rows, CancellationToken ct = default);

    Task TerminateAsync(CancellationToken ct = default);

    event Action<ReadOnlyMemory<byte>>? DataReceived;

    event Action<int>? Exited;
}

public interface IPtySessionFactory
{
    IPtySession Create(PtyOptions options);
}
