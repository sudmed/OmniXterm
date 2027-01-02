using System.Buffers.Binary;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Connection;

namespace OmniXterm.Protocols.Ssh.Transport;

internal sealed partial class BoundedSshExecChannel
{
    private void SubscribeEvents()
    {
        _session.ChannelOpenConfirmationReceived += OnOpenConfirmation;
        _session.ChannelOpenFailureReceived += OnOpenFailure;
        _session.ChannelSuccessReceived += OnChannelSuccess;
        _session.ChannelFailureReceived += OnChannelFailure;
        _session.ChannelDataReceived += OnChannelData;
        _session.ChannelExtendedDataReceived += OnChannelExtendedData;
        _session.ChannelRequestReceived += OnChannelRequest;
        _session.ChannelEofReceived += OnChannelEof;
        _session.ChannelCloseReceived += OnChannelClose;
        _session.Disconnected += OnSessionDisconnected;
    }

    private void UnsubscribeEvents()
    {
        _session.ChannelOpenConfirmationReceived -= OnOpenConfirmation;
        _session.ChannelOpenFailureReceived -= OnOpenFailure;
        _session.ChannelSuccessReceived -= OnChannelSuccess;
        _session.ChannelFailureReceived -= OnChannelFailure;
        _session.ChannelDataReceived -= OnChannelData;
        _session.ChannelExtendedDataReceived -= OnChannelExtendedData;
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
            _openTcs.TrySetException(new SshException(
                $"SSH exec channel open failed ({e.Message.ReasonCode}): {e.Message.Description}"));
        }
    }

    private void OnChannelSuccess(object? sender, MessageEventArgs<ChannelSuccessMessage> e)
    {
        if (e.Message.LocalChannelNumber == _localChannelNumber)
        {
            _execReplyTcs.TrySetResult(true);
        }
    }

    private void OnChannelFailure(object? sender, MessageEventArgs<ChannelFailureMessage> e)
    {
        if (e.Message.LocalChannelNumber == _localChannelNumber)
        {
            _execReplyTcs.TrySetResult(false);
        }
    }

    private void OnChannelData(object? sender, MessageEventArgs<ChannelDataMessage> e)
    {
        if (e.Message.LocalChannelNumber == _localChannelNumber)
        {
            CaptureChunk(_stdout, e.Message.Data, e.Message.Offset, e.Message.Size);
        }
    }

    private void OnChannelExtendedData(object? sender, MessageEventArgs<ChannelExtendedDataMessage> e)
    {
        if (e.Message.LocalChannelNumber == _localChannelNumber && e.Message.DataTypeCode == 1)
        {
            CaptureChunk(_stderr, e.Message.Data, 0, e.Message.Data.Length);
        }
    }

    private void OnChannelRequest(object? sender, MessageEventArgs<ChannelRequestMessage> e)
    {
        if (e.Message.LocalChannelNumber == _localChannelNumber
            && string.Equals(e.Message.RequestName, "exit-status", StringComparison.Ordinal)
            && e.Message.RequestData is { Length: >= 5 })
        {
            int status = (int)BinaryPrimitives.ReadUInt32BigEndian(e.Message.RequestData.AsSpan(1, 4));
            Volatile.Write(ref _exitCode, status);
        }
    }

    private void OnChannelEof(object? sender, MessageEventArgs<ChannelEofMessage> e)
    {
        if (e.Message.LocalChannelNumber == _localChannelNumber
            && Interlocked.Exchange(ref _eofSent, 1) == 0
            && Volatile.Read(ref _closed) == 0
            && Volatile.Read(ref _remoteChannelAssigned) != 0
            && _session.IsConnected)
        {
            SshNetInteropBridge.TrySendMessage(_session, new ChannelEofMessage(_remoteChannelNumber));
        }
    }

    private void OnChannelClose(object? sender, MessageEventArgs<ChannelCloseMessage> e)
    {
        if (e.Message.LocalChannelNumber == _localChannelNumber)
        {
            CloseChannel(sendEofIfNotSent: false);
            _doneTcs.TrySetResult(true);
        }
    }

    private void OnSessionDisconnected(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref _truncated) != 0)
        {
            _doneTcs.TrySetResult(true);
            return;
        }

        _openTcs.TrySetException(new IOException("SSH session disconnected before exec channel opened."));
        _execReplyTcs.TrySetException(new IOException("SSH session disconnected before exec request completed."));
        _doneTcs.TrySetException(new IOException("SSH session disconnected during command execution."));
    }
}
