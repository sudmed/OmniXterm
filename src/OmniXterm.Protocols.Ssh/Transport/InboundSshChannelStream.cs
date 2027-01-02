using System.Diagnostics;
using System.Threading.Channels;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Connection;

namespace OmniXterm.Protocols.Ssh.Transport;

internal sealed class InboundSshChannelStream : Stream
{
    private const uint InitialLocalWindowSize = 1024 * 1024;
    private const uint LocalMaxPacketSize = 32_768;
    private const uint WindowAdjustThreshold = 256 * 1024;

    private readonly ISshChannelSession _session;
    private readonly uint _localChannelNumber;
    private readonly uint _remoteChannelNumber;
    private readonly uint _remoteMaxPacketSize;
    private readonly Channel<byte[]> _inbound = Channel.CreateUnbounded<byte[]>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _windowAvailable = new(0, int.MaxValue);

    private long _remoteWindowSize;
    private uint _pendingWindowAdjust;
    private byte[]? _currentChunk;
    private int _currentOffset;
    private int _writeUsers = 1;
    private int _remoteClosed;
    private int _closed;

    private InboundSshChannelStream(
        ISshChannelSession session,
        uint localChannelNumber,
        uint remoteChannelNumber,
        uint remoteInitialWindow,
        uint remoteMaxPacketSize)
    {
        _session = session;
        _localChannelNumber = localChannelNumber;
        _remoteChannelNumber = remoteChannelNumber;
        _remoteWindowSize = remoteInitialWindow;
        _remoteMaxPacketSize = Math.Max(1024u, remoteMaxPacketSize);
    }

    public static InboundSshChannelStream Accept(Session session, ChannelOpenMessage openMessage) =>
        Accept(new SshNetChannelSessionAdapter(session), openMessage);

    public static InboundSshChannelStream Accept(ISshChannelSession session, ChannelOpenMessage openMessage)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(openMessage);
        uint localChannel = session.AllocateChannelNumber();
        var stream = new InboundSshChannelStream(
            session,
            localChannel,
            openMessage.LocalChannelNumber,
            openMessage.InitialWindowSize,
            openMessage.MaximumPacketSize);

        stream.SubscribeSessionEvents();
        try
        {
            session.SendMessage(
                new ChannelOpenConfirmationMessage(
                    openMessage.LocalChannelNumber,
                    InitialLocalWindowSize,
                    LocalMaxPacketSize,
                    localChannel));
        }
        catch
        {
            stream.Dispose();
            throw;
        }

        return stream;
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

        if (_currentChunk is null || _currentOffset >= _currentChunk.Length)
        {
            if (!await _inbound.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return 0;
            }

            if (!_inbound.Reader.TryRead(out _currentChunk))
            {
                return 0;
            }

            _currentOffset = 0;
        }

        int toCopy = Math.Min(_currentChunk.Length - _currentOffset, buffer.Length);
        _currentChunk.AsMemory(_currentOffset, toCopy).CopyTo(buffer);
        _currentOffset += toCopy;
        if (_currentOffset >= _currentChunk.Length)
        {
            _currentChunk = null;
            _currentOffset = 0;
        }

        uint pending = Interlocked.Add(ref _pendingWindowAdjust, (uint)toCopy);
        if (pending >= WindowAdjustThreshold && Volatile.Read(ref _closed) == 0 && _session.IsConnected)
        {
            uint toSend = Interlocked.Exchange(ref _pendingWindowAdjust, 0);
            if (toSend > 0)
            {
                _session.TrySendMessage(new ChannelWindowAdjustMessage(_remoteChannelNumber, toSend));
            }
        }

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
            throw new ObjectDisposedException(nameof(InboundSshChannelStream));
        }

        bool lockHeld = false;
        try
        {
            await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            lockHeld = true;
            await WriteChunksLockedAsync(buffer, cancellationToken).ConfigureAwait(false);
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

    private async ValueTask WriteChunksLockedAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _closed) != 0, this);
            if (Volatile.Read(ref _remoteClosed) != 0 || !_session.IsConnected)
            {
                throw new IOException("Inbound SSH channel or session is closed.");
            }

            long window = Volatile.Read(ref _remoteWindowSize);
            if (window <= 0)
            {
                await _windowAvailable.WaitAsync(cancellationToken).ConfigureAwait(false);
                continue;
            }

            int take = (int)Math.Min(Math.Min(buffer.Length - offset, _remoteMaxPacketSize), window);
            if (Interlocked.CompareExchange(ref _remoteWindowSize, window - take, window) != window)
            {
                continue;
            }

            byte[] chunk = buffer.Slice(offset, take).ToArray();
            _session.SendMessage(new ChannelDataMessage(_remoteChannelNumber, chunk));
            offset += take;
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
        _inbound.Writer.TryComplete();
        if (disposing && _session.IsConnected)
        {
            _session.TrySendMessage(new ChannelEofMessage(_remoteChannelNumber));
            _session.TrySendMessage(new ChannelCloseMessage(_remoteChannelNumber));
        }

        Volatile.Write(ref _remoteClosed, 1);
        SignalWindow();
        ExitWrite();
        base.Dispose(disposing);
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

    private void SubscribeSessionEvents()
    {
        _session.ChannelDataReceived += OnData;
        _session.ChannelWindowAdjustReceived += OnWindowAdjust;
        _session.ChannelEofReceived += OnEof;
        _session.ChannelCloseReceived += OnClose;
        _session.Disconnected += OnDisconnected;
    }

    private void UnsubscribeSessionEvents()
    {
        _session.ChannelDataReceived -= OnData;
        _session.ChannelWindowAdjustReceived -= OnWindowAdjust;
        _session.ChannelEofReceived -= OnEof;
        _session.ChannelCloseReceived -= OnClose;
        _session.Disconnected -= OnDisconnected;
    }

    private void OnData(object? sender, MessageEventArgs<ChannelDataMessage> e)
    {
        if (e.Message.LocalChannelNumber != _localChannelNumber || Volatile.Read(ref _closed) != 0)
        {
            return;
        }

        byte[] copy = new byte[e.Message.Size];
        Buffer.BlockCopy(e.Message.Data, e.Message.Offset, copy, 0, e.Message.Size);
        _inbound.Writer.TryWrite(copy);
    }

    private void OnWindowAdjust(object? sender, MessageEventArgs<ChannelWindowAdjustMessage> e)
    {
        if (e.Message.LocalChannelNumber == _localChannelNumber)
        {
            Interlocked.Add(ref _remoteWindowSize, e.Message.BytesToAdd);
            SignalWindow();
        }
    }

    private void OnEof(object? sender, MessageEventArgs<ChannelEofMessage> e)
    {
        if (e.Message.LocalChannelNumber == _localChannelNumber)
        {
            _inbound.Writer.TryComplete();
        }
    }

    private void OnClose(object? sender, MessageEventArgs<ChannelCloseMessage> e)
    {
        if (e.Message.LocalChannelNumber == _localChannelNumber)
        {
            Volatile.Write(ref _remoteClosed, 1);
            _inbound.Writer.TryComplete();
            SignalWindow();
        }
    }

    private void OnDisconnected(object? sender, EventArgs e)
    {
        Volatile.Write(ref _remoteClosed, 1);
        _inbound.Writer.TryComplete();
        SignalWindow();
    }

    private void SignalWindow()
    {
        try
        {
            _windowAvailable.Release();
        }
        catch (ObjectDisposedException ex)
        {
            Debug.WriteLine($"Inbound SSH channel window semaphore already disposed: {ex.Message}");
        }
        catch (SemaphoreFullException ex)
        {
            Debug.WriteLine($"Inbound SSH channel window semaphore already signaled: {ex.Message}");
        }
    }
}
