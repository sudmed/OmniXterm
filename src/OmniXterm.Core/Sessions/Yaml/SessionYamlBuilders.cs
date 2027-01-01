using System.Collections.ObjectModel;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Sessions.Yaml;

internal sealed class FolderBuilder
{
    private readonly OverridesBuilder _overrides = new();
    private bool _hasOverrides;

    public string? Id { get; set; }
    public string? ParentId { get; set; }
    public string? Name { get; set; }
    public string? ColorHex { get; set; }
    public bool IsReadOnly { get; set; }

    public void Reset()
    {
        Id = null;
        ParentId = null;
        Name = null;
        ColorHex = null;
        IsReadOnly = false;
        if (_hasOverrides)
        {
            _overrides.Reset();
            _hasOverrides = false;
        }
    }

    public OverridesBuilder GetOrCreateOverrides()
    {
        _hasOverrides = true;
        return _overrides;
    }

    public SessionFolder Build()
    {
        if (string.IsNullOrWhiteSpace(Id))
        {
            throw new InvalidDataException("YAML folder entry is missing required 'id' field.");
        }

        if (string.IsNullOrWhiteSpace(Name))
        {
            throw new InvalidDataException($"YAML folder '{Id}' is missing required 'name' field.");
        }

        return new SessionFolder(
            Id,
            ParentId,
            Name,
            ColorHex,
            _hasOverrides ? _overrides.Build() : null,
            IsReadOnly);
    }
}

internal sealed class SessionBuilder
{
    private readonly OverridesBuilder _overrides = new();
    private bool _hasOverrides;

    public string? Id { get; set; }
    public string? FolderId { get; set; }
    public string? Name { get; set; }
    public ProtocolType Protocol { get; set; } = ProtocolType.Ssh;
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 22;
    public bool IsFavorite { get; set; }
    public bool IsReadOnly { get; set; }
    public string? Notes { get; set; }
    public Dictionary<string, string>? ProtocolOptions { get; set; }

    public void Reset()
    {
        Id = null;
        FolderId = null;
        Name = null;
        Protocol = ProtocolType.Ssh;
        Host = string.Empty;
        Port = 22;
        IsFavorite = false;
        IsReadOnly = false;
        Notes = null;
        ProtocolOptions = null;
        if (_hasOverrides)
        {
            _overrides.Reset();
            _hasOverrides = false;
        }
    }

    public OverridesBuilder GetOrCreateOverrides()
    {
        _hasOverrides = true;
        return _overrides;
    }

    public Dictionary<string, string> GetOrCreateProtocolOptions() =>
        ProtocolOptions ??= new Dictionary<string, string>(StringComparer.Ordinal);

    public SessionDefinition Build()
    {
        if (string.IsNullOrWhiteSpace(Id))
        {
            throw new InvalidDataException("YAML session entry is missing required 'id' field.");
        }

        if (string.IsNullOrWhiteSpace(Name))
        {
            throw new InvalidDataException($"YAML session '{Id}' is missing required 'name' field.");
        }

        IReadOnlyDictionary<string, string>? options = ProtocolOptions is { Count: > 0 }
            ? new ReadOnlyDictionary<string, string>(ProtocolOptions)
            : null;

        return new SessionDefinition(
            Id,
            FolderId,
            Name,
            Protocol,
            Host,
            Port,
            _hasOverrides ? _overrides.Build() : null,
            IsFavorite,
            Notes,
            options,
            IsReadOnly);
    }
}

internal sealed class OverridesBuilder
{
    private readonly ProxyBuilder _proxy = new();
    private readonly List<string> _tags = new(4);
    private bool _hasProxy;

    public string? Username { get; set; }
    public string? CredentialRef { get; set; }
    public string? ThemeName { get; set; }
    public string? FontFamily { get; set; }
    public double? FontSize { get; set; }
    public bool? SftpAutoOpen { get; set; }
    public bool? X11Forwarding { get; set; }
    public int? KeepAliveSeconds { get; set; }
    public Dictionary<string, string>? EnvironmentVariables { get; set; }

    public void Reset()
    {
        Username = null;
        CredentialRef = null;
        ThemeName = null;
        FontFamily = null;
        FontSize = null;
        SftpAutoOpen = null;
        X11Forwarding = null;
        KeepAliveSeconds = null;
        EnvironmentVariables = null;
        _tags.Clear();
        if (_hasProxy)
        {
            _proxy.Reset();
            _hasProxy = false;
        }
    }

    public void SetProxyJumpSessionId(string? jumpSessionId)
    {
        if (jumpSessionId is null)
        {
            return;
        }

        ProxyBuilder proxy = GetOrCreateProxy();
        proxy.Type = ProxyConfig.TypeJumpHost;
        proxy.JumpSessionId = jumpSessionId;
    }

    public ProxyBuilder GetOrCreateProxy()
    {
        _hasProxy = true;
        return _proxy;
    }

    public List<string> GetOrCreateTags() => _tags;

    public Dictionary<string, string> GetOrCreateEnvironmentVariables() =>
        EnvironmentVariables ??= new Dictionary<string, string>(StringComparer.Ordinal);

    public SessionOverrides Build()
    {
        IReadOnlyList<string>? tags = _tags.Count > 0 ? _tags.ToArray() : null;
        IReadOnlyDictionary<string, string>? env = EnvironmentVariables is { Count: > 0 }
            ? new ReadOnlyDictionary<string, string>(EnvironmentVariables)
            : null;

        return new SessionOverrides(
            Username,
            CredentialRef,
            _hasProxy ? _proxy.Build() : null,
            ThemeName,
            FontFamily,
            FontSize,
            SftpAutoOpen,
            X11Forwarding,
            KeepAliveSeconds,
            tags,
            env);
    }
}

internal sealed class ProxyBuilder
{
    public string Type { get; set; } = ProxyConfig.TypeNone;
    public string? Host { get; set; }
    public int Port { get; set; }
    public string? CredentialRef { get; set; }
    public string? JumpSessionId { get; set; }

    public void Reset()
    {
        Type = ProxyConfig.TypeNone;
        Host = null;
        Port = 0;
        CredentialRef = null;
        JumpSessionId = null;
    }

    public ProxyConfig Build() => new(Type, Host, Port, CredentialRef, JumpSessionId);
}

internal sealed class RecentBuilder
{
    public string? SessionId { get; set; }
    public DateTimeOffset? LastUsedUtc { get; set; }

    public void Reset()
    {
        SessionId = null;
        LastUsedUtc = null;
    }

    public RecentSessionEntry Build()
    {
        if (string.IsNullOrWhiteSpace(SessionId))
        {
            throw new InvalidDataException("YAML recent_sessions entry is missing required 'session_id'.");
        }

        return new RecentSessionEntry(SessionId, LastUsedUtc ?? DateTimeOffset.UtcNow);
    }
}
