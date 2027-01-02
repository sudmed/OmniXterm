using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Protocols.Local.ConPty;
using OmniXterm.Protocols.Local.Shells;
using OmniXterm.UI.Controls.Terminal;

namespace OmniXterm.UI.Controls.Layout;

internal sealed partial class WorkspacePaneSessionManager
{
    private static readonly object StartedMarker = new();

    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly ConcurrentDictionary<int, Task> _pendingStarts = new();
    private readonly ConditionalWeakTable<TerminalHostView, object> _startedHosts = new();
    private readonly object _shellGate = new();

    private ILocalShellDetector _shellDetector = new WindowsLocalShellDetector();
    private IPtySessionFactory _ptySessionFactory = new ConPtySessionFactory();
    private IReadOnlyList<LocalShellInfo> _detectedShells = [];
    private LocalShellInfo? _selectedDefaultShell;
    private Task<IReadOnlyList<LocalShellInfo>>? _activeDetectionTask;
    private int _startSequence;
    private int _disposed;
    private int _ctsDisposed;

    public ILocalShellDetector ShellDetector
    {
        get => _shellDetector;
        set
        {
            _shellDetector = value ?? new WindowsLocalShellDetector();
            lock (_shellGate)
            {
                _activeDetectionTask = null;
            }
        }
    }

    public IPtySessionFactory PtySessionFactory
    {
        get => _ptySessionFactory;
        set => _ptySessionFactory = value ?? new ConPtySessionFactory();
    }

    public bool AutoStartSessions { get; set; }

    public IReadOnlyList<LocalShellInfo> DetectedShells => _detectedShells;

    public LocalShellInfo? SelectedDefaultShell
    {
        get => _selectedDefaultShell;
        set
        {
            if (Equals(_selectedDefaultShell, value))
            {
                return;
            }

            _selectedDefaultShell = value;
            SelectedDefaultShellChanged?.Invoke(_selectedDefaultShell);
        }
    }

    public bool HasPendingStarts => !_pendingStarts.IsEmpty;

    public event Action<IReadOnlyList<LocalShellInfo>>? DetectedShellsChanged;

    public event Action<LocalShellInfo?>? SelectedDefaultShellChanged;

    public void ApplyShellSnapshot(IReadOnlyList<LocalShellInfo> shells, LocalShellInfo? selectedDefault)
    {
        ArgumentNullException.ThrowIfNull(shells);
        _detectedShells = shells.ToArray();
        _selectedDefaultShell = ResolveDefaultShell(_detectedShells, selectedDefault);
        DetectedShellsChanged?.Invoke(_detectedShells);
        SelectedDefaultShellChanged?.Invoke(_selectedDefaultShell);
    }

    public Task<IReadOnlyList<LocalShellInfo>> RefreshShellsAsync(CancellationToken ct = default)
    {
        if (IsDisposed)
        {
            return Task.FromResult<IReadOnlyList<LocalShellInfo>>([]);
        }

        Task<IReadOnlyList<LocalShellInfo>> detectionTask;
        lock (_shellGate)
        {
            if (IsDisposed)
            {
                return Task.FromResult<IReadOnlyList<LocalShellInfo>>([]);
            }

            if (_activeDetectionTask is { IsCompleted: false } existing)
            {
                detectionTask = existing;
            }
            else
            {
                detectionTask = DetectAndPublishShellsAsync(ct);
                _activeDetectionTask = detectionTask;
            }
        }

        return detectionTask;
    }

    public void MarkHostExternallyManaged(TerminalHostView host)
    {
        ArgumentNullException.ThrowIfNull(host);
        _startedHosts.TryAdd(host, StartedMarker);
    }

    public Task BeginStartPaneSession(TerminalHostView host, LocalShellInfo? explicitShell = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (!AutoStartSessions || IsDisposed || host.HasAttachedSession)
        {
            return Task.CompletedTask;
        }

        if (!_startedHosts.TryAdd(host, StartedMarker))
        {
            return Task.CompletedTask;
        }

        int token = Interlocked.Increment(ref _startSequence);
        Task startTask = StartPaneSessionCoreAsync(host, explicitShell, token);
        _pendingStarts[token] = startTask;
        if (startTask.IsCompleted)
        {
            _pendingStarts.TryRemove(token, out _);
        }

        return startTask;
    }

    public async Task EnsureTabsStartedAsync(IEnumerable<WorkspaceTab> tabs, CancellationToken ct = default)
    {
        if (!AutoStartSessions || IsDisposed)
        {
            return;
        }

        var tasks = new List<Task>();
        foreach (WorkspaceTab tab in tabs)
        {
            foreach (TerminalHostView host in tab.Hosts.Values)
            {
                if (!host.HasAttachedSession)
                {
                    tasks.Add(BeginStartPaneSession(host));
                }
            }
        }

        if (tasks.Count > 0)
        {
            await Task.WhenAll(tasks).WaitAsync(ct).ConfigureAwait(true);
        }
    }

    public void CancelSync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        TryCancelLifetimeCts();
        DisposeLifetimeCtsOnce();
    }

    public async Task CancelAndDrainAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            TryCancelLifetimeCts();
        }

        Task? detectionTask;
        lock (_shellGate)
        {
            detectionTask = _activeDetectionTask;
        }

        var drainTasks = new List<Task>(_pendingStarts.Values);
        if (detectionTask is not null)
        {
            drainTasks.Add(detectionTask);
        }

        if (drainTasks.Count > 0)
        {
            try
            {
                await Task.WhenAll(drainTasks).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Ignoring pending pane startup error during disposal: {ex.Message}");
            }
        }

        DisposeLifetimeCtsOnce();
    }

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    private void TryCancelLifetimeCts()
    {
        if (Volatile.Read(ref _ctsDisposed) != 0)
        {
            return;
        }

        try
        {
            _lifetimeCts.Cancel();
        }
        catch (ObjectDisposedException ex)
        {
            Debug.WriteLine($"Lifetime cancellation token already disposed: {ex.Message}");
        }
    }

    private void DisposeLifetimeCtsOnce()
    {
        if (Interlocked.Exchange(ref _ctsDisposed, 1) == 0)
        {
            _lifetimeCts.Dispose();
        }
    }

    private async Task<IReadOnlyList<LocalShellInfo>> DetectAndPublishShellsAsync(CancellationToken ct)
    {
        IReadOnlyList<LocalShellInfo> shells;
        try
        {
            if (IsDisposed)
            {
                return [];
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token, ct);
            shells = await _shellDetector.DetectAsync(linked.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return _detectedShells;
        }
        catch (ObjectDisposedException ex)
        {
            Debug.WriteLine($"Local shell detection cancelled by manager disposal: {ex.Message}");
            return [];
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Local shell detection failed: {ex.Message}");
            return _detectedShells;
        }

        if (IsDisposed)
        {
            return _detectedShells;
        }

        _detectedShells = shells.ToArray();
        LocalShellInfo? resolvedDefault = ResolveDefaultShell(_detectedShells, _selectedDefaultShell);
        bool defaultChanged = !Equals(_selectedDefaultShell, resolvedDefault);
        _selectedDefaultShell = resolvedDefault;

        DetectedShellsChanged?.Invoke(_detectedShells);
        if (defaultChanged)
        {
            SelectedDefaultShellChanged?.Invoke(_selectedDefaultShell);
        }

        return _detectedShells;
    }

    private async Task StartPaneSessionCoreAsync(
        TerminalHostView host,
        LocalShellInfo? explicitShell,
        int trackingToken)
    {
        try
        {
            LocalShellInfo? shell = explicitShell ?? _selectedDefaultShell;
            if (shell is null)
            {
                IReadOnlyList<LocalShellInfo> detected = await RefreshShellsAsync(_lifetimeCts.Token).ConfigureAwait(true);
                shell = ResolveDefaultShell(detected, _selectedDefaultShell);
            }

            if (shell is null || IsDisposed || _lifetimeCts.IsCancellationRequested || host.HasAttachedSession)
            {
                return;
            }

            await host.StartShellAsync(shell, _ptySessionFactory, _lifetimeCts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            Debug.WriteLine("Pane PTY session startup cancelled.");
        }
        catch (ObjectDisposedException)
        {
            Debug.WriteLine("Pane disposed before PTY session finished starting.");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed starting pane PTY session: {ex.Message}");
        }
        finally
        {
            _pendingStarts.TryRemove(trackingToken, out _);
        }
    }

    private static LocalShellInfo? ResolveDefaultShell(
        IReadOnlyList<LocalShellInfo> shells,
        LocalShellInfo? currentSelection)
    {
        if (shells.Count == 0)
        {
            return currentSelection;
        }

        if (currentSelection is not null)
        {
            LocalShellInfo? matching = shells.FirstOrDefault(
                s => string.Equals(s.Id, currentSelection.Id, StringComparison.Ordinal));
            if (matching is not null)
            {
                return matching;
            }
        }

        return shells.FirstOrDefault(s => s.IsDefault) ?? shells[0];
    }
}
