using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Media;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.UI.ViewModels.Sessions;

public enum SessionTreeFilterMode
{
    All = 0,
    Favorites = 1,
    Recent = 2,
}

public sealed class SessionTreeNodeViewModel
{
    private static readonly ConcurrentDictionary<string, IBrush> BrushCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly IBrush DefaultFolderBrush = new SolidColorBrush(Color.Parse("#C8A84E"));
    private static readonly IBrush DefaultSessionBrush = new SolidColorBrush(Color.Parse("#4FC1FF"));
    private static readonly IBrush ProdBadgeBrush = new SolidColorBrush(Color.Parse("#C62828"));
    private static readonly IBrush CriticalBadgeBrush = new SolidColorBrush(Color.Parse("#B71C1C"));
    private static readonly IBrush ReadOnlyFolderBrush = new SolidColorBrush(Color.Parse("#7E8A97"));

    private SessionTreeNodeViewModel(
        string id,
        string? parentFolderId,
        bool isFolder,
        bool isReadOnly,
        string displayName,
        string subtitle,
        int depth,
        bool isExpanded,
        ProtocolType protocol,
        bool isFavorite,
        string? colorHex,
        IReadOnlyList<string> tags,
        string environmentBadgeText,
        string folderPath,
        SessionFolder? folder,
        SessionDefinition? session)
    {
        Id = id;
        ParentFolderId = parentFolderId;
        IsFolder = isFolder;
        IsReadOnly = isReadOnly;
        DisplayName = displayName;
        Subtitle = subtitle;
        Depth = depth;
        IndentMargin = new Thickness(depth * 14, 0, 0, 0);
        IsExpanded = isExpanded;
        ExpanderGlyph = isFolder ? (isExpanded ? "▾" : "▸") : string.Empty;
        Protocol = protocol;
        ProtocolBadge = isFolder ? (isReadOnly ? "RO" : "DIR") : FormatProtocolBadge(protocol);
        IsFavorite = isFavorite;
        FavoriteGlyph = isFavorite ? "★" : "☆";
        ColorHex = colorHex;
        HasColorBadge = !string.IsNullOrWhiteSpace(colorHex);
        AccentBrush = ResolveBrush(colorHex, isFolder, isReadOnly);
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
    }

    public string Id { get; }

    public string? ParentFolderId { get; }

    public bool IsFolder { get; }

    public bool IsSession => !IsFolder;

    public bool IsReadOnly { get; }

    public bool IsEditable => !IsReadOnly;

    public string DisplayName { get; }

    public string Subtitle { get; }

    public bool HasSubtitle => !string.IsNullOrEmpty(Subtitle);

    public int Depth { get; }

    public Thickness IndentMargin { get; }

    public bool IsExpanded { get; }

    public string ExpanderGlyph { get; }

    public ProtocolType Protocol { get; }

    public string ProtocolBadge { get; }

    public bool IsFavorite { get; }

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

    public static SessionTreeNodeViewModel CreateFolderNode(
        SessionFolder folder,
        int depth,
        bool isExpanded,
        int childCount,
        string environmentBadge,
        string folderPath)
    {
        ArgumentNullException.ThrowIfNull(folder);
        IReadOnlyList<string> tags = folder.Overrides?.Tags ?? Array.Empty<string>();
        string subtitle = childCount == 1 ? "1 item" : $"{childCount} items";
        return new SessionTreeNodeViewModel(
            id: folder.Id,
            parentFolderId: folder.ParentId,
            isFolder: true,
            isReadOnly: folder.IsReadOnly,
            displayName: folder.Name,
            subtitle: subtitle,
            depth: depth,
            isExpanded: isExpanded,
            protocol: ProtocolType.LocalShell,
            isFavorite: false,
            colorHex: folder.ColorHex,
            tags: tags,
            environmentBadgeText: environmentBadge,
            folderPath: folderPath,
            folder: folder,
            session: null);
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
        string subtitle = showFolderPathInSubtitle && !string.IsNullOrEmpty(folderPath)
            ? $"{folderPath} · {endpoint}"
            : endpoint;

        return new SessionTreeNodeViewModel(
            id: session.Id,
            parentFolderId: session.FolderId,
            isFolder: false,
            isReadOnly: session.IsReadOnly,
            displayName: session.Name,
            subtitle: subtitle,
            depth: depth,
            isExpanded: false,
            protocol: session.Protocol,
            isFavorite: session.IsFavorite,
            colorHex: inheritedColorHex,
            tags: tags,
            environmentBadgeText: environmentBadge,
            folderPath: folderPath,
            folder: null,
            session: session);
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

    private static IBrush ResolveBrush(string? colorHex, bool isFolder, bool isReadOnly)
    {
        if (!string.IsNullOrWhiteSpace(colorHex))
        {
            return BrushCache.GetOrAdd(colorHex.Trim(), static hex =>
            {
                if (Color.TryParse(hex, out Color parsed))
                {
                    return new SolidColorBrush(parsed);
                }

                return DefaultSessionBrush;
            });
        }

        if (isFolder)
        {
            return isReadOnly ? ReadOnlyFolderBrush : DefaultFolderBrush;
        }

        return DefaultSessionBrush;
    }
}
