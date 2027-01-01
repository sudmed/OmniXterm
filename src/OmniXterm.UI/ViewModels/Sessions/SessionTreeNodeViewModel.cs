using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Media;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Contracts.Terminal;
using OmniXterm.UI.Icons;

namespace OmniXterm.UI.ViewModels.Sessions;

public enum SessionTreeFilterMode
{
    All = 0,
    Favorites = 1,
    Recent = 2,
}

public enum SessionTreeNodeKind
{
    UserSessionsRoot = 0,
    LocalShellsRoot = 1,
    Folder = 2,
    Session = 3,
    LocalShell = 4,
}

public sealed class SessionTreeNodeViewModel
{
    private static readonly ConcurrentDictionary<string, IBrush> BrushCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly IBrush DefaultFolderBrush = new SolidColorBrush(Color.Parse("#D7A94A"));
    private static readonly IBrush RootFolderBrush = new SolidColorBrush(Color.Parse("#6CA0DC"));
    private static readonly IBrush LocalShellFolderBrush = new SolidColorBrush(Color.Parse("#56B6C2"));
    private static readonly IBrush ReadOnlyFolderBrush = new SolidColorBrush(Color.Parse("#8A96A3"));
    private static readonly IBrush SshIconBrush = new SolidColorBrush(Color.Parse("#4FC1FF"));
    private static readonly IBrush LocalShellIconBrush = new SolidColorBrush(Color.Parse("#89D185"));
    private static readonly IBrush RdpIconBrush = new SolidColorBrush(Color.Parse("#569CD6"));
    private static readonly IBrush VncIconBrush = new SolidColorBrush(Color.Parse("#C586C0"));
    private static readonly IBrush SerialIconBrush = new SolidColorBrush(Color.Parse("#CE9178"));
    private static readonly IBrush FtpIconBrush = new SolidColorBrush(Color.Parse("#E5C07B"));
    private static readonly IBrush ProdBadgeBrush = new SolidColorBrush(Color.Parse("#C62828"));
    private static readonly IBrush CriticalBadgeBrush = new SolidColorBrush(Color.Parse("#B71C1C"));

    private SessionTreeNodeViewModel(
        string id,
        string? parentFolderId,
        SessionTreeNodeKind kind,
        bool isReadOnly,
        string displayName,
        string singleLineLabel,
        string subtitle,
        int depth,
        bool isExpanded,
        ProtocolType protocol,
        bool isFavorite,
        bool isDefaultShell,
        string? colorHex,
        IReadOnlyList<string> tags,
        string environmentBadgeText,
        string folderPath,
        SessionFolder? folder,
        SessionDefinition? session,
        LocalShellInfo? localShell)
    {
        Id = id;
        ParentFolderId = parentFolderId;
        Kind = kind;
        IsFolder = kind is SessionTreeNodeKind.Folder
            or SessionTreeNodeKind.UserSessionsRoot
            or SessionTreeNodeKind.LocalShellsRoot;
        IsReadOnly = isReadOnly;
        DisplayName = displayName;
        SingleLineLabel = singleLineLabel;
        Subtitle = subtitle;
        Depth = depth;
        IndentMargin = new Thickness(depth * 14, 0, 0, 0);
        IsExpanded = isExpanded;
        ExpanderGlyph = IsFolder ? (isExpanded ? "▾" : "▸") : string.Empty;
        ExpanderGeometry = isExpanded ? VectorIcons.ChevronDown : VectorIcons.ChevronRight;
        Protocol = protocol;
        ProtocolBadge = IsFolder ? (isReadOnly ? "RO" : "DIR") : FormatProtocolBadge(protocol);
        IconGeometry = IsFolder
            ? (isExpanded ? VectorIcons.FolderOpen : VectorIcons.FolderClosed)
            : VectorIcons.GetProtocolIcon(protocol);
        IsFavorite = isFavorite;
        IsDefaultShell = isDefaultShell;
        FavoriteGlyph = isFavorite ? "★" : "☆";
        ColorHex = colorHex;
        HasColorBadge = !string.IsNullOrWhiteSpace(colorHex);
        AccentBrush = ResolveAccentBrush(colorHex, kind, isReadOnly, protocol);
        Tags = tags;
        TagsSummary = tags.Count > 0 ? string.Join(", ", tags) : string.Empty;
        HasTags = tags.Count > 0;
        EnvironmentBadgeText = environmentBadgeText;
        HasEnvironmentBadge = !string.IsNullOrEmpty(environmentBadgeText);
        IsProductionOrCritical = HasEnvironmentBadge;
        RequiresProductionGuard = HasEnvironmentBadge;
        EnvironmentBadgeBrush = string.Equals(environmentBadgeText, "CRITICAL", StringComparison.Ordinal)
            ? CriticalBadgeBrush
            : ProdBadgeBrush;
        FolderPath = folderPath;
        Folder = folder;
        Session = session;
        LocalShell = localShell;
    }

    public string Id { get; }

    public string? ParentFolderId { get; }

    public SessionTreeNodeKind Kind { get; }

    public bool IsFolder { get; }

    public bool IsSession => !IsFolder;

    public bool IsLocalShell => Kind == SessionTreeNodeKind.LocalShell;

    public bool IsVirtualRoot => Kind is SessionTreeNodeKind.UserSessionsRoot or SessionTreeNodeKind.LocalShellsRoot;

    public bool IsReadOnly { get; }

    public bool IsEditable => !IsReadOnly && !IsVirtualRoot && !IsLocalShell;

    public string DisplayName { get; }

    public string SingleLineLabel { get; }

    public string Subtitle { get; }

    public bool HasSubtitle => !string.IsNullOrEmpty(Subtitle);

    public int Depth { get; }

    public Thickness IndentMargin { get; }

    public bool IsExpanded { get; }

    public string ExpanderGlyph { get; }

    public StreamGeometry ExpanderGeometry { get; }

    public StreamGeometry IconGeometry { get; }

    public ProtocolType Protocol { get; }

    public string ProtocolBadge { get; }

    public bool IsFavorite { get; }

    public bool IsDefaultShell { get; }

    public string FavoriteGlyph { get; }

    public string? ColorHex { get; }

    public bool HasColorBadge { get; }

    public IBrush AccentBrush { get; }

    public IReadOnlyList<string> Tags { get; }

    public string TagsSummary { get; }

    public bool HasTags { get; }

    public string EnvironmentBadgeText { get; }

    public bool HasEnvironmentBadge { get; }

    public bool IsProductionOrCritical { get; }

    public bool RequiresProductionGuard { get; }

    public IBrush EnvironmentBadgeBrush { get; }

    public string FolderPath { get; }

    public SessionFolder? Folder { get; }

    public SessionDefinition? Session { get; }

    public LocalShellInfo? LocalShell { get; }

    public static SessionTreeNodeViewModel CreateVirtualRootFolder(
        string id,
        string displayName,
        SessionTreeNodeKind kind,
        bool isExpanded)
    {
        return new SessionTreeNodeViewModel(
            id: id,
            parentFolderId: null,
            kind: kind,
            isReadOnly: true,
            displayName: displayName,
            singleLineLabel: displayName,
            subtitle: string.Empty,
            depth: 0,
            isExpanded: isExpanded,
            protocol: ProtocolType.LocalShell,
            isFavorite: false,
            isDefaultShell: false,
            colorHex: null,
            tags: Array.Empty<string>(),
            environmentBadgeText: string.Empty,
            folderPath: displayName,
            folder: null,
            session: null,
            localShell: null);
    }

    public static SessionTreeNodeViewModel CreateFolderNode(
        SessionFolder folder,
        int depth,
        bool isExpanded,
        string environmentBadge,
        string folderPath)
    {
        ArgumentNullException.ThrowIfNull(folder);
        IReadOnlyList<string> tags = folder.Overrides?.Tags ?? Array.Empty<string>();
        return new SessionTreeNodeViewModel(
            id: folder.Id,
            parentFolderId: folder.ParentId,
            kind: SessionTreeNodeKind.Folder,
            isReadOnly: folder.IsReadOnly,
            displayName: folder.Name,
            singleLineLabel: folder.Name,
            subtitle: string.Empty,
            depth: depth,
            isExpanded: isExpanded,
            protocol: ProtocolType.LocalShell,
            isFavorite: false,
            isDefaultShell: false,
            colorHex: folder.ColorHex,
            tags: tags,
            environmentBadgeText: environmentBadge,
            folderPath: folderPath,
            folder: folder,
            session: null,
            localShell: null);
    }

    public static SessionTreeNodeViewModel CreateSessionNode(
        SessionDefinition session,
        int depth,
        string? inheritedColorHex,
        string environmentBadge,
        string folderPath,
        bool showFolderPathInSubtitle = false)
    {
        ArgumentNullException.ThrowIfNull(session);
        IReadOnlyList<string> tags = session.Overrides?.Tags ?? Array.Empty<string>();
        string endpoint = FormatEndpoint(session);
        string singleLineLabel = FormatSessionSingleLine(session);
        string subtitle = showFolderPathInSubtitle && !string.IsNullOrEmpty(folderPath)
            ? $"{folderPath} · {endpoint}"
            : endpoint;

        return new SessionTreeNodeViewModel(
            id: session.Id,
            parentFolderId: session.FolderId,
            kind: SessionTreeNodeKind.Session,
            isReadOnly: session.IsReadOnly,
            displayName: session.Name,
            singleLineLabel: singleLineLabel,
            subtitle: subtitle,
            depth: depth,
            isExpanded: false,
            protocol: session.Protocol,
            isFavorite: session.IsFavorite,
            isDefaultShell: false,
            colorHex: inheritedColorHex,
            tags: tags,
            environmentBadgeText: environmentBadge,
            folderPath: folderPath,
            folder: null,
            session: session,
            localShell: null);
    }

    public static SessionTreeNodeViewModel CreateLocalShellNode(
        LocalShellInfo shell,
        int depth,
        bool isDefault)
    {
        ArgumentNullException.ThrowIfNull(shell);
        string label = isDefault ? $"{shell.DisplayName} (default)" : shell.DisplayName;
        ProtocolType proto = shell.Kind == ShellKind.Wsl ? ProtocolType.Wsl : ProtocolType.LocalShell;
        return new SessionTreeNodeViewModel(
            id: $"local-shell:{shell.Id}",
            parentFolderId: SessionTreeProjectionBuilder.LocalShellsFolderId,
            kind: SessionTreeNodeKind.LocalShell,
            isReadOnly: true,
            displayName: shell.DisplayName,
            singleLineLabel: label,
            subtitle: shell.ExecutablePath,
            depth: depth,
            isExpanded: false,
            protocol: proto,
            isFavorite: false,
            isDefaultShell: isDefault,
            colorHex: null,
            tags: Array.Empty<string>(),
            environmentBadgeText: string.Empty,
            folderPath: "Local shells",
            folder: null,
            session: null,
            localShell: shell);
    }

    public static string FormatProtocolBadge(ProtocolType protocol) => protocol switch
    {
        ProtocolType.Ssh => "SSH",
        ProtocolType.Sftp => "SFTP",
        ProtocolType.Ftp => "FTP",
        ProtocolType.Ftps => "FTPS",
        ProtocolType.Telnet => "TEL",
        ProtocolType.Rdp => "RDP",
        ProtocolType.Vnc => "VNC",
        ProtocolType.Serial => "SER",
        ProtocolType.Wsl => "WSL",
        ProtocolType.LocalShell => "LOC",
        ProtocolType.DockerExec => "DOC",
        ProtocolType.KubernetesExec => "K8S",
        ProtocolType.Mosh => "MOSH",
        ProtocolType.Xdmcp => "X11",
        ProtocolType.Rsh => "RSH",
        _ => "TERM",
    };

    private static string FormatSessionSingleLine(SessionDefinition session)
    {
        if (session.Protocol == ProtocolType.LocalShell)
        {
            return session.Name;
        }

        string host = session.Host?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(host) || string.Equals(session.Name, host, StringComparison.OrdinalIgnoreCase))
        {
            return session.Name;
        }

        return $"{session.Name} ({host})";
    }

    private static string FormatEndpoint(SessionDefinition session)
    {
        if (session.Protocol == ProtocolType.LocalShell)
        {
            return string.IsNullOrWhiteSpace(session.Host) ? "Local Shell" : session.Host;
        }

        string? user = session.Overrides?.Username;
        string hostPort = session.Port > 0 ? $"{session.Host}:{session.Port}" : session.Host;
        return string.IsNullOrWhiteSpace(user) ? hostPort : $"{user}@{hostPort}";
    }

    private static IBrush ResolveAccentBrush(
        string? colorHex,
        SessionTreeNodeKind kind,
        bool isReadOnly,
        ProtocolType protocol)
    {
        if (!string.IsNullOrWhiteSpace(colorHex))
        {
            return BrushCache.GetOrAdd(colorHex.Trim(), static hex =>
            {
                return Color.TryParse(hex, out Color parsed)
                    ? new SolidColorBrush(parsed)
                    : DefaultFolderBrush;
            });
        }

        return kind switch
        {
            SessionTreeNodeKind.UserSessionsRoot => RootFolderBrush,
            SessionTreeNodeKind.LocalShellsRoot => LocalShellFolderBrush,
            SessionTreeNodeKind.Folder => isReadOnly ? ReadOnlyFolderBrush : DefaultFolderBrush,
            SessionTreeNodeKind.LocalShell => LocalShellIconBrush,
            _ => ResolveProtocolIconBrush(protocol),
        };
    }

    private static IBrush ResolveProtocolIconBrush(ProtocolType protocol) => protocol switch
    {
        ProtocolType.Ssh or ProtocolType.Mosh => SshIconBrush,
        ProtocolType.LocalShell or ProtocolType.Wsl or ProtocolType.DockerExec or ProtocolType.KubernetesExec => LocalShellIconBrush,
        ProtocolType.Rdp or ProtocolType.Xdmcp => RdpIconBrush,
        ProtocolType.Vnc => VncIconBrush,
        ProtocolType.Serial => SerialIconBrush,
        ProtocolType.Ftp or ProtocolType.Ftps or ProtocolType.Sftp => FtpIconBrush,
        _ => SshIconBrush,
    };
}
