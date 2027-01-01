using OmniXterm.Contracts.Sessions;
using YamlDotNet.Core.Events;

namespace OmniXterm.Core.Sessions.Yaml;

internal sealed partial class SessionYamlReader
{
    private void ReadOverridesInto(OverridesBuilder builder)
    {
        if (_events.TryConsumeNullScalar())
        {
            return;
        }

        _events.Expect<MappingStart>("overrides mapping");
        while (_events.Current is not MappingEnd)
        {
            string key = _events.ReadScalar("overrides key").Value;
            ApplyOverridesField(builder, key);
        }

        _events.MoveNext();
    }

    private void ApplyOverridesField(OverridesBuilder builder, string key)
    {
        switch (key)
        {
            case "username":
                builder.Username = SessionYamlScalarParser.ParseNullableString(_events.ReadScalar("overrides.username"), _pool);
                break;
            case "credential_ref":
                builder.CredentialRef = SessionYamlScalarParser.ParseNullableString(_events.ReadScalar("overrides.credential_ref"));
                break;
            case "proxy":
                if (!_events.TryConsumeNullScalar())
                {
                    ReadProxyInto(builder.GetOrCreateProxy());
                }

                break;
            case "proxy_jump_session_id":
                string? jumpSessionId = SessionYamlScalarParser.ParseNullableString(
                    _events.ReadScalar("overrides.proxy_jump_session_id"));
                if (jumpSessionId is not null)
                {
                    builder.SetProxyJumpSessionId(jumpSessionId);
                }

                break;
            case "theme_name":
                builder.ThemeName = SessionYamlScalarParser.ParseNullableString(_events.ReadScalar("overrides.theme_name"), _pool);
                break;
            case "font_family":
                builder.FontFamily = SessionYamlScalarParser.ParseNullableString(_events.ReadScalar("overrides.font_family"), _pool);
                break;
            default:
                ApplyOverridesSettingField(builder, key);
                break;
        }
    }

    private void ApplyOverridesSettingField(OverridesBuilder builder, string key)
    {
        switch (key)
        {
            case "font_size":
                builder.FontSize = SessionYamlScalarParser.ParseNullableDouble(_events.ReadScalar("overrides.font_size"));
                break;
            case "sftp_auto_open":
                builder.SftpAutoOpen = SessionYamlScalarParser.ParseNullableBool(_events.ReadScalar("overrides.sftp_auto_open"));
                break;
            case "x11_forwarding":
                builder.X11Forwarding = SessionYamlScalarParser.ParseNullableBool(_events.ReadScalar("overrides.x11_forwarding"));
                break;
            case "keep_alive_seconds":
                builder.KeepAliveSeconds = SessionYamlScalarParser.ParseNullableInt(_events.ReadScalar("overrides.keep_alive_seconds"));
                break;
            case "tags":
                ReadStringSequenceInto(builder.GetOrCreateTags());
                break;
            case "environment_variables":
                ReadStringMapInto(builder.GetOrCreateEnvironmentVariables());
                break;
            default:
                _events.SkipValue();
                break;
        }
    }

    private void ReadProxyInto(ProxyBuilder builder)
    {
        if (_events.TryConsumeNullScalar())
        {
            return;
        }

        _events.Expect<MappingStart>("proxy mapping");
        while (_events.Current is not MappingEnd)
        {
            string key = _events.ReadScalar("proxy key").Value;
            switch (key)
            {
                case "type":
                    builder.Type = SessionYamlScalarParser.ParseNullableString(_events.ReadScalar("proxy.type"), _pool) ?? ProxyConfig.TypeNone;
                    break;
                case "host":
                    builder.Host = SessionYamlScalarParser.ParseNullableString(_events.ReadScalar("proxy.host"));
                    break;
                case "port":
                    builder.Port = SessionYamlScalarParser.ParseInt(_events.ReadScalar("proxy.port"));
                    break;
                case "credential_ref":
                    builder.CredentialRef = SessionYamlScalarParser.ParseNullableString(_events.ReadScalar("proxy.credential_ref"));
                    break;
                case "jump_session_id":
                    builder.JumpSessionId = SessionYamlScalarParser.ParseNullableString(_events.ReadScalar("proxy.jump_session_id"));
                    break;
                default:
                    _events.SkipValue();
                    break;
            }
        }

        _events.MoveNext();
    }

    private RecentSessionEntry[] ReadRecentSessions()
    {
        if (_events.TryConsumeNullScalar())
        {
            return Array.Empty<RecentSessionEntry>();
        }

        _events.Expect<SequenceStart>("recent_sessions sequence");
        var list = new List<RecentSessionEntry>();
        while (_events.Current is not SequenceEnd)
        {
            list.Add(ReadRecentEntry());
        }

        _events.MoveNext();
        return list.Count == 0 ? Array.Empty<RecentSessionEntry>() : list.ToArray();
    }

    private RecentSessionEntry ReadRecentEntry()
    {
        _events.Expect<MappingStart>("recent_sessions entry");
        _recentBuilder.Reset();

        while (_events.Current is not MappingEnd)
        {
            string key = _events.ReadScalar("recent_sessions key").Value;
            switch (key)
            {
                case "session_id":
                    _recentBuilder.SessionId = SessionYamlScalarParser.ParseString(_events.ReadScalar("recent_sessions.session_id"));
                    break;
                case "last_used_utc":
                    _recentBuilder.LastUsedUtc = SessionYamlScalarParser.ParseTimestamp(_events.ReadScalar("recent_sessions.last_used_utc"));
                    break;
                default:
                    _events.SkipValue();
                    break;
            }
        }

        _events.MoveNext();
        return _recentBuilder.Build();
    }

    private void ReadStringSequenceInto(List<string> target)
    {
        if (_events.TryConsumeNullScalar())
        {
            return;
        }

        _events.Expect<SequenceStart>("string sequence");
        while (_events.Current is not SequenceEnd)
        {
            target.Add(SessionYamlScalarParser.ParseString(_events.ReadScalar("sequence item"), _pool));
        }

        _events.MoveNext();
    }

    private void ReadStringMapInto(Dictionary<string, string> target)
    {
        if (_events.TryConsumeNullScalar())
        {
            return;
        }

        _events.Expect<MappingStart>("string mapping");
        while (_events.Current is not MappingEnd)
        {
            string mapKey = SessionYamlScalarParser.ParseString(_events.ReadScalar("map key"), _pool);
            string mapValue = SessionYamlScalarParser.ParseNullableString(_events.ReadScalar("map value")) ?? string.Empty;
            target[mapKey] = mapValue;
        }

        _events.MoveNext();
    }
}
