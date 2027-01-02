using System.Diagnostics;
using System.Security.Cryptography;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Connection;

namespace OmniXterm.Protocols.Ssh.Transport;

internal sealed partial class MultiplexedShellChannel : IAsyncDisposable
{
    private const uint InitialLocalWindowSize = 2 * 1024 * 1024;
    private const uint LocalMaxPacketSize = 32_768;
    private const uint WindowAdjustThreshold = 512 * 1024;

    private readonly ISshChannelSession _session;
    private readonly uint _localChannelNumber;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _requestLock = new(1, 1);
    private readonly SemaphoreSlim _windowAvailable = new(0, int.MaxValue);
    private readonly TaskCompletionSource<ChannelOpenConfirmationMessage> _openTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private TaskCompletionSource<bool>? _pendingRequestTcs;
    private uint _remoteChannelNumber;
    private int _remoteChannelAssigned;
    private uint _remoteMaxPacketSize = 32_768;
    private long _remoteWindowSize;
    private uint _pendingWindowAdjust;
    private int _writeUsers = 1;
    private int _exitCode;
    private int _hasExitCode;
    private int _closed;

    private MultiplexedShellChannel(ISshChannelSession session, uint localChannelNumber)
    {
        _session = session;
        _localChannelNumber = localChannelNumber;
    }

    public bool IsOpen => Volatile.Read(ref _closed) == 0 && _session.IsConnected;

    public int? ExitCode => Volatile.Read(ref _hasExitCode) != 0 ? Volatile.Read(ref _exitCode) : null;

    public event Action<ReadOnlyMemory<byte>>? DataReceived;

    public event Action<int>? Closed;

    public static Task<MultiplexedShellChannel> OpenAsync(
        Session session,
        int columns,
        int rows,
        bool forwardX11,
        bool forwardAgent,
        CancellationToken ct) =>
        OpenAsync(new SshNetChannelSessionAdapter(session), columns, rows, forwardX11, forwardAgent, ct);

    public static async Task<MultiplexedShellChannel> OpenAsync(
        ISshChannelSession session,
        int columns,
        int rows,
        bool forwardX11,
        bool forwardAgent,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);
        uint localChannel = session.AllocateChannelNumber();
        var channel = new MultiplexedShellChannel(session, localChannel);
        channel.SubscribeSessionEvents();

        try
        {
            await channel.OpenRemoteChannelAsync(ct).ConfigureAwait(false);
            await channel.InitializeInteractiveShellAsync(columns, rows, forwardX11, forwardAgent, ct)
                .ConfigureAwait(false);
            return channel;
        }
        catch
        {
            await channel.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        if (data.IsEmpty || !IsOpen || !TryEnterWrite())
        {
            return;
        }

        bool lockHeld = false;
        try
        {
            await _writeLock.WaitAsync(ct).ConfigureAwait(false);
            lockHeld = true;

            int offset = 0;
            while (offset < data.Length)
            {
                if (!IsOpen)
                {
                    throw new IOException("SSH shell channel is closed.");
                }

                int chunkLen = await ReserveRemoteWindowAsync(data.Length - offset, ct).ConfigureAwait(false);
                byte[] payload = data.Slice(offset, chunkLen).ToArray();
                _session.SendMessage(new ChannelDataMessage(_remoteChannelNumber, payload));
                offset += chunkLen;
            }
        }
        finally
        {
            if (lockHeld)
            {
                _writeLock.Release();
            }

            ExitWrite();
        }
    }

    public Task ResizeAsync(int columns, int rows, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!IsOpen || columns < 1 || rows < 1)
        {
            return Task.CompletedTask;
        }

        var request = new WindowChangeChannelRequestInfo((uint)columns, (uint)rows);
        _session.TrySendMessage(new ChannelRequestMessage(_remoteChannelNumber, request));
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        CloseInternal(sendCloseToServer: true);
        return ValueTask.CompletedTask;
    }

    private async Task OpenRemoteChannelAsync(CancellationToken ct)
    {
        var openMsg = new ChannelOpenMessage(
            _localChannelNumber,
            InitialLocalWindowSize,
            LocalMaxPacketSize,
            new SessionChannelOpenInfoPayload());
        _session.SendMessage(openMsg);

        ChannelOpenConfirmationMessage confirm = await _openTcs.Task.WaitAsync(ct).ConfigureAwait(false);
        _remoteChannelNumber = confirm.RemoteChannelNumber;
        _remoteMaxPacketSize = Math.Max(1024u, confirm.MaximumPacketSize);
        Interlocked.Exchange(ref _remoteWindowSize, confirm.InitialWindowSize);
        Volatile.Write(ref _remoteChannelAssigned, 1);
    }

    private async Task InitializeInteractiveShellAsync(
        int columns,
        int rows,
        bool forwardX11,
        bool forwardAgent,
        CancellationToken ct)
    {
        if (forwardX11)
        {
            string cookieHex = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            _ = await SendRequestAsync(
                new X11ForwardRequestInfo(false, "MIT-MAGIC-COOKIE-1", cookieHex, 0, wantReply: true),
                ct).ConfigureAwait(false);
        }

        if (forwardAgent)
        {
            _ = await SendRequestAsync(new AuthAgentForwardRequestInfo(wantReply: true), ct)
                .ConfigureAwait(false);
        }

        bool ptyAccepted = await SendRequestAsync(
            new PtyChannelRequestInfo("xterm-256color", (uint)Math.Max(1, columns), (uint)Math.Max(1, rows)),
            ct).ConfigureAwait(false);
        if (!ptyAccepted)
        {
            throw new SshException("Remote SSH server rejected pseudo-terminal (pty-req) allocation.");
        }

        bool shellAccepted = await SendRequestAsync(new ShellChannelRequestInfo(), ct).ConfigureAwait(false);
        if (!shellAccepted)
        {
            throw new SshException("Remote SSH server rejected interactive shell request.");
        }
    }

    private async Task<bool> SendRequestAsync(RequestInfo requestInfo, CancellationToken ct)
    {
        await _requestLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _pendingRequestTcs, tcs);
            _session.SendMessage(new ChannelRequestMessage(_remoteChannelNumber, requestInfo));
            return await tcs.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _pendingRequestTcs, null);
            _requestLock.Release();
        }
    }

    private async Task<int> ReserveRemoteWindowAsync(int desired, CancellationToken ct)
    {
        while (true)
        {
            if (!IsOpen)
            {
                throw new IOException("SSH shell channel closed while waiting for flow-control window.");
            }

            long current = Volatile.Read(ref _remoteWindowSize);
            if (current > 0)
            {
                int take = (int)Math.Min(Math.Min(desired, _remoteMaxPacketSize), current);
                if (Interlocked.CompareExchange(ref _remoteWindowSize, current - take, current) == current)
                {
                    return take;
                }

                continue;
            }

            await _windowAvailable.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    private void CloseInternal(bool sendCloseToServer)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        UnsubscribeSessionEvents();
        _openTcs.TrySetCanceled();
        Volatile.Read(ref _pendingRequestTcs)?.TrySetResult(false);

        if (sendCloseToServer && _session.IsConnected && Volatile.Read(ref _remoteChannelAssigned) != 0)
        {
            _session.TrySendMessage(new ChannelEofMessage(_remoteChannelNumber));
            _session.TrySendMessage(new ChannelCloseMessage(_remoteChannelNumber));
        }

        SignalWindow();
        Closed?.Invoke(Volatile.Read(ref _exitCode));
        ExitWrite();
    }

    private bool TryEnterWrite()
    {
        while (true)
        {
            int current = Volatile.Read(ref _writeUsers);
            if (current <= 0 || Volatile.Read(ref _closed) != 0)
            {
                return false;
            }

            if (Interlocked.CompareExchange(ref _writeUsers, current + 1, current) == current)
            {
                return true;
            }
        }
    }

    private void ExitWrite()
    {
        if (Interlocked.Decrement(ref _writeUsers) == 0)
        {
            _writeLock.Dispose();
            _requestLock.Dispose();
            _windowAvailable.Dispose();
        }
    }

    private void SignalWindow()
    {
        try
        {
            _windowAvailable.Release();
        }
        catch (ObjectDisposedException ex)
        {
            Debug.WriteLine($"Shell channel window semaphore already disposed: {ex.Message}");
        }
        catch (SemaphoreFullException ex)
        {
            Debug.WriteLine($"Shell channel window semaphore already signaled: {ex.Message}");
        }
    }
}
