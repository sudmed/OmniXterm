using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Connection;

namespace OmniXterm.Protocols.Ssh.Transport;

internal sealed partial class DirectTcpipChannelStream
{
    private void SubscribeSessionEvents()
    {
        _session.ChannelOpenConfirmationReceived += OnOpenConfirmation;
        _session.ChannelOpenFailureReceived += OnOpenFailure;
        _session.ChannelDataReceived += OnChannelData;
        _session.ChannelWindowAdjustReceived += OnWindowAdjust;
        _session.ChannelEofReceived += OnChannelEof;
        _session.ChannelCloseReceived += OnChannelClose;
        _session.Disconnected += OnSessionDisconnected;
        _session.ErrorOccured += OnSessionError;
    }

    private void UnsubscribeSessionEvents()
    {
        _session.ChannelOpenConfirmationReceived -= OnOpenConfirmation;
        _session.ChannelOpenFailureReceived -= OnOpenFailure;
        _session.ChannelDataReceived -= OnChannelData;
        _session.ChannelWindowAdjustReceived -= OnWindowAdjust;
        _session.ChannelEofReceived -= OnChannelEof;
        _session.ChannelCloseReceived -= OnChannelClose;
        _session.Disconnected -= OnSessionDisconnected;
        _session.ErrorOccured -= OnSessionError;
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
            _openTcs.TrySetException(new SshException(
                $"SSH direct-tcpip channel open failed ({e.Message.ReasonCode}): {e.Message.Description}"));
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
        _inbound.Writer.TryWrite(copy);
    }

    private void OnWindowAdjust(object? sender, MessageEventArgs<ChannelWindowAdjustMessage> e)
    {
        if (e.Message.LocalChannelNumber != _localChannelNumber)
        {
            return;
        }

        Interlocked.Add(ref _remoteWindowSize, e.Message.BytesToAdd);
        ReleaseWindowWaiters();
    }

    private void OnChannelEof(object? sender, MessageEventArgs<ChannelEofMessage> e)
    {
        if (e.Message.LocalChannelNumber == _localChannelNumber)
        {
            _inbound.Writer.TryComplete();
        }
    }

    private void OnChannelClose(object? sender, MessageEventArgs<ChannelCloseMessage> e)
    {
        if (e.Message.LocalChannelNumber == _localChannelNumber)
        {
            Volatile.Write(ref _remoteClosed, 1);
            _inbound.Writer.TryComplete();
            ReleaseWindowWaiters();
        }
    }

    private void OnSessionDisconnected(object? sender, EventArgs e)
    {
        Volatile.Write(ref _remoteClosed, 1);
        _openTcs.TrySetException(new IOException("SSH session disconnected before direct-tcpip channel opened."));
        _inbound.Writer.TryComplete();
        ReleaseWindowWaiters();
    }

    private void OnSessionError(object? sender, ExceptionEventArgs e)
    {
        Volatile.Write(ref _remoteClosed, 1);
        _openTcs.TrySetException(e.Exception);
        _inbound.Writer.TryComplete(e.Exception);
        ReleaseWindowWaiters();
    }
}
