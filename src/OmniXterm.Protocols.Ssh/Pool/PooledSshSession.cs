using System.Diagnostics;
using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Auth;
using OmniXterm.Protocols.Ssh.Scp;
using OmniXterm.Protocols.Ssh.Sftp;
using OmniXterm.Protocols.Ssh.Transport;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Connection;
using ContractISftpClient = OmniXterm.Contracts.Protocols.ISftpClient;

namespace OmniXterm.Protocols.Ssh.Pool;

internal sealed class SshSessionLease : IAsyncDisposable
{
    private readonly PooledSshSession _session;
    private readonly SshConnectionPool _pool;
    private int _released;

    public SshSessionLease(PooledSshSession session, SshConnectionPool pool)
    {
        _session = session;
        _pool = pool;
    }

    public string LeaseKey => _session.LeaseKey;

    public bool IsConnected => Volatile.Read(ref _released) == 0 && _session.IsConnected;

    public int RefCount => _session.RefCount;

    public PooledSshSession Session => _session;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _released, 1) != 0)
        {
            return;
        }

        await _pool.ReleaseLeaseAsync(_session).ConfigureAwait(false);
    }
}

internal sealed class PooledSshSession : IAsyncDisposable
{
    private readonly SshClient _client;
    private readonly Session _rawSession;
    private readonly SshAuthenticationBundle _authBundle;
    private readonly IAsyncDisposable? _transportBridge;
    private readonly SshSessionLease? _parentJumpLease;
    private readonly CancellationTokenSource _sessionCts = new();
    private int _refCount;
    private int _disposed;
    private int _disconnectRaised;

    public PooledSshSession(
        string leaseKey,
        SshClient client,
        SshAuthenticationBundle authBundle,
        IAsyncDisposable? transportBridge,
        SshSessionLease? parentJumpLease)
    {
        LeaseKey = leaseKey;
        _client = client;
        _rawSession = SshNetInteropBridge.GetSession(client);
        _authBundle = authBundle;
        _transportBridge = transportBridge;
        _parentJumpLease = parentJumpLease;

        _client.ErrorOccurred += OnClientErrorOccurred;
        _rawSession.Disconnected += OnRawSessionDisconnected;
        _rawSession.ChannelOpenReceived += OnChannelOpenReceived;
    }

    public string LeaseKey { get; }

    public int RefCount => Volatile.Read(ref _refCount);

    public bool IsConnected => Volatile.Read(ref _disposed) == 0 && _client.IsConnected && _rawSession.IsConnected;

    public event Action<string>? UnexpectedlyDisconnected;

    public event Func<SshChannelOpenContext, Stream, CancellationToken, Task>? X11ChannelOpened;

    public event Func<SshChannelOpenContext, Stream, CancellationToken, Task>? AgentChannelOpened;

    public bool TryAddRef()
    {
        while (true)
        {
            if (Volatile.Read(ref _disposed) != 0 || !_client.IsConnected)
            {
                return false;
            }

            int current = Volatile.Read(ref _refCount);
            if (current < 0)
            {
                return false;
            }

            if (Interlocked.CompareExchange(ref _refCount, current + 1, current) == current)
            {
                return true;
            }
        }
    }

    public int ReleaseRef() => Interlocked.Decrement(ref _refCount);

    public Task<MultiplexedShellChannel> OpenShellChannelAsync(
        int columns,
        int rows,
        bool forwardX11,
        bool forwardAgent,
        CancellationToken ct)
    {
        ThrowIfUnavailable();
        return MultiplexedShellChannel.OpenAsync(_rawSession, columns, rows, forwardX11, forwardAgent, ct);
    }

    public async Task<ContractISftpClient> OpenSftpAsync(SshConnectionPool pool, CancellationToken ct)
    {
        ThrowIfUnavailable();
        if (!TryAddRef())
        {
            throw new IOException("SSH session is closing and cannot open an SFTP channel.");
        }

        var sftpLease = new SshSessionLease(this, pool);
        SftpClient? sftpClient = null;
        try
        {
            sftpClient = SshNetInteropBridge.CreateMultiplexedSftpClient(_client.ConnectionInfo, _rawSession);
            await sftpClient.ConnectAsync(ct).ConfigureAwait(false);
            return new MultiplexedSftpClient(sftpClient, sftpLease);
        }
        catch
        {
            sftpClient?.Dispose();
            await sftpLease.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task<IScpClient> OpenScpAsync(SshConnectionPool pool, CancellationToken ct)
    {
        ThrowIfUnavailable();
        if (!TryAddRef())
        {
            throw new IOException("SSH session is closing and cannot open an SCP channel.");
        }

        var scpLease = new SshSessionLease(this, pool);
        ScpClient? scpClient = null;
        try
        {
            scpClient = SshNetInteropBridge.CreateMultiplexedScpClient(_client.ConnectionInfo, _rawSession);
            await scpClient.ConnectAsync(ct).ConfigureAwait(false);
            return new MultiplexedScpClient(scpClient, scpLease);
        }
        catch
        {
            scpClient?.Dispose();
            await scpLease.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task<SshExecResult> ExecuteCommandAsync(
        string command,
        TimeSpan timeout,
        int maxOutputBytes,
        CancellationToken ct)
    {
        ThrowIfUnavailable();
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxOutputBytes, 1);

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _sessionCts.Token);
        if (timeout > TimeSpan.Zero)
        {
            linkedCts.CancelAfter(timeout);
        }

        using SshCommand sshCommand = _client.CreateCommand(command);
        if (timeout > TimeSpan.Zero)
        {
            sshCommand.CommandTimeout = timeout;
        }

        await sshCommand.ExecuteAsync(linkedCts.Token).ConfigureAwait(false);
        (string stdout, bool outTrunc) = TruncateUtf8(sshCommand.Result ?? string.Empty, maxOutputBytes);
        (string stderr, bool errTrunc) = TruncateUtf8(sshCommand.Error ?? string.Empty, maxOutputBytes);
        return new SshExecResult(sshCommand.ExitStatus ?? -1, stdout, stderr, outTrunc || errTrunc);
    }

    public Task<Stream> OpenDirectTcpipStreamAsync(string targetHost, int targetPort, CancellationToken ct)
    {
        ThrowIfUnavailable();
        return OpenDirectTcpipCoreAsync(targetHost, targetPort, ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Volatile.Write(ref _refCount, -1);
        _client.ErrorOccurred -= OnClientErrorOccurred;
        _rawSession.Disconnected -= OnRawSessionDisconnected;
        _rawSession.ChannelOpenReceived -= OnChannelOpenReceived;

        try
        {
            await _sessionCts.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException ex)
        {
            Debug.WriteLine($"PooledSshSession CTS already disposed: {ex.Message}");
        }

        try
        {
            if (_client.IsConnected)
            {
                _client.Disconnect();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Ignoring SSH client disconnect error during disposal: {ex.Message}");
        }
        finally
        {
            _client.Dispose();
            _authBundle.Dispose();
        }

        if (_transportBridge is not null)
        {
            await _transportBridge.DisposeAsync().ConfigureAwait(false);
        }

        if (_parentJumpLease is not null)
        {
            await _parentJumpLease.DisposeAsync().ConfigureAwait(false);
        }

        _sessionCts.Dispose();
    }

    private async Task<Stream> OpenDirectTcpipCoreAsync(string targetHost, int targetPort, CancellationToken ct) =>
        await DirectTcpipChannelStream.OpenAsync(_rawSession, targetHost, targetPort, ct).ConfigureAwait(false);

    private void OnClientErrorOccurred(object? sender, ExceptionEventArgs e) =>
        RaiseUnexpectedDisconnect(e.Exception.Message);

    private void OnRawSessionDisconnected(object? sender, EventArgs e) =>
        RaiseUnexpectedDisconnect("Remote host closed the SSH connection.");

    private void RaiseUnexpectedDisconnect(string reason)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (Interlocked.Exchange(ref _disconnectRaised, 1) == 0)
        {
            UnexpectedlyDisconnected?.Invoke(reason);
        }
    }

    private void OnChannelOpenReceived(object? sender, MessageEventArgs<ChannelOpenMessage> e)
    {
        string channelType = Encoding.ASCII.GetString(e.Message.ChannelType);
        Func<SshChannelOpenContext, Stream, CancellationToken, Task>? handler = channelType switch
        {
            "x11" => X11ChannelOpened,
            "auth-agent@openssh.com" => AgentChannelOpened,
            _ => null,
        };

        if (handler is null)
        {
            return;
        }

        // Dispatch each inbound stream to a single active owner to prevent concurrent readers/writers
        // from corrupting the channel framing across multiplexed transport leases.
        Delegate[] subscribers = handler.GetInvocationList();
        var singleOwner = (Func<SshChannelOpenContext, Stream, CancellationToken, Task>)subscribers[^1];

        var context = new SshChannelOpenContext(channelType, null, 0, e.Message.LocalChannelNumber);
        InboundSshChannelStream stream = InboundSshChannelStream.Accept(_rawSession, e.Message);
        _ = DispatchChannelHookAsync(singleOwner, context, stream);
    }

    private async Task DispatchChannelHookAsync(
        Func<SshChannelOpenContext, Stream, CancellationToken, Task> handler,
        SshChannelOpenContext context,
        InboundSshChannelStream stream)
    {
        try
        {
            await handler(context, stream, _sessionCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"SSH channel hook '{context.ChannelType}' faulted: {ex.Message}");
        }
        finally
        {
            await stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void ThrowIfUnavailable()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (!_client.IsConnected)
        {
            throw new IOException("SSH session is not connected.");
        }
    }

    private static (string Value, bool Truncated) TruncateUtf8(string input, int maxBytes)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(input);
        if (bytes.Length <= maxBytes)
        {
            return (input, false);
        }

        return (Encoding.UTF8.GetString(bytes, 0, maxBytes), true);
    }
}
