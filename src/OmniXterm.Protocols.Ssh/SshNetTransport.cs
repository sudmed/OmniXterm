using System.Diagnostics;
using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Pool;
using OmniXterm.Protocols.Ssh.Reconnect;
using OmniXterm.Protocols.Ssh.Transport;
using ContractISftpClient = OmniXterm.Contracts.Protocols.ISftpClient;

namespace OmniXterm.Protocols.Ssh;

public sealed partial class SshNetTransport : ISshMultiplexedTransport
{
    private readonly SshConnectionPool _pool;
    private readonly bool _ownsPool;
    private readonly SshReconnectPolicy _reconnectPolicy;
    private readonly Func<SshProxyCommandConsentChallenge, Task<bool>>? _proxyCommandConsentCallback;
    private readonly Func<SshAgentSignRequest, Task<bool>>? _agentConfirmationCallback;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);

    private SshConnectionOptions? _options;
    private Func<HostKeyChallenge, Task<HostKeyDecision>>? _hostKeyVerifier;
    private Func<string, string, bool, Task<string?>>? _interactivePrompt;
    private SshSessionLease? _lease;
    private MultiplexedShellChannel? _shellChannel;
    private CancellationTokenSource _generationCts = new();
    private CancellationTokenSource? _reconnectLoopCts;
    private Task? _reconnectLoopTask;
    private TaskCompletionSource<bool>? _retryNowSignal;

    private int _columns = 80;
    private int _rows = 24;
    private int _shellStarted;
    private int _connectionGeneration;
    private int _intentionalClose;
    private int _exitedRaised;
    private int _disposed;
    private int _exitCode;
    private int _hasExitCode;

    public SshNetTransport(
        SshConnectionPool? connectionPool = null,
        SshReconnectPolicy? reconnectPolicy = null,
        Func<SshProxyCommandConsentChallenge, Task<bool>>? proxyCommandConsentCallback = null,
        Func<SshAgentSignRequest, Task<bool>>? agentConfirmationCallback = null)
    {
        SessionId = $"ssh-{Guid.NewGuid():N}";
        _pool = connectionPool ?? new SshConnectionPool();
        _ownsPool = connectionPool is null;
        _reconnectPolicy = reconnectPolicy ?? new SshReconnectPolicy();
        _proxyCommandConsentCallback = proxyCommandConsentCallback;
        _agentConfirmationCallback = agentConfirmationCallback;
    }

    public string SessionId { get; }

    public bool IsConnected => Volatile.Read(ref _disposed) == 0 && _lease is { IsConnected: true };

    public bool IsRunning => IsConnected && Volatile.Read(ref _shellChannel) is { IsOpen: true };

    public int? ProcessId => null;

    public int? ExitCode => Volatile.Read(ref _hasExitCode) != 0 ? Volatile.Read(ref _exitCode) : null;

    public string? TransportLeaseKey => _lease?.LeaseKey;

    public int ActiveLeaseRefCount => _lease?.RefCount ?? 0;

    public event Action<ReadOnlyMemory<byte>>? DataReceived;

    public event Action<int>? Exited;

    public event Action<bool, string?>? ConnectionStateChanged;

    public event Func<SshChannelOpenContext, Stream, CancellationToken, Task>? X11ChannelOpened;

    public event Func<SshChannelOpenContext, Stream, CancellationToken, Task>? AgentChannelOpened;

    public event Action<string>? HardDisconnected;

    public event Action<SshReconnectEventArgs>? ReconnectStateChanged;

    public async Task ConnectAsync(
        SshConnectionOptions options,
        Func<HostKeyChallenge, Task<HostKeyDecision>> hostKeyVerifier,
        Func<string, string, bool, Task<string?>> interactivePrompt,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(hostKeyVerifier);
        ArgumentNullException.ThrowIfNull(interactivePrompt);

        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            _options = options;
            _hostKeyVerifier = hostKeyVerifier;
            _interactivePrompt = interactivePrompt;

            SshSessionLease lease = await _pool.AcquireLeaseAsync(
                options,
                hostKeyVerifier,
                interactivePrompt,
                _proxyCommandConsentCallback,
                forceNewConnection: false,
                ct).ConfigureAwait(false);

            await AttachLeaseLockedAsync(lease).ConfigureAwait(false);
            ConnectionStateChanged?.Invoke(true, null);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task StartAsync(int columns, int rows, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        Volatile.Write(ref _columns, Math.Max(1, columns));
        Volatile.Write(ref _rows, Math.Max(1, rows));
        Volatile.Write(ref _shellStarted, 1);

        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            if (_lease is null || !_lease.IsConnected)
            {
                throw new InvalidOperationException("SSH transport must be connected before starting a shell.");
            }

            await OpenShellChannelLockedAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        // Zero-Replay Invariant: never buffer or replay keystrokes while disconnected/reconnecting.
        if (data.IsEmpty || Volatile.Read(ref _disposed) != 0 || !IsRunning)
        {
            return;
        }

        int generation = Volatile.Read(ref _connectionGeneration);
        MultiplexedShellChannel? channel = Volatile.Read(ref _shellChannel);
        CancellationTokenSource genCts = Volatile.Read(ref _generationCts);
        if (channel is null || !channel.IsOpen)
        {
            return;
        }

        try
        {
            if (genCts.IsCancellationRequested)
            {
                return;
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, genCts.Token);
            if (Volatile.Read(ref _connectionGeneration) != generation || !IsRunning)
            {
                return;
            }

            await channel.WriteAsync(data, linked.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            Debug.WriteLine($"Discarded outbound SSH input during disconnect/close: {ex.Message}");
        }
    }

    public async Task ResizeAsync(int columns, int rows, CancellationToken ct = default)
    {
        if (columns < 1 || rows < 1 || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        Volatile.Write(ref _columns, columns);
        Volatile.Write(ref _rows, rows);

        MultiplexedShellChannel? channel = Volatile.Read(ref _shellChannel);
        if (channel is { IsOpen: true })
        {
            await channel.ResizeAsync(columns, rows, ct).ConfigureAwait(false);
        }
    }

    public Task<ContractISftpClient> OpenSftpAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        SshSessionLease lease = RequireActiveLease();
        return lease.Session.OpenSftpAsync(_pool, ct);
    }

    public Task<IScpClient> OpenScpAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        SshSessionLease lease = RequireActiveLease();
        return lease.Session.OpenScpAsync(_pool, ct);
    }

    public Task<SshExecResult> ExecuteCommandAsync(
        string command,
        TimeSpan timeout,
        int maxOutputBytes = 65_536,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        SshSessionLease lease = RequireActiveLease();
        return lease.Session.ExecuteCommandAsync(command, timeout, maxOutputBytes, ct);
    }

    public Task<Stream> OpenDirectTcpipStreamAsync(string targetHost, int targetPort, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        SshSessionLease lease = RequireActiveLease();
        return lease.Session.OpenDirectTcpipStreamAsync(targetHost, targetPort, ct);
    }

    public async Task TerminateAsync(CancellationToken ct = default)
    {
        Interlocked.Exchange(ref _intentionalClose, 1);
        CancelGenerationWrites();
        await CancelReconnectAsync().ConfigureAwait(false);

        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await DetachShellLockedAsync().ConfigureAwait(false);
            await DetachLeaseLockedAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }

        ConnectionStateChanged?.Invoke(false, "Disconnected by user.");
        RaiseExitedOnce(Volatile.Read(ref _exitCode));
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Interlocked.Exchange(ref _intentionalClose, 1);
        CancelGenerationWrites();
        await CancelReconnectAsync().ConfigureAwait(false);

        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await DetachShellLockedAsync().ConfigureAwait(false);
            await DetachLeaseLockedAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }

        if (_ownsPool)
        {
            await _pool.DisposeAsync().ConfigureAwait(false);
        }

        _generationCts.Dispose();
        _lifecycleGate.Dispose();
    }
}
