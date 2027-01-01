namespace OmniXterm.Contracts.Sessions;

public sealed record ProxyConfig(
    string Type = ProxyConfig.TypeNone,
    string? Host = null,
    int Port = 0,
    string? CredentialRef = null,
    string? JumpSessionId = null)
{
    public const string TypeNone = "None";
    public const string TypeSocks4 = "Socks4";
    public const string TypeSocks5 = "Socks5";
    public const string TypeHttpConnect = "HttpConnect";
    public const string TypeJumpHost = "JumpHost";
}

public sealed record SessionOverrides(
    string? Username = null,
    string? CredentialRef = null,
    ProxyConfig? Proxy = null,
    string? ThemeName = null,
    string? FontFamily = null,
    double? FontSize = null,
    bool? SftpAutoOpen = null,
    bool? X11Forwarding = null,
    int? KeepAliveSeconds = null,
    IReadOnlyList<string>? Tags = null,
    IReadOnlyDictionary<string, string>? EnvironmentVariables = null);

public sealed record SessionFolder(
    string Id,
    string? ParentId,
    string Name,
    string? ColorHex = null,
    SessionOverrides? Overrides = null,
    bool IsReadOnly = false);

public sealed record SessionDefinition(
    string Id,
    string? FolderId,
    string Name,
    ProtocolType Protocol,
    string Host,
    int Port,
    SessionOverrides? Overrides = null,
    bool IsFavorite = false,
    string? Notes = null,
    IReadOnlyDictionary<string, string>? ProtocolOptions = null,
    bool IsReadOnly = false);

public sealed record EffectiveSession(
    string Id,
    string Name,
    ProtocolType Protocol,
    string Host,
    int Port,
    string? Username,
    string? CredentialRef,
    ProxyConfig? Proxy,
    string ThemeName,
    string FontFamily,
    double FontSize,
    bool SftpAutoOpen,
    bool X11Forwarding,
    int KeepAliveSeconds,
    IReadOnlyList<string> Tags,
    IReadOnlyDictionary<string, string> EnvironmentVariables,
    IReadOnlyDictionary<string, string> ProtocolOptions,
    bool IsFavorite = false,
    string? Notes = null,
    bool IsReadOnly = false)
{
    public const string DefaultThemeName = "FluentDark";
    public const string DefaultFontFamily = "Cascadia Code";
    public const double DefaultFontSize = 14.0;
    public const int DefaultKeepAliveSeconds = 30;
}

public sealed record RecentSessionEntry(
    string SessionId,
    DateTimeOffset LastUsedUtc);

public sealed record SessionTreeSnapshot(
    int SchemaVersion,
    IReadOnlyList<SessionFolder> Folders,
    IReadOnlyList<SessionDefinition> Sessions,
    IReadOnlyList<RecentSessionEntry>? RecentSessions = null)
{
    public const int CurrentSchemaVersion = 1;
    public const int MaxRecentSessions = 50;

    public static SessionTreeSnapshot Empty => new(
        CurrentSchemaVersion,
        Array.Empty<SessionFolder>(),
        Array.Empty<SessionDefinition>(),
        Array.Empty<RecentSessionEntry>());
}

public sealed record SessionSearchHit(
    SessionDefinition Session,
    string FolderPath,
    int Score);
