using Avalonia.Media;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.UI.Icons;

public static class VectorIcons
{
    public static StreamGeometry ChevronRight { get; } = StreamGeometry.Parse(
        "M6,4 L11,8 L6,12 Z");

    public static StreamGeometry ChevronDown { get; } = StreamGeometry.Parse(
        "M4,6 L12,6 L8,11 Z");

    public static StreamGeometry FolderClosed { get; } = StreamGeometry.Parse(
        "M1.5,3.5 C1.5,2.7 2.2,2 3,2 L6.3,2 L7.8,3.6 L13,3.6 C13.8,3.6 14.5,4.3 14.5,5.1 L14.5,12.5 C14.5,13.3 13.8,14 13,14 L3,14 C2.2,14 1.5,13.3 1.5,12.5 Z");

    public static StreamGeometry FolderOpen { get; } = StreamGeometry.Parse(
        "M1.5,3.5 C1.5,2.7 2.2,2 3,2 L6.3,2 L7.8,3.6 L13,3.6 C13.8,3.6 14.5,4.3 14.5,5.1 L14.5,6 L3.1,6 L1.5,12.5 Z M2.4,7 L14.8,7 L13.4,13.2 C13.2,13.7 12.8,14 12.2,14 L2.8,14 C2.1,14 1.6,13.4 1.8,12.7 Z");

    public static StreamGeometry SessionsTree { get; } = StreamGeometry.Parse(
        "M2,2.5 L14,2.5 L14,6 L2,6 Z M3.5,3.8 L3.5,4.7 L5,4.7 L5,3.8 Z M2,7.5 L14,7.5 L14,11 L2,11 Z M3.5,8.8 L3.5,9.7 L5,9.7 L5,8.8 Z M7.5,11 L7.5,13.5 M4,13.5 L12,13.5");

    public static StreamGeometry StarOutline { get; } = StreamGeometry.Parse(
        "M8,1.5 L9.9,5.5 L14.3,6.1 L11.1,9.2 L11.9,13.6 L8,11.5 L4.1,13.6 L4.9,9.2 L1.7,6.1 L6.1,5.5 Z");

    public static StreamGeometry SftpTransfer { get; } = StreamGeometry.Parse(
        "M1.5,3.5 C1.5,2.7 2.2,2 3,2 L6.2,2 L7.6,3.5 L13,3.5 C13.8,3.5 14.5,4.2 14.5,5 L14.5,12.5 C14.5,13.3 13.8,14 13,14 L3,14 C2.2,14 1.5,13.3 1.5,12.5 Z M5.5,8.2 L10.5,8.2 L8.8,6.5 M10.5,10.6 L5.5,10.6 L7.2,12.3");

    public static StreamGeometry HomeIcon { get; } = StreamGeometry.Parse(
        "M8,2 L14,7.5 L12.5,7.5 L12.5,13.5 L9.3,13.5 L9.3,9.8 L6.7,9.8 L6.7,13.5 L3.5,13.5 L3.5,7.5 L2,7.5 Z");

    public static StreamGeometry VaultLock { get; } = StreamGeometry.Parse(
        "M5,7 L5,5 C5,3.3 6.3,2 8,2 C9.7,2 11,3.3 11,5 L11,7 L12.5,7 C13.3,7 14,7.7 14,8.5 L14,13 C14,13.8 13.3,14.5 12.5,14.5 L3.5,14.5 C2.7,14.5 2,13.8 2,13 L2,8.5 C2,7.7 2.7,7 3.5,7 Z M6.5,7 L9.5,7 L9.5,5 C9.5,4.2 8.8,3.5 8,3.5 C7.2,3.5 6.5,4.2 6.5,5 Z");

    public static StreamGeometry SshKey { get; } = StreamGeometry.Parse(
        "M5.5,4 C3.6,4 2,5.6 2,7.5 C2,9.4 3.6,11 5.5,11 C7.1,11 8.4,9.9 8.8,8.5 L11,8.5 L11,10.5 L12.5,10.5 L12.5,8.5 L14,8.5 L14,6.5 L8.8,6.5 C8.4,5.1 7.1,4 5.5,4 Z M5.5,6 C6.3,6 7,6.7 7,7.5 C7,8.3 6.3,9 5.5,9 C4.7,9 4,8.3 4,7.5 C4,6.7 4.7,6 5.5,6 Z");

    public static StreamGeometry ShieldOutline { get; } = StreamGeometry.Parse(
        "M8,1.5 L13.5,3.8 L13.5,7.8 C13.5,11.1 11.1,13.7 8,14.7 C4.9,13.7 2.5,11.1 2.5,7.8 L2.5,3.8 Z M8,3.1 L4,4.8 L4,7.8 C4,10.3 5.7,12.3 8,13.1 C10.3,12.3 12,10.3 12,7.8 L12,4.8 Z");

    public static StreamGeometry ShieldCheck { get; } = StreamGeometry.Parse(
        "M8,1.5 L13.5,3.8 L13.5,7.8 C13.5,11.1 11.1,13.7 8,14.7 C4.9,13.7 2.5,11.1 2.5,7.8 L2.5,3.8 Z M7.1,10.6 L11.3,6.4 L10.2,5.3 L7.1,8.4 L5.7,7 L4.6,8.1 Z");

    public static StreamGeometry Plus { get; } = StreamGeometry.Parse(
        "M7.25,2.5 L8.75,2.5 L8.75,7.25 L13.5,7.25 L13.5,8.75 L8.75,8.75 L8.75,13.5 L7.25,13.5 L7.25,8.75 L2.5,8.75 L2.5,7.25 L7.25,7.25 Z");

    public static StreamGeometry EditPencil { get; } = StreamGeometry.Parse(
        "M11.6,2.1 L13.9,4.4 L5.4,12.9 L2.2,13.8 L3.1,10.6 Z M10.5,3.2 L4.3,9.4 L4.1,10.9 L5.6,10.7 L11.8,4.5 Z");

    public static StreamGeometry TrashDelete { get; } = StreamGeometry.Parse(
        "M5.5,2 L10.5,2 L11,3.5 L13.5,3.5 L13.5,5 L2.5,5 L2.5,3.5 L5,3.5 Z M3.8,6 L12.2,6 L11.5,13.5 C11.4,14.1 10.9,14.5 10.3,14.5 L5.7,14.5 C5.1,14.5 4.6,14.1 4.5,13.5 Z M6.2,7.5 L6.5,12.5 L7.5,12.5 L7.2,7.5 Z M8.8,7.5 L8.5,12.5 L9.5,12.5 L9.8,7.5 Z");

    public static StreamGeometry ClearAll { get; } = StreamGeometry.Parse(
        "M2,3.5 L11.5,3.5 L11.5,5 L2,5 Z M2,7.2 L9.5,7.2 L9.5,8.7 L2,8.7 Z M2,11 L7.5,11 L7.5,12.5 L2,12.5 Z M10.5,9.2 L12,10.7 L13.5,9.2 L14.5,10.2 L13,11.7 L14.5,13.2 L13.5,14.2 L12,12.7 L10.5,14.2 L9.5,13.2 L11,11.7 L9.5,10.2 Z");

    public static StreamGeometry ImportFile { get; } = StreamGeometry.Parse(
        "M7.25,2 L8.75,2 L8.75,8.4 L11.1,6.1 L12.1,7.1 L8,11.2 L3.9,7.1 L4.9,6.1 L7.25,8.4 Z M2.5,11 L4,11 L4,13 L12,13 L12,11 L13.5,11 L13.5,14.5 L2.5,14.5 Z");

    public static StreamGeometry ProtocolSsh { get; } = StreamGeometry.Parse(
        "M1.5,3 C1.5,2.2 2.2,1.5 3,1.5 L13,1.5 C13.8,1.5 14.5,2.2 14.5,3 L14.5,13 C14.5,13.8 13.8,14.5 13,14.5 L3,14.5 C2.2,14.5 1.5,13.8 1.5,13 Z M4.2,5.3 L7.2,8 L4.2,10.7 L5.2,11.7 L9.2,8 L5.2,4.3 Z M8.5,10.5 L12,10.5 L12,11.8 L8.5,11.8 Z");

    public static StreamGeometry ProtocolLocalShell { get; } = StreamGeometry.Parse(
        "M2,2.5 L14,2.5 L14,13.5 L2,13.5 Z M3.2,4.5 L12.8,4.5 L12.8,12.3 L3.2,12.3 Z M4.6,6.2 L7.2,8.4 L4.6,10.6 L5.5,11.4 L8.9,8.4 L5.5,5.4 Z M8.4,10.1 L11.4,10.1 L11.4,11.2 L8.4,11.2 Z");

    public static StreamGeometry ProtocolRdp { get; } = StreamGeometry.Parse(
        "M1.5,2.5 L14.5,2.5 L14.5,11 L1.5,11 Z M3,4 L13,4 L13,9.5 L3,9.5 Z M6,11 L10,11 L11,13.5 L5,13.5 Z");

    public static StreamGeometry ProtocolVnc { get; } = StreamGeometry.Parse(
        "M1.5,3 L11,3 L11,10 L1.5,10 Z M5,6 L14.5,6 L14.5,13 L5,13 Z");

    public static StreamGeometry ProtocolSerial { get; } = StreamGeometry.Parse(
        "M3,4.5 L13,4.5 L14.5,7.5 L13,11.5 L3,11.5 L1.5,7.5 Z M4.8,6.8 A0.8,0.8 0 1 0 4.8,8.4 A0.8,0.8 0 1 0 4.8,6.8 Z M8,6.8 A0.8,0.8 0 1 0 8,8.4 A0.8,0.8 0 1 0 8,6.8 Z M11.2,6.8 A0.8,0.8 0 1 0 11.2,8.4 A0.8,0.8 0 1 0 11.2,6.8 Z");

    public static StreamGeometry ProtocolFtp { get; } = StreamGeometry.Parse(
        "M2,4 L11,4 L11,2 L14.5,5.2 L11,8.4 L11,6.4 L2,6.4 Z M14,12 L5,12 L5,14 L1.5,10.8 L5,7.6 L5,9.6 L14,9.6 Z");

    public static StreamGeometry EyeOpen { get; } = StreamGeometry.Parse(
        "M1.2,8 C2.7,4.8 5.2,3.3 8,3.3 C10.8,3.3 13.3,4.8 14.8,8 C13.3,11.2 10.8,12.7 8,12.7 C5.2,12.7 2.7,11.2 1.2,8 Z M8,5.6 A2.4,2.4 0 1 0 8,10.4 A2.4,2.4 0 1 0 8,5.6 Z");

    public static StreamGeometry EyeClosed { get; } = StreamGeometry.Parse(
        "M2,2.8 L13.2,14 L14.2,13 L3,1.8 Z M8,4.2 C10.5,4.2 12.6,5.6 14,8 C13.3,9.2 12.3,10.2 11.2,10.9 L9.8,9.5 C10.2,9 10.4,8.5 10.4,8 C10.4,6.7 9.3,5.6 8,5.6 C7.5,5.6 7,5.8 6.5,6.2 L5.1,4.8 C6,4.4 7,4.2 8,4.2 Z M2,8 C2.7,6.7 3.7,5.8 4.8,5.1 L6.2,6.5 C5.8,7 5.6,7.5 5.6,8 C5.6,9.3 6.7,10.4 8,10.4 C8.5,10.4 9,10.2 9.5,9.8 L10.9,11.2 C10,11.6 9,11.8 8,11.8 C5.5,11.8 3.4,10.4 2,8 Z");

    public static StreamGeometry FileDocument { get; } = StreamGeometry.Parse(
        "M3,1.5 L10,1.5 L13.5,5 L13.5,14.5 L3,14.5 Z M9.5,2.5 L9.5,5.5 L12.5,5.5 Z M4.5,7.5 L11.5,7.5 L11.5,8.7 L4.5,8.7 Z M4.5,10.5 L10,10.5 L10,11.7 L4.5,11.7 Z");

    public static StreamGeometry FileSymlink { get; } = StreamGeometry.Parse(
        "M3,1.5 L10,1.5 L13.5,5 L13.5,14.5 L3,14.5 Z M6.5,11.8 L10.8,7.5 L8.2,7.5 L8.2,6.3 L12.2,6.3 L12.2,10.3 L11,10.3 L11,8.5 L7.4,12.1 Z");

    public static StreamGeometry ArrowUp { get; } = StreamGeometry.Parse(
        "M8,2.2 L13.2,7.4 L12.1,8.5 L8.8,5.2 L8.8,13.8 L7.2,13.8 L7.2,5.2 L3.9,8.5 L2.8,7.4 Z");

    public static StreamGeometry Refresh { get; } = StreamGeometry.Parse(
        "M13.2,8 A5.2,5.2 0 1 1 11.4,4.1 L13.2,2.3 L13.2,6.5 L9,6.5 L10.4,5.1 A3.7,3.7 0 1 0 11.7,8 Z");

    public static StreamGeometry Upload { get; } = StreamGeometry.Parse(
        "M8,2 L12.5,6.5 L11.4,7.6 L8.8,5 L8.8,11 L7.2,11 L7.2,5 L4.6,7.6 L3.5,6.5 Z M2.5,12 L13.5,12 L13.5,13.8 L2.5,13.8 Z");

    public static StreamGeometry Download { get; } = StreamGeometry.Parse(
        "M7.2,2 L8.8,2 L8.8,8 L11.4,5.4 L12.5,6.5 L8,11 L3.5,6.5 L4.6,5.4 L7.2,8 Z M2.5,12 L13.5,12 L13.5,13.8 L2.5,13.8 Z");

    public static StreamGeometry FolderPlus { get; } = StreamGeometry.Parse(
        "M1.5,3.5 C1.5,2.7 2.2,2 3,2 L6.3,2 L7.8,3.6 L13,3.6 C13.8,3.6 14.5,4.3 14.5,5.1 L14.5,12.5 C14.5,13.3 13.8,14 13,14 L3,14 C2.2,14 1.5,13.3 1.5,12.5 Z M7.3,6.2 L8.7,6.2 L8.7,8.3 L10.8,8.3 L10.8,9.7 L8.7,9.7 L8.7,11.8 L7.3,11.8 L7.3,9.7 L5.2,9.7 L5.2,8.3 L7.3,8.3 Z");

    public static StreamGeometry FilePlus { get; } = StreamGeometry.Parse(
        "M3,1.5 L9.5,1.5 L13,5 L13,14.5 L3,14.5 Z M7.3,6.5 L8.7,6.5 L8.7,8.5 L10.7,8.5 L10.7,9.9 L8.7,9.9 L8.7,11.9 L7.3,11.9 L7.3,9.9 L5.3,9.9 L5.3,8.5 L7.3,8.5 Z");

    public static StreamGeometry SplitColumns { get; } = StreamGeometry.Parse(
        "M1.5,2.5 L14.5,2.5 L14.5,13.5 L1.5,13.5 Z M3,4 L7.2,4 L7.2,12 L3,12 Z M8.8,4 L13,4 L13,12 L8.8,12 Z");

    public static StreamGeometry PauseIcon { get; } = StreamGeometry.Parse(
        "M4,3 L6.8,3 L6.8,13 L4,13 Z M9.2,3 L12,3 L12,13 L9.2,13 Z");

    public static StreamGeometry PlayIcon { get; } = StreamGeometry.Parse(
        "M4.5,2.8 L12.8,8 L4.5,13.2 Z");

    public static StreamGeometry CloseX { get; } = StreamGeometry.Parse(
        "M3.5,2.5 L8,7 L12.5,2.5 L13.5,3.5 L9,8 L13.5,12.5 L12.5,13.5 L8,9 L3.5,13.5 L2.5,12.5 L7,8 L2.5,3.5 Z");

    public static StreamGeometry HealthPulse { get; } = StreamGeometry.Parse(
        "M1.5,8.5 L4.5,8.5 L6.2,3.5 L8.6,12.5 L10.5,6.8 L12,8.5 L14.5,8.5 L14.5,9.9 L11.4,9.9 L10.8,9.2 L8.5,14.5 L6.1,6.2 L5.3,9.9 L1.5,9.9 Z");

    public static StreamGeometry GetProtocolIcon(ProtocolType protocol) => protocol switch
    {
        ProtocolType.Ssh or ProtocolType.Mosh => ProtocolSsh,
        ProtocolType.LocalShell or ProtocolType.Wsl or ProtocolType.DockerExec or ProtocolType.KubernetesExec => ProtocolLocalShell,
        ProtocolType.Rdp or ProtocolType.Xdmcp => ProtocolRdp,
        ProtocolType.Vnc => ProtocolVnc,
        ProtocolType.Serial => ProtocolSerial,
        ProtocolType.Ftp or ProtocolType.Ftps or ProtocolType.Sftp => ProtocolFtp,
        _ => ProtocolSsh,
    };
}
