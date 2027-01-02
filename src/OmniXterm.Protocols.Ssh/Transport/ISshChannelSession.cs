using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Messages;
using Renci.SshNet.Messages.Connection;

namespace OmniXterm.Protocols.Ssh.Transport;

internal interface ISshChannelSession
{
    bool IsConnected { get; }

    event EventHandler<MessageEventArgs<ChannelOpenConfirmationMessage>>? ChannelOpenConfirmationReceived;

    event EventHandler<MessageEventArgs<ChannelOpenFailureMessage>>? ChannelOpenFailureReceived;

    event EventHandler<MessageEventArgs<ChannelSuccessMessage>>? ChannelSuccessReceived;

    event EventHandler<MessageEventArgs<ChannelFailureMessage>>? ChannelFailureReceived;

    event EventHandler<MessageEventArgs<ChannelDataMessage>>? ChannelDataReceived;

    event EventHandler<MessageEventArgs<ChannelExtendedDataMessage>>? ChannelExtendedDataReceived;

    event EventHandler<MessageEventArgs<ChannelWindowAdjustMessage>>? ChannelWindowAdjustReceived;

    event EventHandler<MessageEventArgs<ChannelRequestMessage>>? ChannelRequestReceived;

    event EventHandler<MessageEventArgs<ChannelEofMessage>>? ChannelEofReceived;

    event EventHandler<MessageEventArgs<ChannelCloseMessage>>? ChannelCloseReceived;

    event EventHandler<EventArgs>? Disconnected;

    event EventHandler<ExceptionEventArgs>? ErrorOccured;

    uint AllocateChannelNumber();

    void SendMessage(Message message);

    bool TrySendMessage(Message message);
}

internal sealed class SshNetChannelSessionAdapter : ISshChannelSession
{
    private readonly Session _session;

    public SshNetChannelSessionAdapter(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
    }

    public bool IsConnected => _session.IsConnected;

    public event EventHandler<MessageEventArgs<ChannelOpenConfirmationMessage>>? ChannelOpenConfirmationReceived
    {
        add => _session.ChannelOpenConfirmationReceived += value;
        remove => _session.ChannelOpenConfirmationReceived -= value;
    }

    public event EventHandler<MessageEventArgs<ChannelOpenFailureMessage>>? ChannelOpenFailureReceived
    {
        add => _session.ChannelOpenFailureReceived += value;
        remove => _session.ChannelOpenFailureReceived -= value;
    }

    public event EventHandler<MessageEventArgs<ChannelSuccessMessage>>? ChannelSuccessReceived
    {
        add => _session.ChannelSuccessReceived += value;
        remove => _session.ChannelSuccessReceived -= value;
    }

    public event EventHandler<MessageEventArgs<ChannelFailureMessage>>? ChannelFailureReceived
    {
        add => _session.ChannelFailureReceived += value;
        remove => _session.ChannelFailureReceived -= value;
    }

    public event EventHandler<MessageEventArgs<ChannelDataMessage>>? ChannelDataReceived
    {
        add => _session.ChannelDataReceived += value;
        remove => _session.ChannelDataReceived -= value;
    }

    public event EventHandler<MessageEventArgs<ChannelExtendedDataMessage>>? ChannelExtendedDataReceived
    {
        add => _session.ChannelExtendedDataReceived += value;
        remove => _session.ChannelExtendedDataReceived -= value;
    }

    public event EventHandler<MessageEventArgs<ChannelWindowAdjustMessage>>? ChannelWindowAdjustReceived
    {
        add => _session.ChannelWindowAdjustReceived += value;
        remove => _session.ChannelWindowAdjustReceived -= value;
    }

    public event EventHandler<MessageEventArgs<ChannelRequestMessage>>? ChannelRequestReceived
    {
        add => _session.ChannelRequestReceived += value;
        remove => _session.ChannelRequestReceived -= value;
    }

    public event EventHandler<MessageEventArgs<ChannelEofMessage>>? ChannelEofReceived
    {
        add => _session.ChannelEofReceived += value;
        remove => _session.ChannelEofReceived -= value;
    }

    public event EventHandler<MessageEventArgs<ChannelCloseMessage>>? ChannelCloseReceived
    {
        add => _session.ChannelCloseReceived += value;
        remove => _session.ChannelCloseReceived -= value;
    }

    public event EventHandler<EventArgs>? Disconnected
    {
        add => _session.Disconnected += value;
        remove => _session.Disconnected -= value;
    }

    public event EventHandler<ExceptionEventArgs>? ErrorOccured
    {
        add => _session.ErrorOccured += value;
        remove => _session.ErrorOccured -= value;
    }

    public uint AllocateChannelNumber() => SshNetInteropBridge.AllocateChannelNumber(_session);

    public void SendMessage(Message message) => SshNetInteropBridge.SendMessage(_session, message);

    public bool TrySendMessage(Message message) => SshNetInteropBridge.TrySendMessage(_session, message);
}
