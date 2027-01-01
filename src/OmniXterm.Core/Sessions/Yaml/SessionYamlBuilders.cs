using System.Collections.ObjectModel;
using System.Globalization;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Sessions.Yaml;

internal sealed class FolderBuilder
{
    public string? Id { get; set; }
    public string? ParentId { get; set; }
    public string? Name { get; set; }
    public string? ColorHex { get; set; }
    public bool IsReadOnly { get; set; }
    public OverridesBuilder? Overrides { get; set; }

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
            Overrides?.Build(),
            IsReadOnly);
    }

    public OverridesBuilder GetOrCreateOverrides() => Overrides ??= new OverridesBuilder();
}

internal sealed class SessionBuilder
{
    public string? Id { get; set; }
    public string? FolderId { get; set; }
    public string? Name { get; set; }
    public ProtocolType Protocol { get; set; } = ProtocolType.Ssh;
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 22;
    public bool IsFavorite { get; set; }
    public bool IsReadOnly { get; set; }
    public string? Notes { get; set; }
    public OverridesBuilder? Overrides { get; set; }
    public Dictionary<string, string>? ProtocolOptions { get; set; }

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
            Overrides?.Build(),
            IsFavorite,
            Notes,
            options,
            IsReadOnly);
    }

    public OverridesBuilder GetOrCreateOverrides() => Overrides ??= new OverridesBuilder();

    public Dictionary<string, string> GetOrCreateProtocolOptions() =>
        ProtocolOptions ??= new Dictionary<string, string>(StringComparer.Ordinal);
}

internal sealed class OverridesBuilder
{
    public string? Username { get; set; }
    public string? CredentialRef { get; set; }
    public ProxyBuilder? Proxy { get; set; }
    public string? ThemeName { get; set; }
    public string? FontFamily { get; set; }
    public double? FontSize { get; set; }
    public bool? SftpAutoOpen { get; set; }
    public bool? X11Forwarding { get; set; }
    public int? KeepAliveSeconds { get; set; }
    public List<string>? Tags { get; set; }
    public Dictionary<string, string>? EnvironmentVariables { get; set; }

    public void SetProxyJumpSessionId(string? jumpSessionId)
    {
        Proxy ??= new ProxyBuilder();
        Proxy.Type = ProxyConfig.TypeJumpHost;
        Proxy.JumpSessionId = jumpSessionId;
    }

    public ProxyBuilder GetOrCreateProxy() => Proxy ??= new ProxyBuilder();

    public List<string> GetOrCreateTags() => Tags ??= new List<string>();

    public Dictionary<string, string> GetOrCreateEnvironmentVariables() =>
        EnvironmentVariables ??= new Dictionary<string, string>(StringComparer.Ordinal);

    public SessionOverrides Build()
    {
        IReadOnlyList<string>? tags = Tags is { Count: > 0 } ? Tags.ToArray() : null;
        IReadOnlyDictionary<string, string>? env = EnvironmentVariables is { Count: > 0 }
            ? new ReadOnlyDictionary<string, string>(EnvironmentVariables)
            : null;

        return new SessionOverrides(
            Username,
            CredentialRef,
            Proxy?.Build(),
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

    public ProxyConfig Build() => new(Type, Host, Port, CredentialRef, JumpSessionId);
}

internal sealed class RecentBuilder
{
    public string? SessionId { get; set; }
    public DateTimeOffset? LastUsedUtc { get; set; }

    public RecentSessionEntry Build()
    {
        if (string.IsNullOrWhiteSpace(SessionId))
        {
            throw new InvalidDataException("YAML recent_sessions entry is missing required 'session_id'.");
        }

        return new RecentSessionEntry(SessionId, LastUsedUtc ?? DateTimeOffset.UtcNow);
    }

    public void SetLastUsed(ReadOnlySpan<char> raw)
    {
        string text = YamlScalarCodec.ParseString(raw);
        if (!DateTimeOffset.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset parsed))
        {
            throw new InvalidDataException($"Invalid ISO-8601 timestamp '{text}' in recent_sessions.");
        }

        LastUsedUtc = parsed;
    }
}
