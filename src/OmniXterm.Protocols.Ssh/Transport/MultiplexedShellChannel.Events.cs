using System.Buffers.Binary;
using Renci.SshNet;
using Renci.SshNet.Messages.Connection;

namespace OmniXterm.Protocols.Ssh.Transport;

internal sealed partial class MultiplexedShellChannel
{
    private void SubscribeSessionEvents()
    {
        _session.ChannelOpenConfirmationReceived += OnOpenConfirmation;
        _session.ChannelOpenFailureReceived += OnOpenFailure;
        _session.ChannelSuccessReceived += OnChannelSuccess;
        _session.ChannelFailureReceived += OnChannelFailure;
        _session.ChannelDataReceived += OnChannelData;
        _session.ChannelExtendedDataReceived += OnChannelExtendedData;
        _session.ChannelWindowAdjustReceived += OnWindowAdjust;
        _session.ChannelRequestReceived += OnChannelRequest;
        _session.ChannelEofReceived += OnChannelEof;
        _session.ChannelCloseReceived += OnChannelClose;
        _session.Disconnected += OnSessionDisconnected;
    }

    private void UnsubscribeSessionEvents()
    {
        _session.ChannelOpenConfirmationReceived -= OnOpenConfirmation;
        _session.ChannelOpenFailureReceived -= OnOpenFailure;
        _session.ChannelSuccessReceived -= OnChannelSuccess;
        _session.ChannelFailureReceived -= OnChannelFailure;
        _session.ChannelDataReceived -= OnChannelData;
        _session.ChannelExtendedDataReceived -= OnChannelExtendedData;
        _session.ChannelWindowAdjustReceived -= OnWindowAdjust;
        _session.ChannelRequestReceived -= OnChannelRequest;
        _session.ChannelEofReceived -= OnChannelEof;
        _session.ChannelCloseReceived -= OnChannelClose;
        _session.Disconnected -= OnSessionDisconnected;
    }

    private void OnOpenConfirmation(object? sender, MessageEventArgs<ChannelOpenConfirmationMessage> e)
    {
        if (e.Message.LocalChannelNumber == _localChannelNumber)
        {
            _openTcs.TrySetResult(e.Message);
        }
    }

    private void OnOpenFailure(object? sender, MessageEventArgs<ChannelOpenFailureMessage> e)
    {
        if (e.Message.LocalChannelNumber == _localChannelNumber)
        {
            _openTcs.TrySetException(new Renci.SshNet.Common.SshException(
                $"SSH session channel open failed ({e.Message.ReasonCode}): {e.Message.Description}"));
        }
    }

    private void OnChannelSuccess(object? sender, MessageEventArgs<ChannelSuccessMessage> e)
    {
        if (e.Message.LocalChannelNumber == _localChannelNumber)
        {
            Volatile.Read(ref _pendingRequestTcs)?.TrySetResult(true);
        }
    }

    private void OnChannelFailure(object? sender, MessageEventArgs<ChannelFailureMessage> e)
    {
        if (e.Message.LocalChannelNumber == _localChannelNumber)
        {
            Volatile.Read(ref _pendingRequestTcs)?.TrySetResult(false);
        }
    }

    private void OnChannelData(object? sender, MessageEventArgs<ChannelDataMessage> e)
    {
        if (e.Message.LocalChannelNumber != _localChannelNumber || Volatile.Read(ref _closed) != 0)
        {
            return;
        }

        byte[] copy = new byte[e.Message.Size];
        Buffer.BlockCopy(e.Message.Data, e.Message.Offset, copy, 0, e.Message.Size);
        EmitOutputAndAdjustWindow(copy);
    }

    private void OnChannelExtendedData(object? sender, MessageEventArgs<ChannelExtendedDataMessage> e)
    {
        if (e.Message.LocalChannelNumber != _localChannelNumber || Volatile.Read(ref _closed) != 0)
        {
            return;
        }

        EmitOutputAndAdjustWindow(e.Message.Data.ToArray());
    }

    private void EmitOutputAndAdjustWindow(byte[] payload)
    {
        DataReceived?.Invoke(payload);
        uint accumulated = Interlocked.Add(ref _pendingWindowAdjust, (uint)payload.Length);
        if (accumulated >= WindowAdjustThreshold && Volatile.Read(ref _closed) == 0 && _session.IsConnected)
        {
            uint toSend = Interlocked.Exchange(ref _pendingWindowAdjust, 0);
            if (toSend > 0)
            {
                SshNetInteropBridge.TrySendMessage(_session, new ChannelWindowAdjustMessage(_remoteChannelNumber, toSend));
            }
        }
    }

    private void OnWindowAdjust(object? sender, MessageEventArgs<ChannelWindowAdjustMessage> e)
    {
        if (e.Message.LocalChannelNumber == _localChannelNumber)
        {
            Interlocked.Add(ref _remoteWindowSize, e.Message.BytesToAdd);
            SignalWindow();
        }
    }

    private void OnChannelRequest(object? sender, MessageEventArgs<ChannelRequestMessage> e)
    {
        if (e.Message.LocalChannelNumber != _localChannelNumber)
        {
            return;
        }

        if (string.Equals(e.Message.RequestName, "exit-status", StringComparison.Ordinal)
            && e.Message.RequestData is { Length: >= 5 })
        {
            int status = (int)BinaryPrimitives.ReadUInt32BigEndian(e.Message.RequestData.AsSpan(1, 4));
            Volatile.Write(ref _exitCode, status);
            Volatile.Write(ref _hasExitCode, 1);
        }
    }

    private void OnChannelEof(object? sender, MessageEventArgs<ChannelEofMessage> e)
    {
        if (e.Message.LocalChannelNumber == _localChannelNumber)
        {
            CloseInternal(sendCloseToServer: true);
        }
    }

    private void OnChannelClose(object? sender, MessageEventArgs<ChannelCloseMessage> e)
    {
        if (e.Message.LocalChannelNumber == _localChannelNumber)
        {
            CloseInternal(sendCloseToServer: false);
        }
    }

    private void OnSessionDisconnected(object? sender, EventArgs e) =>
        CloseInternal(sendCloseToServer: false);
}
