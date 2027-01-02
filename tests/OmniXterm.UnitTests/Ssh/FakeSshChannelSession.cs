using System.Collections.Concurrent;
using OmniXterm.Protocols.Ssh.Transport;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Messages;
using Renci.SshNet.Messages.Connection;

namespace OmniXterm.UnitTests.Ssh;

internal sealed class FakeSshChannelSession : ISshChannelSession
{
    private uint _nextChannel = 10;

    public bool IsConnected { get; set; } = true;

    public bool HasActiveEventSubscribers =>
        ChannelOpenConfirmationReceived is not null
        || ChannelOpenFailureReceived is not null
        || ChannelSuccessReceived is not null
        || ChannelFailureReceived is not null
        || ChannelDataReceived is not null
        || ChannelExtendedDataReceived is not null
        || ChannelWindowAdjustReceived is not null
        || ChannelRequestReceived is not null
        || ChannelEofReceived is not null
        || ChannelCloseReceived is not null
        || Disconnected is not null
        || ErrorOccured is not null;

    public ConcurrentQueue<Message> SentMessages { get; } = new();

    public Action<Message>? OnMessageSent { get; set; }

    public event EventHandler<MessageEventArgs<ChannelOpenConfirmationMessage>>? ChannelOpenConfirmationReceived;

    public event EventHandler<MessageEventArgs<ChannelOpenFailureMessage>>? ChannelOpenFailureReceived;

    public event EventHandler<MessageEventArgs<ChannelSuccessMessage>>? ChannelSuccessReceived;

    public event EventHandler<MessageEventArgs<ChannelFailureMessage>>? ChannelFailureReceived;

    public event EventHandler<MessageEventArgs<ChannelDataMessage>>? ChannelDataReceived;

    public event EventHandler<MessageEventArgs<ChannelExtendedDataMessage>>? ChannelExtendedDataReceived;

    public event EventHandler<MessageEventArgs<ChannelWindowAdjustMessage>>? ChannelWindowAdjustReceived;

    public event EventHandler<MessageEventArgs<ChannelRequestMessage>>? ChannelRequestReceived;

    public event EventHandler<MessageEventArgs<ChannelEofMessage>>? ChannelEofReceived;

    public event EventHandler<MessageEventArgs<ChannelCloseMessage>>? ChannelCloseReceived;

    public event EventHandler<EventArgs>? Disconnected;

    public event EventHandler<ExceptionEventArgs>? ErrorOccured;

    public uint AllocateChannelNumber() => Interlocked.Increment(ref _nextChannel);

    public void SendMessage(Message message)
    {
        SentMessages.Enqueue(message);
        OnMessageSent?.Invoke(message);
    }

    public bool TrySendMessage(Message message)
    {
        if (!IsConnected)
        {
            return false;
        }

        SentMessages.Enqueue(message);
        OnMessageSent?.Invoke(message);
        return true;
    }

    public void EmitOpenConfirmation(ChannelOpenConfirmationMessage msg) =>
        ChannelOpenConfirmationReceived?.Invoke(this, new MessageEventArgs<ChannelOpenConfirmationMessage>(msg));

    public void EmitOpenFailure(ChannelOpenFailureMessage msg) =>
        ChannelOpenFailureReceived?.Invoke(this, new MessageEventArgs<ChannelOpenFailureMessage>(msg));

    public void EmitChannelSuccess(ChannelSuccessMessage msg) =>
        ChannelSuccessReceived?.Invoke(this, new MessageEventArgs<ChannelSuccessMessage>(msg));

    public void EmitChannelFailure(ChannelFailureMessage msg) =>
        ChannelFailureReceived?.Invoke(this, new MessageEventArgs<ChannelFailureMessage>(msg));

    public void EmitChannelData(ChannelDataMessage msg) =>
        ChannelDataReceived?.Invoke(this, new MessageEventArgs<ChannelDataMessage>(msg));

    public void EmitChannelExtendedData(ChannelExtendedDataMessage msg) =>
        ChannelExtendedDataReceived?.Invoke(this, new MessageEventArgs<ChannelExtendedDataMessage>(msg));

    public void EmitWindowAdjust(ChannelWindowAdjustMessage msg) =>
        ChannelWindowAdjustReceived?.Invoke(this, new MessageEventArgs<ChannelWindowAdjustMessage>(msg));

    public void EmitChannelRequest(ChannelRequestMessage msg) =>
        ChannelRequestReceived?.Invoke(this, new MessageEventArgs<ChannelRequestMessage>(msg));

    public void EmitChannelEof(ChannelEofMessage msg) =>
        ChannelEofReceived?.Invoke(this, new MessageEventArgs<ChannelEofMessage>(msg));

    public void EmitChannelClose(ChannelCloseMessage msg) =>
        ChannelCloseReceived?.Invoke(this, new MessageEventArgs<ChannelCloseMessage>(msg));

    public void EmitDisconnected()
    {
        IsConnected = false;
        Disconnected?.Invoke(this, EventArgs.Empty);
    }

    public void EmitError(Exception ex)
    {
        IsConnected = false;
        ErrorOccured?.Invoke(this, new ExceptionEventArgs(ex));
    }
}
