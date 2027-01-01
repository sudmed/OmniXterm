using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Sessions.Yaml;

internal static class SessionYamlFieldApplier
{
    public static void ApplyFolderField(
        FolderBuilder builder,
        ReadOnlySpan<char> key,
        ReadOnlySpan<char> value,
        StringPool pool,
        out SubSectionKind nextSubSection)
    {
        nextSubSection = SubSectionKind.None;

        if (key.Equals("id", StringComparison.Ordinal))
        {
            builder.Id = YamlScalarCodec.ParseString(value);
        }
        else if (key.Equals("parent_id", StringComparison.Ordinal))
        {
            builder.ParentId = YamlScalarCodec.ParseNullableString(value, pool);
        }
        else if (key.Equals("name", StringComparison.Ordinal))
        {
            builder.Name = YamlScalarCodec.ParseString(value);
        }
        else if (key.Equals("color_hex", StringComparison.Ordinal))
        {
            builder.ColorHex = YamlScalarCodec.ParseNullableString(value, pool);
        }
        else if (key.Equals("is_read_only", StringComparison.Ordinal))
        {
            builder.IsReadOnly = YamlScalarCodec.ParseBool(value);
        }
        else if (key.Equals("overrides", StringComparison.Ordinal))
        {
            builder.GetOrCreateOverrides();
            nextSubSection = value.IsEmpty ? SubSectionKind.Overrides : SubSectionKind.None;
        }
        else if (value.IsEmpty)
        {
            nextSubSection = SubSectionKind.SkipBlock;
        }
    }

    public static void ApplySessionField(
        SessionBuilder builder,
        ReadOnlySpan<char> key,
        ReadOnlySpan<char> value,
        StringPool pool,
        out SubSectionKind nextSubSection)
    {
        nextSubSection = SubSectionKind.None;

        if (key.Equals("id", StringComparison.Ordinal))
        {
            builder.Id = YamlScalarCodec.ParseString(value);
        }
        else if (key.Equals("folder_id", StringComparison.Ordinal))
        {
            builder.FolderId = YamlScalarCodec.ParseNullableString(value, pool);
        }
        else if (key.Equals("name", StringComparison.Ordinal))
        {
            builder.Name = YamlScalarCodec.ParseString(value);
        }
        else if (key.Equals("protocol", StringComparison.Ordinal))
        {
            builder.Protocol = YamlScalarCodec.ParseProtocol(value);
        }
        else if (key.Equals("host", StringComparison.Ordinal))
        {
            builder.Host = YamlScalarCodec.ParseNullableString(value) ?? string.Empty;
        }
        else if (key.Equals("port", StringComparison.Ordinal))
        {
            builder.Port = YamlScalarCodec.ParseInt(value);
        }
        else if (key.Equals("is_favorite", StringComparison.Ordinal))
        {
            builder.IsFavorite = YamlScalarCodec.ParseBool(value);
        }
        else if (key.Equals("is_read_only", StringComparison.Ordinal))
        {
            builder.IsReadOnly = YamlScalarCodec.ParseBool(value);
        }
        else
        {
            ApplySessionExtendedField(builder, key, value, pool, out nextSubSection);
        }
    }

    private static void ApplySessionExtendedField(
        SessionBuilder builder,
        ReadOnlySpan<char> key,
        ReadOnlySpan<char> value,
        StringPool pool,
        out SubSectionKind nextSubSection)
    {
        nextSubSection = SubSectionKind.None;

        if (key.Equals("notes", StringComparison.Ordinal))
        {
            builder.Notes = YamlScalarCodec.ParseNullableString(value);
        }
        else if (key.Equals("overrides", StringComparison.Ordinal))
        {
            builder.GetOrCreateOverrides();
            nextSubSection = value.IsEmpty ? SubSectionKind.Overrides : SubSectionKind.None;
        }
        else if (key.Equals("protocol_options", StringComparison.Ordinal))
        {
            ApplyMapValue(builder.GetOrCreateProtocolOptions(), value, pool, SubSectionKind.ProtocolOptions, out nextSubSection);
        }
        else if (key.Equals("username", StringComparison.Ordinal) ||
                 key.Equals("credential_ref", StringComparison.Ordinal) ||
                 key.Equals("tags", StringComparison.Ordinal) ||
                 key.Equals("proxy_jump_session_id", StringComparison.Ordinal))
        {
            ApplyOverridesField(builder.GetOrCreateOverrides(), key, value, pool, out nextSubSection);
        }
        else if (value.IsEmpty)
        {
            nextSubSection = SubSectionKind.SkipBlock;
        }
    }

    public static void ApplyOverridesField(
        OverridesBuilder builder,
        ReadOnlySpan<char> key,
        ReadOnlySpan<char> value,
        StringPool pool,
        out SubSectionKind nextSubSection)
    {
        nextSubSection = SubSectionKind.None;

        if (key.Equals("username", StringComparison.Ordinal))
        {
            builder.Username = YamlScalarCodec.ParseNullableString(value, pool);
        }
        else if (key.Equals("credential_ref", StringComparison.Ordinal))
        {
            builder.CredentialRef = YamlScalarCodec.ParseNullableString(value);
        }
        else if (key.Equals("proxy", StringComparison.Ordinal))
        {
            builder.GetOrCreateProxy();
            nextSubSection = value.IsEmpty ? SubSectionKind.Proxy : SubSectionKind.None;
        }
        else if (key.Equals("proxy_jump_session_id", StringComparison.Ordinal))
        {
            builder.SetProxyJumpSessionId(YamlScalarCodec.ParseNullableString(value));
        }
        else if (key.Equals("theme_name", StringComparison.Ordinal))
        {
            builder.ThemeName = YamlScalarCodec.ParseNullableString(value, pool);
        }
        else if (key.Equals("font_family", StringComparison.Ordinal))
        {
            builder.FontFamily = YamlScalarCodec.ParseNullableString(value, pool);
        }
        else if (key.Equals("font_size", StringComparison.Ordinal))
        {
            builder.FontSize = value.IsEmpty ? null : YamlScalarCodec.ParseDouble(value);
        }
        else
        {
            ApplyOverridesFlagAndCollectionField(builder, key, value, pool, out nextSubSection);
        }
    }

    private static void ApplyOverridesFlagAndCollectionField(
        OverridesBuilder builder,
        ReadOnlySpan<char> key,
        ReadOnlySpan<char> value,
        StringPool pool,
        out SubSectionKind nextSubSection)
    {
        nextSubSection = SubSectionKind.None;

        if (key.Equals("sftp_auto_open", StringComparison.Ordinal))
        {
            builder.SftpAutoOpen = value.IsEmpty ? null : YamlScalarCodec.ParseBool(value);
        }
        else if (key.Equals("x11_forwarding", StringComparison.Ordinal))
        {
            builder.X11Forwarding = value.IsEmpty ? null : YamlScalarCodec.ParseBool(value);
        }
        else if (key.Equals("keep_alive_seconds", StringComparison.Ordinal))
        {
            builder.KeepAliveSeconds = value.IsEmpty ? null : YamlScalarCodec.ParseInt(value);
        }
        else if (key.Equals("tags", StringComparison.Ordinal))
        {
            List<string> tags = builder.GetOrCreateTags();
            if (value.IsEmpty)
            {
                nextSubSection = SubSectionKind.TagsBlock;
            }
            else if (value[0] == '[')
            {
                tags.AddRange(YamlScalarCodec.ParseFlowSequence(value, pool));
            }
        }
        else if (key.Equals("environment_variables", StringComparison.Ordinal))
        {
            ApplyMapValue(
                builder.GetOrCreateEnvironmentVariables(),
                value,
                pool,
                SubSectionKind.EnvVarsBlock,
                out nextSubSection);
        }
        else if (value.IsEmpty)
        {
            nextSubSection = SubSectionKind.SkipBlock;
        }
    }

    public static void ApplyProxyField(
        ProxyBuilder builder,
        ReadOnlySpan<char> key,
        ReadOnlySpan<char> value,
        StringPool pool)
    {
        if (key.Equals("type", StringComparison.Ordinal))
        {
            builder.Type = YamlScalarCodec.ParseNullableString(value, pool) ?? ProxyConfig.TypeNone;
        }
        else if (key.Equals("host", StringComparison.Ordinal))
        {
            builder.Host = YamlScalarCodec.ParseNullableString(value);
        }
        else if (key.Equals("port", StringComparison.Ordinal))
        {
            builder.Port = YamlScalarCodec.ParseInt(value);
        }
        else if (key.Equals("credential_ref", StringComparison.Ordinal))
        {
            builder.CredentialRef = YamlScalarCodec.ParseNullableString(value);
        }
        else if (key.Equals("jump_session_id", StringComparison.Ordinal))
        {
            builder.JumpSessionId = YamlScalarCodec.ParseNullableString(value);
        }
    }

    public static void ApplyRecentField(
        RecentBuilder builder,
        ReadOnlySpan<char> key,
        ReadOnlySpan<char> value)
    {
        if (key.Equals("session_id", StringComparison.Ordinal))
        {
            builder.SessionId = YamlScalarCodec.ParseString(value);
        }
        else if (key.Equals("last_used_utc", StringComparison.Ordinal))
        {
            builder.SetLastUsed(value);
        }
    }

    private static void ApplyMapValue(
        Dictionary<string, string> target,
        ReadOnlySpan<char> value,
        StringPool pool,
        SubSectionKind blockKind,
        out SubSectionKind nextSubSection)
    {
        if (value.IsEmpty)
        {
            nextSubSection = blockKind;
            return;
        }

        nextSubSection = SubSectionKind.None;
        if (value[0] == '{')
        {
            foreach (KeyValuePair<string, string> pair in YamlScalarCodec.ParseFlowMap(value, pool))
            {
                target[pair.Key] = pair.Value;
            }
        }
    }
}

internal enum SubSectionKind
{
    None,
    Overrides,
    Proxy,
    TagsBlock,
    EnvVarsBlock,
    ProtocolOptions,
    SkipBlock,
}
