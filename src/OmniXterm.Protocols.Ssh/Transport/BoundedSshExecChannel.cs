using System.Text;
using OmniXterm.Contracts.Protocols;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Connection;

namespace OmniXterm.Protocols.Ssh.Transport;

internal sealed partial class BoundedSshExecChannel
{
    private const uint LocalMaxPacketSize = 32_768;
    private const uint MaxInitialWindowSize = 131_072;
    private const uint WindowAdjustChunk = 32_768;

    private readonly ISshChannelSession _session;
    private readonly uint _localChannelNumber;
    private readonly int _maxOutputBytes;
    private readonly Lock _bufferGate = new();
    private readonly MemoryStream _stdout = new();
    private readonly MemoryStream _stderr = new();
    private readonly TaskCompletionSource<ChannelOpenConfirmationMessage> _openTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _execReplyTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _doneTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private uint _remoteChannelNumber;
    private int _remoteChannelAssigned;
    private int _totalCapturedBytes;
    private uint _pendingWindowAdjust;
    private int _truncated;
    private int _exitCode = -1;
    private int _eofSent;
    private int _closeSent;
    private int _closed;
    private bool _buffersDisposed;

    private BoundedSshExecChannel(ISshChannelSession session, uint localChannelNumber, int maxOutputBytes)
    {
        _session = session;
        _localChannelNumber = localChannelNumber;
        _maxOutputBytes = maxOutputBytes;
    }

    public static Task<SshExecResult> ExecuteAsync(
        Session session,
        string command,
        TimeSpan timeout,
        int maxOutputBytes,
        CancellationToken ct) =>
        ExecuteAsync(new SshNetChannelSessionAdapter(session), command, timeout, maxOutputBytes, ct);

    public static async Task<SshExecResult> ExecuteAsync(
        ISshChannelSession session,
        string command,
        TimeSpan timeout,
        int maxOutputBytes,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxOutputBytes, 1);

        uint localChannel = session.AllocateChannelNumber();
        var channel = new BoundedSshExecChannel(session, localChannel, maxOutputBytes);
        return await channel.RunAsync(command, timeout, ct).ConfigureAwait(false);
    }

    internal static string DecodeUtf8Trimmed(ReadOnlySpan<byte> data, bool wasTruncated)
    {
        if (data.IsEmpty)
        {
            return string.Empty;
        }

        int len = wasTruncated ? TrimIncompleteTrailingUtf8(data) : data.Length;
        return Encoding.UTF8.GetString(data[..len]);
    }

    private async Task<SshExecResult> RunAsync(string command, TimeSpan timeout, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timeout > TimeSpan.Zero)
        {
            timeoutCts.CancelAfter(timeout);
        }

        CancellationToken effectiveCt = timeoutCts.Token;
        SubscribeEvents();
        try
        {
            await OpenChannelAsync(effectiveCt).ConfigureAwait(false);
            await SendExecRequestAsync(command, effectiveCt).ConfigureAwait(false);
            await _doneTcs.Task.WaitAsync(effectiveCt).ConfigureAwait(false);
            return BuildResult();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeout > TimeSpan.Zero)
        {
            CloseChannel(sendEofIfNotSent: true);
            throw new TimeoutException($"SSH exec command timed out after {timeout.TotalMilliseconds:F0} ms.");
        }
        catch
        {
            CloseChannel(sendEofIfNotSent: true);
            throw;
        }
        finally
        {
            CloseChannel(sendEofIfNotSent: false);
            UnsubscribeEvents();
            DisposeBuffers();
        }
    }

    private async Task OpenChannelAsync(CancellationToken ct)
    {
        uint initialWindow = (uint)Math.Clamp((long)_maxOutputBytes + 4096L, LocalMaxPacketSize, MaxInitialWindowSize);
        var openMsg = new ChannelOpenMessage(
            _localChannelNumber,
            initialWindow,
            LocalMaxPacketSize,
            new SessionChannelOpenInfoPayload());
        _session.SendMessage(openMsg);

        ChannelOpenConfirmationMessage confirm = await _openTcs.Task.WaitAsync(ct).ConfigureAwait(false);
        _remoteChannelNumber = confirm.RemoteChannelNumber;
        Volatile.Write(ref _remoteChannelAssigned, 1);
    }

    private async Task SendExecRequestAsync(string command, CancellationToken ct)
    {
        var request = new ExecChannelRequestInfo(command);
        _session.SendMessage(new ChannelRequestMessage(_remoteChannelNumber, request));
        bool accepted = await _execReplyTcs.Task.WaitAsync(ct).ConfigureAwait(false);
        if (!accepted)
        {
            throw new SshException("Remote SSH server rejected the exec channel request.");
        }
    }

    private SshExecResult BuildResult()
    {
        bool truncated = Volatile.Read(ref _truncated) != 0;
        byte[] outBytes;
        byte[] errBytes;
        lock (_bufferGate)
        {
            outBytes = _buffersDisposed ? [] : _stdout.ToArray();
            errBytes = _buffersDisposed ? [] : _stderr.ToArray();
        }

        string stdout = DecodeUtf8Trimmed(outBytes, truncated);
        string stderr = DecodeUtf8Trimmed(errBytes, truncated);
        return new SshExecResult(Volatile.Read(ref _exitCode), stdout, stderr, truncated);
    }

    private void CaptureChunk(MemoryStream target, byte[] data, int offset, int count)
    {
        if (count <= 0 || Volatile.Read(ref _closed) != 0)
        {
            return;
        }

        bool hitCap;
        uint windowToAdjust;
        lock (_bufferGate)
        {
            if (_buffersDisposed || Volatile.Read(ref _closed) != 0)
            {
                return;
            }

            hitCap = CaptureChunkLocked(target, data, offset, count, out windowToAdjust);
        }

        if (hitCap)
        {
            Volatile.Write(ref _truncated, 1);
            CloseChannel(sendEofIfNotSent: true);
            _doneTcs.TrySetResult(true);
            return;
        }

        if (windowToAdjust > 0 && Volatile.Read(ref _closed) == 0 && _session.IsConnected)
        {
            _session.TrySendMessage(new ChannelWindowAdjustMessage(_remoteChannelNumber, windowToAdjust));
        }
    }

    private bool CaptureChunkLocked(MemoryStream target, byte[] data, int offset, int count, out uint windowToAdjust)
    {
        windowToAdjust = 0;
        int remaining = _maxOutputBytes - _totalCapturedBytes;
        if (remaining <= 0)
        {
            return true;
        }

        int toCopy = Math.Min(count, remaining);
        target.Write(data, offset, toCopy);
        _totalCapturedBytes += toCopy;

        if (toCopy < count)
        {
            return true;
        }

        _pendingWindowAdjust += (uint)toCopy;
        int remainingBudget = _maxOutputBytes - _totalCapturedBytes;
        if (_pendingWindowAdjust >= WindowAdjustChunk && remainingBudget > 0)
        {
            windowToAdjust = Math.Min(_pendingWindowAdjust, (uint)remainingBudget);
            _pendingWindowAdjust = 0;
        }

        return false;
    }

    private void CloseChannel(bool sendEofIfNotSent)
    {
        Interlocked.Exchange(ref _closed, 1);
        if (!_session.IsConnected || Volatile.Read(ref _remoteChannelAssigned) == 0)
        {
            return;
        }

        if (sendEofIfNotSent && Interlocked.Exchange(ref _eofSent, 1) == 0)
        {
            _session.TrySendMessage(new ChannelEofMessage(_remoteChannelNumber));
        }

        // RFC 4254 §5.3: both endpoints must send SSH_MSG_CHANNEL_CLOSE exactly once to release server session slots.
        if (Interlocked.Exchange(ref _closeSent, 1) == 0)
        {
            _session.TrySendMessage(new ChannelCloseMessage(_remoteChannelNumber));
        }
    }

    private void DisposeBuffers()
    {
        lock (_bufferGate)
        {
            if (_buffersDisposed)
            {
                return;
            }

            _buffersDisposed = true;
            _stdout.Dispose();
            _stderr.Dispose();
        }
    }

    private static int TrimIncompleteTrailingUtf8(ReadOnlySpan<byte> data)
    {
        int len = data.Length;
        int scan = Math.Min(3, len);
        for (int back = 1; back <= scan; back++)
        {
            byte b = data[len - back];
            if ((b & 0b1100_0000) == 0b1000_0000)
            {
                continue;
            }

            int expectedLen = (b & 0b1000_0000) == 0 ? 1
                : (b & 0b1110_0000) == 0b1100_0000 ? 2
                : (b & 0b1111_0000) == 0b1110_0000 ? 3
                : (b & 0b1111_1000) == 0b1111_0000 ? 4
                : 1;

            return back < expectedLen ? len - back : len;
        }

        return len;
    }
}
