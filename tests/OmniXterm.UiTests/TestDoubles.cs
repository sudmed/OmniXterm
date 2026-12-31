using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Terminal;
using OmniXterm.UI.Controls.Terminal;

namespace OmniXterm.UiTests;

internal sealed class InMemoryTerminalClipboard : ITerminalClipboard
{
    public string? Text { get; set; }

    public int SetCalls { get; private set; }

    public int GetCalls { get; private set; }

    public Task<string?> GetTextAsync(CancellationToken ct = default)
    {
        GetCalls++;
        return Task.FromResult(Text);
    }

    public Task SetTextAsync(string text, CancellationToken ct = default)
    {
        SetCalls++;
        Text = text;
        return Task.CompletedTask;
    }
}

internal sealed class StubMultiLinePasteConfirmer : IMultiLinePasteConfirmer
{
    public bool Approve { get; set; }

    public int CallCount { get; private set; }

    public string? LastText { get; private set; }

    public int LastLineCount { get; private set; }

    public Task<bool> ConfirmPasteAsync(string text, int lineCount, CancellationToken ct = default)
    {
        CallCount++;
        LastText = text;
        LastLineCount = lineCount;
        return Task.FromResult(Approve);
    }
}

internal sealed class FakePtySession : IPtySession
{
    private readonly List<byte[]> _written = [];

    public string SessionId { get; } = Guid.NewGuid().ToString("N");

    public bool IsRunning { get; private set; }

    public int? ProcessId => IsRunning ? 4242 : null;

    public int? ExitCode { get; private set; }

    public bool IsDisposed { get; private set; }

    public int DisposeCallCount { get; private set; }

    public TaskCompletionSource? DisposeGate { get; set; }

    public Exception? DisposeException { get; set; }

    public (int Columns, int Rows)? LastResize { get; private set; }

    public Exception? StartException { get; set; }

    public IReadOnlyList<byte[]> WrittenChunks => _written;

    public string GetWrittenUtf8()
    {
        var sb = new StringBuilder();
        foreach (byte[] chunk in _written)
        {
            sb.Append(Encoding.UTF8.GetString(chunk));
        }

        return sb.ToString();
    }

    public event Action<ReadOnlyMemory<byte>>? DataReceived;

    public event Action<int>? Exited;

    public Task StartAsync(int columns, int rows, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
        {
            return Task.FromCanceled(ct);
        }

        if (StartException is not null)
        {
            return Task.FromException(StartException);
        }

        IsRunning = true;
        LastResize = (columns, rows);
        return Task.CompletedTask;
    }

    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        _written.Add(data.ToArray());
        return ValueTask.CompletedTask;
    }

    public Task ResizeAsync(int columns, int rows, CancellationToken ct = default)
    {
        LastResize = (columns, rows);
        return Task.CompletedTask;
    }

    public Task TerminateAsync(CancellationToken ct = default)
    {
        if (IsRunning)
        {
            IsRunning = false;
            ExitCode = 0;
            Exited?.Invoke(0);
        }

        return Task.CompletedTask;
    }

    public void EmitOutput(string utf8Text)
    {
        DataReceived?.Invoke(Encoding.UTF8.GetBytes(utf8Text));
    }

    public ValueTask DisposeAsync()
    {
        DisposeCallCount++;
        if (DisposeGate is { } gate && !gate.Task.IsCompleted)
        {
            return new ValueTask(CompleteDisposeAsync(gate.Task));
        }

        IsRunning = false;
        if (DisposeException is not null)
        {
            return ValueTask.FromException(DisposeException);
        }

        IsDisposed = true;
        return ValueTask.CompletedTask;
    }

    private async Task CompleteDisposeAsync(Task gateTask)
    {
        await gateTask;
        IsRunning = false;
        if (DisposeException is not null)
        {
            throw DisposeException;
        }

        IsDisposed = true;
    }
}

internal sealed class SpyPtySessionFactory : IPtySessionFactory
{
    private readonly List<(PtyOptions Options, FakePtySession Session)> _created = [];

    public IReadOnlyList<(PtyOptions Options, FakePtySession Session)> Created => _created;

    public IPtySession Create(PtyOptions options)
    {
        var session = new FakePtySession();
        _created.Add((options, session));
        return session;
    }
}

internal sealed class StubLocalShellDetector : ILocalShellDetector
{
    private readonly IReadOnlyList<LocalShellInfo> _shells;

    public StubLocalShellDetector(IReadOnlyList<LocalShellInfo> shells)
    {
        _shells = shells;
    }

    public int DetectCallCount { get; private set; }

    public Task<IReadOnlyList<LocalShellInfo>> DetectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        DetectCallCount++;
        return Task.FromResult(_shells);
    }

    public static IReadOnlyList<LocalShellInfo> CreateSampleShells() =>
    [
        new LocalShellInfo("pwsh", "PowerShell 7", @"C:\Program Files\PowerShell\7\pwsh.exe", "", false, ShellKind.PowerShellCore, IsDefault: true),
        new LocalShellInfo("powershell", "Windows PowerShell", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", "", false, ShellKind.WindowsPowerShell),
        new LocalShellInfo("cmd", "Command Prompt", @"C:\Windows\System32\cmd.exe", "", false, ShellKind.CommandPrompt),
        new LocalShellInfo("git-bash", "Git Bash", @"C:\Program Files\Git\bin\bash.exe", "--login -i", false, ShellKind.GitBash),
        new LocalShellInfo("wsl:Ubuntu", "WSL: Ubuntu (WSL2)", @"C:\Windows\System32\wsl.exe", "-d Ubuntu", true, ShellKind.Wsl),
    ];
}
