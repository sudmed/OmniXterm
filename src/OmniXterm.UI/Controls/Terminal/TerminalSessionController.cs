using System.Collections.Concurrent;
using System.Diagnostics;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Buffer;
using OmniXterm.Terminal.Core.Highlighting;
using OmniXterm.Terminal.Core.Parsing;

namespace OmniXterm.UI.Controls.Terminal;

public sealed partial class TerminalSessionController : IAsyncDisposable
{
    private const int MaxBytesPerUiDrain = 262_144;

    private readonly TerminalScreenBuffer _screenBuffer;
    private readonly VtTerminalParser _parser;
    private readonly ITerminalHighlightEngine _highlightEngine;
    private readonly ConcurrentQueue<byte[]> _pendingOutput = new();
    private readonly object _bufferGate = new();

    private IPtySession? _ptySession;
    private SessionLogPipe? _logPipe;
    private string _currentTitle = string.Empty;
    private int _drainScheduled;
    private int _disposed;

    public TerminalSessionController(
        int columns = 80,
        int rows = 24,
        ScrollbackOptions? scrollbackOptions = null,
        ITerminalHighlightEngine? highlightEngine = null)
    {
        _screenBuffer = new TerminalScreenBuffer(columns, rows, scrollbackOptions);
        _parser = new VtTerminalParser(_screenBuffer);
        _highlightEngine = highlightEngine ?? new RegexTerminalHighlightEngine(HighlightProfile.None);

        _parser.TitleChanged += OnParserTitleChanged;
        _parser.WorkingDirectoryChanged += OnParserWorkingDirectoryChanged;
        _parser.ModeChanged += OnParserModeChanged;
        _parser.BellRang += OnParserBellRang;
        _parser.ResponseGenerated += OnParserResponseGenerated;
    }

    public TerminalScreenBuffer ScreenBuffer => _screenBuffer;

    public VtTerminalParser Parser => _parser;

    public ITerminalHighlightEngine HighlightEngine => _highlightEngine;

    public bool HasActiveSession => Volatile.Read(ref _ptySession) is { IsRunning: true };

    public bool HasAttachedSession => Volatile.Read(ref _ptySession) is not null;

    public string CurrentTitle => Volatile.Read(ref _currentTitle);

    public bool IsLogging => Volatile.Read(ref _logPipe) is not null;

    public string? ActiveLogFilePath => Volatile.Read(ref _logPipe)?.Logger.FilePath;

    public SessionLogFormat? ActiveLogFormat => Volatile.Read(ref _logPipe)?.Logger.Format;

    public event Action? OutputProcessed;

    public event Action<string>? TitleChanged;

    public event Action<string>? WorkingDirectoryChanged;

    public event Action<bool>? SynchronizedOutputChanged;

    public event Action<bool, string?>? LoggingStateChanged;

    public event Action? BellRang;

    public event Action<int>? SessionExited;

    public async Task AttachAndStartAsync(IPtySession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        if (Volatile.Read(ref _disposed) != 0)
        {
            await DisposeSessionSafelyAsync(session).ConfigureAwait(false);
            throw new ObjectDisposedException(nameof(TerminalSessionController));
        }

        await DetachCurrentSessionAsync().ConfigureAwait(false);

        session.DataReceived += OnPtyDataReceived;
        session.Exited += OnPtyExited;
        IPtySession? previous = Interlocked.Exchange(ref _ptySession, session);
        if (previous is not null)
        {
            await DetachSessionAsync(previous).ConfigureAwait(false);
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            await ReleaseFailedSessionAsync(session).ConfigureAwait(false);
            throw new ObjectDisposedException(nameof(TerminalSessionController));
        }

        (int columns, int rows) = GetBufferDimensions();
        if (columns <= 0 || rows <= 0)
        {
            await ReleaseFailedSessionAsync(session).ConfigureAwait(false);
            throw new ObjectDisposedException(nameof(TerminalSessionController));
        }

        try
        {
            await session.StartAsync(columns, rows, ct).ConfigureAwait(false);
        }
        catch
        {
            await ReleaseFailedSessionAsync(session).ConfigureAwait(false);
            throw;
        }
    }

    public void FeedOutput(ReadOnlySpan<byte> utf8Bytes)
    {
        if (utf8Bytes.IsEmpty)
        {
            return;
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        Volatile.Read(ref _logPipe)?.Enqueue(utf8Bytes);

        lock (_bufferGate)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            _parser.Feed(utf8Bytes);
        }

        if (Volatile.Read(ref _disposed) == 0)
        {
            OutputProcessed?.Invoke();
        }
    }

    public IReadOnlyList<string> GetLastCommandOutputs(int count = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        lock (_bufferGate)
        {
            return Volatile.Read(ref _disposed) != 0
                ? []
                : _screenBuffer.GetLastCommandOutputs(count);
        }
    }

    public async ValueTask SendInputAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        IPtySession? session = Volatile.Read(ref _ptySession);
        if (session is null || !session.IsRunning || data.IsEmpty || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            await session.WriteAsync(data, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or IOException)
        {
            Debug.WriteLine($"Ignoring PTY write error after session close: {ex.Message}");
        }
    }

    public async Task ResizeAsync(int columns, int rows, CancellationToken ct = default)
    {
        if (columns < 1 || rows < 1)
        {
            return;
        }

        lock (_bufferGate)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            _screenBuffer.Resize(columns, rows);
        }

        IPtySession? session = Volatile.Read(ref _ptySession);
        if (session is null || !session.IsRunning || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            await session.ResizeAsync(columns, rows, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or IOException)
        {
            Debug.WriteLine($"Ignoring PTY resize error after session close: {ex.Message}");
        }
    }

    public void DisposeSyncResources()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        DisposeLogPipeSync();
        DisposeBufferResources();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        UnsubscribeParserEvents();
        try
        {
            await DetachCurrentSessionAsync(propagateDisposeFaults: true).ConfigureAwait(false);
        }
        finally
        {
            await DisposeLogPipeAsync().ConfigureAwait(false);
            DisposeBufferResources();
        }
    }

    private (int Columns, int Rows) GetBufferDimensions()
    {
        lock (_bufferGate)
        {
            return Volatile.Read(ref _disposed) != 0 ? (0, 0) : (_screenBuffer.Columns, _screenBuffer.Rows);
        }
    }

    private void DisposeBufferResources()
    {
        UnsubscribeParserEvents();
        ClearPendingQueue();
        lock (_bufferGate)
        {
            _screenBuffer.Dispose();
        }
    }

    private async Task DetachCurrentSessionAsync(bool propagateDisposeFaults = false)
    {
        IPtySession? session = Interlocked.Exchange(ref _ptySession, null);
        if (session is not null)
        {
            await DetachSessionAsync(session, propagateDisposeFaults).ConfigureAwait(false);
        }
    }

    private async Task ReleaseFailedSessionAsync(IPtySession session)
    {
        if (ReferenceEquals(Interlocked.CompareExchange(ref _ptySession, null, session), session))
        {
            await DetachSessionAsync(session, propagateDisposeFaults: false).ConfigureAwait(false);
        }
    }

    private async Task DetachSessionAsync(IPtySession session, bool propagateDisposeFaults = false)
    {
        session.DataReceived -= OnPtyDataReceived;
        session.Exited -= OnPtyExited;

        if (propagateDisposeFaults)
        {
            await DisposeSessionAsync(session).ConfigureAwait(false);
        }
        else
        {
            await DisposeSessionSafelyAsync(session).ConfigureAwait(false);
        }
    }

    private static async Task DisposeSessionAsync(IPtySession session)
    {
        try
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException ex)
        {
            Debug.WriteLine($"PTY session already disposed: {ex.Message}");
        }
    }

    private static async Task DisposeSessionSafelyAsync(IPtySession session)
    {
        try
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error disposing PTY session: {ex.Message}");
        }
    }
}
