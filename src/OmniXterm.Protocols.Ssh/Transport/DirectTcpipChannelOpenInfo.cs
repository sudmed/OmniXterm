using System.Text;
using Renci.SshNet.Messages.Connection;

namespace OmniXterm.Protocols.Ssh.Transport;

internal sealed class DirectTcpipChannelOpenInfo : ChannelOpenInfo
{
    public const string ChannelName = "direct-tcpip";

    public DirectTcpipChannelOpenInfo(
        string hostToConnect,
        uint portToConnect,
        string originatorAddress = "127.0.0.1",
        uint originatorPort = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostToConnect);
        HostToConnect = hostToConnect;
        PortToConnect = portToConnect;
        OriginatorAddress = originatorAddress;
        OriginatorPort = originatorPort;
    }

    public override string ChannelType => ChannelName;

    public string HostToConnect { get; private set; }

    public uint PortToConnect { get; private set; }

    public string OriginatorAddress { get; private set; }

    public uint OriginatorPort { get; private set; }

    protected override void LoadData()
    {
        base.LoadData();
        HostToConnect = ReadString(Encoding.UTF8);
        PortToConnect = ReadUInt32();
        OriginatorAddress = ReadString(Encoding.UTF8);
        OriginatorPort = ReadUInt32();
    }

    protected override void SaveData()
    {
        base.SaveData();
        Write(HostToConnect, Encoding.UTF8);
        Write(PortToConnect);
        Write(OriginatorAddress, Encoding.UTF8);
        Write(OriginatorPort);
    }
}

internal sealed class SessionChannelOpenInfoPayload : ChannelOpenInfo
{
    public const string ChannelName = "session";

    public override string ChannelType => ChannelName;
}

internal sealed class AuthAgentForwardRequestInfo : RequestInfo
{
    public const string Name = "auth-agent-req@openssh.com";

    public AuthAgentForwardRequestInfo(bool wantReply = true)
    {
        WantReply = wantReply;
    }

    public override string RequestName => Name;
}

internal sealed class X11ForwardRequestInfo : RequestInfo
{
    public const string Name = "x11-req";

    public X11ForwardRequestInfo(
        bool singleConnection,
        string authProtocol,
        string authCookieHex,
        uint screenNumber,
        bool wantReply = true)
    {
        SingleConnection = singleConnection;
        AuthProtocol = authProtocol;
        AuthCookieHex = authCookieHex;
        ScreenNumber = screenNumber;
        WantReply = wantReply;
    }

    public override string RequestName => Name;

    public bool SingleConnection { get; }

    public string AuthProtocol { get; }

    public string AuthCookieHex { get; }

    public uint ScreenNumber { get; }

    protected override void SaveData()
    {
        base.SaveData();
        Write(SingleConnection);
        Write(AuthProtocol, Encoding.ASCII);
        Write(AuthCookieHex, Encoding.ASCII);
        Write(ScreenNumber);
    }
}

internal sealed class PtyChannelRequestInfo : RequestInfo
{
    public const string Name = "pty-req";

    public PtyChannelRequestInfo(string terminalName, uint columns, uint rows, uint pixelWidth = 0, uint pixelHeight = 0)
    {
        TerminalName = terminalName;
        Columns = columns;
        Rows = rows;
        PixelWidth = pixelWidth;
        PixelHeight = pixelHeight;
        WantReply = true;
    }

    public override string RequestName => Name;

    public string TerminalName { get; }

    public uint Columns { get; }

    public uint Rows { get; }

    public uint PixelWidth { get; }

    public uint PixelHeight { get; }

    protected override void SaveData()
    {
        base.SaveData();
        Write(TerminalName, Encoding.ASCII);
        Write(Columns);
        Write(Rows);
        Write(PixelWidth);
        Write(PixelHeight);
        WriteBinaryString([0x00]); // TTY_OP_END
    }
}

internal sealed class ShellChannelRequestInfo : RequestInfo
{
    public const string Name = "shell";

    public ShellChannelRequestInfo()
    {
        WantReply = true;
    }

    public override string RequestName => Name;
}

internal sealed class ExecChannelRequestInfo : RequestInfo
{
    public const string Name = "exec";

    public ExecChannelRequestInfo(string command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        Command = command;
        WantReply = true;
    }

    public override string RequestName => Name;

    public string Command { get; }

    protected override void SaveData()
    {
        base.SaveData();
        Write(Command, Encoding.UTF8);
    }
}

internal sealed class WindowChangeChannelRequestInfo : RequestInfo
{
    public const string Name = "window-change";

    public WindowChangeChannelRequestInfo(uint columns, uint rows, uint pixelWidth = 0, uint pixelHeight = 0)
    {
        Columns = columns;
        Rows = rows;
        PixelWidth = pixelWidth;
        PixelHeight = pixelHeight;
        WantReply = false;
    }

    public override string RequestName => Name;

    public uint Columns { get; }

    public uint Rows { get; }

    public uint PixelWidth { get; }

    public uint PixelHeight { get; }

    protected override void SaveData()
    {
        base.SaveData();
        Write(Columns);
        Write(Rows);
        Write(PixelWidth);
        Write(PixelHeight);
    }
}
