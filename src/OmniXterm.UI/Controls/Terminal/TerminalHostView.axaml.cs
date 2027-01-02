using System.Diagnostics;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Protocols.Local.ConPty;
using OmniXterm.Protocols.Local.Shells;
using OmniXterm.Terminal.Core.Search;

namespace OmniXterm.UI.Controls.Terminal;

public sealed partial class TerminalHostView : UserControl, IAsyncDisposable
{
    private readonly TerminalSessionController _sessionController;
    private readonly IncrementalSearchSession _searchSession;

    private bool _syncingScrollBar;
    private int _disposed;

    public TerminalHostView()
        : this(new TerminalSessionController())
    {
    }

    public TerminalHostView(TerminalSessionController sessionController)
    {
        ArgumentNullException.ThrowIfNull(sessionController);
        InitializeComponent();
        AutomationProperties.SetAutomationId(this, "TerminalHostView");
        AutomationProperties.SetName(this, "Terminal Host");

        _sessionController = sessionController;
        _searchSession = new IncrementalSearchSession(_sessionController.ScreenBuffer);

        Terminal.ScreenBuffer = _sessionController.ScreenBuffer;
        Terminal.HighlightEngine = _sessionController.HighlightEngine;

        WireEvents();
        AddHandler(KeyDownEvent, OnHostKeyDown, RoutingStrategies.Tunnel);
        SyncScrollBar();
    }

    public TerminalControl TerminalControl => Terminal;

    public TerminalSearchBar SearchBarControl => SearchBar;

    public TerminalSessionController SessionController => _sessionController;

    public IncrementalSearchSession SearchSession => _searchSession;

    public bool HasActiveSession => _sessionController.HasActiveSession;

    public bool HasAttachedSession => _sessionController.HasAttachedSession;

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public event Action<string>? TitleChanged;

    public event Action<string>? WorkingDirectoryChanged;

    public event Action<int>? SessionExited;

    public event Func<TerminalHostView, ValueTask>? DisposingAsync;

    public event Action<TerminalHostView>? DisposingSync;

    public void FeedOutput(ReadOnlySpan<byte> utf8Bytes)
    {
        if (IsDisposed)
        {
            return;
        }

        _sessionController.FeedOutput(utf8Bytes);
    }

    public async Task StartLocalShellAsync(
        ILocalShellDetector? detector = null,
        IPtySessionFactory? factory = null,
        CancellationToken ct = default)
    {
        if (IsDisposed)
        {
            return;
        }

        ILocalShellDetector shellDetector = detector ?? new WindowsLocalShellDetector();
        IReadOnlyList<LocalShellInfo> shells = await shellDetector.DetectAsync(ct).ConfigureAwait(true);
        LocalShellInfo? selected = shells.FirstOrDefault(s => s.IsDefault) ?? shells.FirstOrDefault();
        if (selected is null || IsDisposed)
        {
            return;
        }

        await StartShellAsync(selected, factory, ct).ConfigureAwait(true);
    }

    public async Task StartShellAsync(
        LocalShellInfo shell,
        IPtySessionFactory? factory = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(shell);
        if (IsDisposed)
        {
            return;
        }

        IPtySessionFactory sessionFactory = factory ?? new ConPtySessionFactory();
        IPtySession session = sessionFactory.Create(PtyOptions.FromShell(shell));
        if (IsDisposed)
        {
            await session.DisposeAsync().ConfigureAwait(false);
            return;
        }

        await _sessionController.AttachAndStartAsync(session, ct).ConfigureAwait(true);
    }

    public void DisposeSyncResources()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        DisposingSync?.Invoke(this);
        DetachUiResources();
        _sessionController.DisposeSyncResources();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Func<TerminalHostView, ValueTask>? disposingAsync = DisposingAsync;
        if (disposingAsync is not null)
        {
            foreach (Delegate handler in disposingAsync.GetInvocationList())
            {
                await ((Func<TerminalHostView, ValueTask>)handler)(this).ConfigureAwait(false);
            }
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            DetachUiResources();
        }
        else
        {
            await Dispatcher.UIThread.InvokeAsync(DetachUiResources).GetTask().ConfigureAwait(false);
        }

        await _sessionController.DisposeAsync().ConfigureAwait(false);
    }

    private void DetachUiResources()
    {
        UnwireEvents();
        Terminal.StopTimers();
        Terminal.IsSearchActive = false;
        Terminal.ClearSearchResults();
        Terminal.ScreenBuffer = null;
        Terminal.HighlightEngine = null;
    }

    private void WireEvents()
    {
        Terminal.InputGenerated += OnTerminalInputGenerated;
        Terminal.GridSizeChanged += OnTerminalGridSizeChanged;
        Terminal.ScrollOffsetChanged += OnTerminalScrollOffsetChanged;
        Terminal.SearchRequested += OpenSearch;
        Terminal.SearchNavigationRequested += NavigateSearch;

        SearchBar.QueryChanged += OnSearchQueryChanged;
        SearchBar.NextRequested += OnSearchNextRequested;
        SearchBar.PreviousRequested += OnSearchPreviousRequested;
        SearchBar.CloseRequested += CloseSearch;

        _sessionController.OutputProcessed += OnSessionOutputProcessed;
        _sessionController.TitleChanged += OnSessionTitleChanged;
        _sessionController.WorkingDirectoryChanged += OnSessionWorkingDirectoryChanged;
        _sessionController.SynchronizedOutputChanged += OnSynchronizedOutputChanged;
        _sessionController.LoggingStateChanged += OnSessionLoggingStateChanged;
        _sessionController.SessionExited += OnSessionExited;
    }

    private void UnwireEvents()
    {
        Terminal.InputGenerated -= OnTerminalInputGenerated;
        Terminal.GridSizeChanged -= OnTerminalGridSizeChanged;
        Terminal.ScrollOffsetChanged -= OnTerminalScrollOffsetChanged;
        Terminal.SearchRequested -= OpenSearch;
        Terminal.SearchNavigationRequested -= NavigateSearch;

        SearchBar.QueryChanged -= OnSearchQueryChanged;
        SearchBar.NextRequested -= OnSearchNextRequested;
        SearchBar.PreviousRequested -= OnSearchPreviousRequested;
        SearchBar.CloseRequested -= CloseSearch;

        _sessionController.OutputProcessed -= OnSessionOutputProcessed;
        _sessionController.TitleChanged -= OnSessionTitleChanged;
        _sessionController.WorkingDirectoryChanged -= OnSessionWorkingDirectoryChanged;
        _sessionController.SynchronizedOutputChanged -= OnSynchronizedOutputChanged;
        _sessionController.LoggingStateChanged -= OnSessionLoggingStateChanged;
        _sessionController.SessionExited -= OnSessionExited;
    }

    private void OnTerminalInputGenerated(ReadOnlyMemory<byte> data)
    {
        _ = ForwardInputAsync(data);
    }

    private void OnTerminalGridSizeChanged(int columns, int rows)
    {
        _ = ForwardResizeAsync(columns, rows);
    }

    private async Task ForwardInputAsync(ReadOnlyMemory<byte> data)
    {
        try
        {
            await _sessionController.SendInputAsync(data).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed forwarding terminal input: {ex.Message}");
        }
    }

    private async Task ForwardResizeAsync(int columns, int rows)
    {
        try
        {
            await _sessionController.ResizeAsync(columns, rows).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed resizing terminal session: {ex.Message}");
        }
    }

    private void OnTerminalScrollOffsetChanged(long _) => SyncScrollBar();

    private void OnSessionOutputProcessed()
    {
        if (IsDisposed)
        {
            return;
        }

        SyncScrollBar();
        if (SearchBar.IsVisible && !string.IsNullOrEmpty(SearchBar.QueryText))
        {
            _searchSession.Refresh();
            ApplySearchStateToTerminal(_searchSession.CurrentMatch, scrollToMatch: false);
        }

        Terminal.NotifyBufferUpdated();
        Terminal.RequestRedraw();
    }

    private void OnScrollBarValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncingScrollBar || IsDisposed)
        {
            return;
        }

        long maxScrollback = _sessionController.ScreenBuffer.ScrollbackLines;
        long value = Math.Clamp((long)Math.Round(e.NewValue), 0, maxScrollback);
        Terminal.ScrollOffset = maxScrollback - value;
    }

    private void SyncScrollBar()
    {
        if (IsDisposed)
        {
            return;
        }

        _syncingScrollBar = true;
        try
        {
            long maxScrollback = _sessionController.ScreenBuffer.ScrollbackLines;
            ScrollbackBar.Maximum = maxScrollback;
            ScrollbackBar.ViewportSize = Math.Max(1, _sessionController.ScreenBuffer.Rows);
            ScrollbackBar.Value = Math.Clamp(maxScrollback - Terminal.ScrollOffset, 0, maxScrollback);
        }
        finally
        {
            _syncingScrollBar = false;
        }
    }

    private void OnSessionTitleChanged(string title)
    {
        ApplyTerminalAccessibleTitle(title);
        TitleChanged?.Invoke(title);
    }

    private void OnSessionWorkingDirectoryChanged(string cwd) => WorkingDirectoryChanged?.Invoke(cwd);

    private void OnSessionExited(int exitCode) => SessionExited?.Invoke(exitCode);
}
