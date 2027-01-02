using System.Diagnostics;
using System.Threading.Channels;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Connection;

namespace OmniXterm.Protocols.Ssh.Transport;

internal sealed partial class DirectTcpipChannelStream : Stream
{
    private const uint InitialLocalWindowSize = 2 * 1024 * 1024;
    private const uint LocalMaxPacketSize = 32_768;
    private const uint WindowAdjustThreshold = 512 * 1024;

    private readonly ISshChannelSession _session;
    private readonly uint _localChannelNumber;
    private readonly Channel<byte[]> _inbound = Channel.CreateUnbounded<byte[]>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly TaskCompletionSource<ChannelOpenConfirmationMessage> _openTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _windowAvailable = new(0, int.MaxValue);

    private uint _remoteChannelNumber;
    private int _remoteChannelAssigned;
    private uint _remoteMaxPacketSize = 32_768;
    private long _remoteWindowSize;
    private uint _pendingWindowAdjust;
    private byte[]? _currentReadChunk;
    private int _currentReadOffset;
    private int _writeUsers = 1;
    private int _remoteClosed;
    private int _closed;
    private int _eofSent;

    private DirectTcpipChannelStream(ISshChannelSession session, uint localChannelNumber)
    {
        _session = session;
        _localChannelNumber = localChannelNumber;
    }

    public static Task<DirectTcpipChannelStream> OpenAsync(
        Session session,
        string targetHost,
        int targetPort,
        CancellationToken ct) =>
        OpenAsync(new SshNetChannelSessionAdapter(session), targetHost, targetPort, ct);

    public static async Task<DirectTcpipChannelStream> OpenAsync(
        ISshChannelSession session,
        string targetHost,
        int targetPort,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetHost);
        ArgumentOutOfRangeException.ThrowIfLessThan(targetPort, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(targetPort, 65535);

        uint localChannel = session.AllocateChannelNumber();
        var stream = new DirectTcpipChannelStream(session, localChannel);
        stream.SubscribeSessionEvents();

        try
        {
            var openInfo = new DirectTcpipChannelOpenInfo(targetHost, (uint)targetPort);
            var openMsg = new ChannelOpenMessage(localChannel, InitialLocalWindowSize, LocalMaxPacketSize, openInfo);
            session.SendMessage(openMsg);

            ChannelOpenConfirmationMessage confirm = await stream._openTcs.Task.WaitAsync(ct).ConfigureAwait(false);
            stream.InitializeRemoteChannel(confirm);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public override bool CanRead => Volatile.Read(ref _closed) == 0;

    public override bool CanSeek => false;

    public override bool CanWrite => Volatile.Read(ref _closed) == 0;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.IsEmpty)
        {
            return 0;
        }

        if (_currentReadChunk is null || _currentReadOffset >= _currentReadChunk.Length)
        {
            if (!await _inbound.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return 0;
            }

            if (!_inbound.Reader.TryRead(out _currentReadChunk))
            {
                return 0;
            }

            _currentReadOffset = 0;
        }

        int available = _currentReadChunk.Length - _currentReadOffset;
        int toCopy = Math.Min(available, buffer.Length);
        _currentReadChunk.AsMemory(_currentReadOffset, toCopy).CopyTo(buffer);
        _currentReadOffset += toCopy;

        if (_currentReadOffset >= _currentReadChunk.Length)
        {
            _currentReadChunk = null;
            _currentReadOffset = 0;
        }

        ReplenishLocalWindow((uint)toCopy);
        return toCopy;
    }

    public override void Write(byte[] buffer, int offset, int count) =>
        WriteAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.IsEmpty)
        {
            return;
        }

        if (!TryEnterWrite())
        {
            throw new ObjectDisposedException(nameof(DirectTcpipChannelStream));
        }

        bool lockHeld = false;
        try
        {
            await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            lockHeld = true;

            int offset = 0;
            while (offset < buffer.Length)
            {
                ThrowIfWriteUnavailable();
                int chunkLen = await ReserveRemoteWindowAsync(buffer.Length - offset, cancellationToken)
                    .ConfigureAwait(false);
                byte[] payload = buffer.Slice(offset, chunkLen).ToArray();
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

    public override void Flush()
    {
    }

    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            base.Dispose(disposing);
            return;
        }

        UnsubscribeSessionEvents();
        _openTcs.TrySetCanceled();
        _inbound.Writer.TryComplete();

        if (disposing && _session.IsConnected && Volatile.Read(ref _remoteChannelAssigned) != 0)
        {
            if (Interlocked.Exchange(ref _eofSent, 1) == 0)
            {
                _session.TrySendMessage(new ChannelEofMessage(_remoteChannelNumber));
            }

            _session.TrySendMessage(new ChannelCloseMessage(_remoteChannelNumber));
        }

        Volatile.Write(ref _remoteClosed, 1);
        ReleaseWindowWaiters();
        ExitWrite();
        base.Dispose(disposing);
    }

    private void InitializeRemoteChannel(ChannelOpenConfirmationMessage confirm)
    {
        _remoteChannelNumber = confirm.RemoteChannelNumber;
        _remoteMaxPacketSize = Math.Max(1024u, confirm.MaximumPacketSize);
        Interlocked.Exchange(ref _remoteWindowSize, confirm.InitialWindowSize);
        Volatile.Write(ref _remoteChannelAssigned, 1);
    }

    private async Task<int> ReserveRemoteWindowAsync(int desired, CancellationToken ct)
    {
        while (true)
        {
            ThrowIfWriteUnavailable();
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

    private void ThrowIfWriteUnavailable()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _closed) != 0, this);
        if (Volatile.Read(ref _remoteClosed) != 0 || !_session.IsConnected)
        {
            throw new IOException("Underlying SSH direct-tcpip channel or session is closed.");
        }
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
            _windowAvailable.Dispose();
        }
    }

    private void ReplenishLocalWindow(uint consumedBytes)
    {
        if (Volatile.Read(ref _closed) != 0 || !_session.IsConnected)
        {
            return;
        }

        uint accumulated = Interlocked.Add(ref _pendingWindowAdjust, consumedBytes);
        if (accumulated < WindowAdjustThreshold)
        {
            return;
        }

        uint toSend = Interlocked.Exchange(ref _pendingWindowAdjust, 0);
        if (toSend > 0)
        {
            _session.TrySendMessage(new ChannelWindowAdjustMessage(_remoteChannelNumber, toSend));
        }
    }

    private void ReleaseWindowWaiters()
    {
        try
        {
            _windowAvailable.Release();
        }
        catch (ObjectDisposedException ex)
        {
            Debug.WriteLine($"DirectTcpip window semaphore already disposed: {ex.Message}");
        }
        catch (SemaphoreFullException ex)
        {
            Debug.WriteLine($"DirectTcpip window semaphore already signaled: {ex.Message}");
        }
    }
}
