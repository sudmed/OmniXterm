using System.Globalization;
using OmniXterm.Contracts.Sessions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace OmniXterm.Core.Sessions.Yaml;

internal static class SessionYamlWriter
{
    private static readonly EmitterSettings CanonicalSettings = EmitterSettings.Default
        .WithBestIndent(2)
        .WithIndentedSequences()
        .WithNewLine("\n");

    private static readonly StreamStart StreamStartEvent = new();
    private static readonly StreamEnd StreamEndEvent = new();
    private static readonly DocumentStart DocumentStartEvent = new(version: null, tags: null, isImplicit: true);
    private static readonly DocumentEnd DocumentEndEvent = new(isImplicit: true);
    private static readonly MappingStart BlockMappingStart = new(AnchorName.Empty, TagName.Empty, isImplicit: true, MappingStyle.Block);
    private static readonly MappingEnd MappingEndEvent = new();
    private static readonly SequenceStart BlockSequenceStart = new(AnchorName.Empty, TagName.Empty, isImplicit: true, SequenceStyle.Block);
    private static readonly SequenceStart FlowSequenceStart = new(AnchorName.Empty, TagName.Empty, isImplicit: true, SequenceStyle.Flow);
    private static readonly SequenceEnd SequenceEndEvent = new();

    private static readonly Scalar NullScalar = PlainScalar("null");
    private static readonly Scalar TrueScalar = PlainScalar("true");
    private static readonly Scalar FalseScalar = PlainScalar("false");

    private static readonly Scalar KeySchemaVersion = PlainScalar("schema_version");
    private static readonly Scalar KeyFolders = PlainScalar("folders");
    private static readonly Scalar KeySessions = PlainScalar("sessions");
    private static readonly Scalar KeyRecentSessions = PlainScalar("recent_sessions");
    private static readonly Scalar KeyId = PlainScalar("id");
    private static readonly Scalar KeyParentId = PlainScalar("parent_id");
    private static readonly Scalar KeyFolderId = PlainScalar("folder_id");
    private static readonly Scalar KeyName = PlainScalar("name");
    private static readonly Scalar KeyColorHex = PlainScalar("color_hex");
    private static readonly Scalar KeyIsReadOnly = PlainScalar("is_read_only");
    private static readonly Scalar KeyIsFavorite = PlainScalar("is_favorite");
    private static readonly Scalar KeyProtocol = PlainScalar("protocol");
    private static readonly Scalar KeyHost = PlainScalar("host");
    private static readonly Scalar KeyPort = PlainScalar("port");
    private static readonly Scalar KeyNotes = PlainScalar("notes");
    private static readonly Scalar KeyOverrides = PlainScalar("overrides");
    private static readonly Scalar KeyProtocolOptions = PlainScalar("protocol_options");
    private static readonly Scalar KeyUsername = PlainScalar("username");
    private static readonly Scalar KeyCredentialRef = PlainScalar("credential_ref");
    private static readonly Scalar KeyProxy = PlainScalar("proxy");
    private static readonly Scalar KeyThemeName = PlainScalar("theme_name");
    private static readonly Scalar KeyFontFamily = PlainScalar("font_family");
    private static readonly Scalar KeyFontSize = PlainScalar("font_size");
    private static readonly Scalar KeySftpAutoOpen = PlainScalar("sftp_auto_open");
    private static readonly Scalar KeyX11Forwarding = PlainScalar("x11_forwarding");
    private static readonly Scalar KeyKeepAliveSeconds = PlainScalar("keep_alive_seconds");
    private static readonly Scalar KeyTags = PlainScalar("tags");
    private static readonly Scalar KeyEnvironmentVariables = PlainScalar("environment_variables");
    private static readonly Scalar KeyType = PlainScalar("type");
    private static readonly Scalar KeyJumpSessionId = PlainScalar("jump_session_id");
    private static readonly Scalar KeySessionId = PlainScalar("session_id");
    private static readonly Scalar KeyLastUsedUtc = PlainScalar("last_used_utc");

    public static void Write(TextWriter writer, SessionTreeSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(snapshot);

        var emitter = new Emitter(writer, CanonicalSettings);
        emitter.Emit(StreamStartEvent);
        emitter.Emit(DocumentStartEvent);
        emitter.Emit(BlockMappingStart);

        EmitPlain(emitter, KeySchemaVersion, snapshot.SchemaVersion.ToString(CultureInfo.InvariantCulture));
        WriteFolders(emitter, snapshot.Folders);
        WriteSessions(emitter, snapshot.Sessions);

        if (snapshot.RecentSessions is { Count: > 0 })
        {
            WriteRecentSessions(emitter, snapshot.RecentSessions);
        }

        emitter.Emit(MappingEndEvent);
        emitter.Emit(DocumentEndEvent);
        emitter.Emit(StreamEndEvent);
    }

    private static void WriteFolders(Emitter emitter, IReadOnlyList<SessionFolder> folders)
    {
        emitter.Emit(KeyFolders);
        if (folders.Count == 0)
        {
            emitter.Emit(FlowSequenceStart);
            emitter.Emit(SequenceEndEvent);
            return;
        }

        emitter.Emit(BlockSequenceStart);
        for (int i = 0; i < folders.Count; i++)
        {
            WriteFolder(emitter, folders[i]);
        }

        emitter.Emit(SequenceEndEvent);
    }

    private static void WriteFolder(Emitter emitter, SessionFolder folder)
    {
        emitter.Emit(BlockMappingStart);
        EmitQuoted(emitter, KeyId, folder.Id);
        EmitNullableQuoted(emitter, KeyParentId, folder.ParentId);
        EmitQuoted(emitter, KeyName, folder.Name);
        EmitOptionalQuoted(emitter, KeyColorHex, folder.ColorHex);

        if (folder.IsReadOnly)
        {
            EmitBool(emitter, KeyIsReadOnly, true);
        }

        if (folder.Overrides is not null && HasAnyOverrides(folder.Overrides))
        {
            emitter.Emit(KeyOverrides);
            WriteOverrides(emitter, folder.Overrides);
        }

        emitter.Emit(MappingEndEvent);
    }

    private static void WriteSessions(Emitter emitter, IReadOnlyList<SessionDefinition> sessions)
    {
        emitter.Emit(KeySessions);
        if (sessions.Count == 0)
        {
            emitter.Emit(FlowSequenceStart);
            emitter.Emit(SequenceEndEvent);
            return;
        }

        emitter.Emit(BlockSequenceStart);
        for (int i = 0; i < sessions.Count; i++)
        {
            WriteSession(emitter, sessions[i]);
        }

        emitter.Emit(SequenceEndEvent);
    }

    private static void WriteSession(Emitter emitter, SessionDefinition session)
    {
        emitter.Emit(BlockMappingStart);
        EmitQuoted(emitter, KeyId, session.Id);
        EmitNullableQuoted(emitter, KeyFolderId, session.FolderId);
        EmitQuoted(emitter, KeyName, session.Name);
        EmitQuoted(emitter, KeyProtocol, session.Protocol.ToString());
        EmitQuoted(emitter, KeyHost, session.Host);
        EmitPlain(emitter, KeyPort, session.Port.ToString(CultureInfo.InvariantCulture));

        if (session.IsFavorite)
        {
            EmitBool(emitter, KeyIsFavorite, true);
        }

        if (session.IsReadOnly)
        {
            EmitBool(emitter, KeyIsReadOnly, true);
        }

        EmitOptionalQuoted(emitter, KeyNotes, session.Notes);

        if (session.Overrides is not null && HasAnyOverrides(session.Overrides))
        {
            emitter.Emit(KeyOverrides);
            WriteOverrides(emitter, session.Overrides);
        }

        if (session.ProtocolOptions is { Count: > 0 })
        {
            emitter.Emit(KeyProtocolOptions);
            WriteStringMap(emitter, session.ProtocolOptions);
        }

        emitter.Emit(MappingEndEvent);
    }

    private static void WriteRecentSessions(Emitter emitter, IReadOnlyList<RecentSessionEntry> recent)
    {
        emitter.Emit(KeyRecentSessions);
        emitter.Emit(BlockSequenceStart);

        for (int i = 0; i < recent.Count; i++)
        {
            RecentSessionEntry entry = recent[i];
            emitter.Emit(BlockMappingStart);
            EmitQuoted(emitter, KeySessionId, entry.SessionId);
            EmitQuoted(
                emitter,
                KeyLastUsedUtc,
                entry.LastUsedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            emitter.Emit(MappingEndEvent);
        }

        emitter.Emit(SequenceEndEvent);
    }

    private static void WriteOverrides(Emitter emitter, SessionOverrides overrides)
    {
        emitter.Emit(BlockMappingStart);
        EmitOptionalQuoted(emitter, KeyUsername, overrides.Username);
        EmitOptionalQuoted(emitter, KeyCredentialRef, overrides.CredentialRef);

        if (overrides.Proxy is not null)
        {
            emitter.Emit(KeyProxy);
            WriteProxy(emitter, overrides.Proxy);
        }

        EmitOptionalQuoted(emitter, KeyThemeName, overrides.ThemeName);
        EmitOptionalQuoted(emitter, KeyFontFamily, overrides.FontFamily);

        if (overrides.FontSize is not null)
        {
            EmitPlain(emitter, KeyFontSize, overrides.FontSize.Value.ToString("G", CultureInfo.InvariantCulture));
        }

        if (overrides.SftpAutoOpen is not null)
        {
            EmitBool(emitter, KeySftpAutoOpen, overrides.SftpAutoOpen.Value);
        }

        if (overrides.X11Forwarding is not null)
        {
            EmitBool(emitter, KeyX11Forwarding, overrides.X11Forwarding.Value);
        }

        if (overrides.KeepAliveSeconds is not null)
        {
            EmitPlain(emitter, KeyKeepAliveSeconds, overrides.KeepAliveSeconds.Value.ToString(CultureInfo.InvariantCulture));
        }

        if (overrides.Tags is { Count: > 0 })
        {
            WriteStringSequence(emitter, KeyTags, overrides.Tags);
        }

        if (overrides.EnvironmentVariables is { Count: > 0 })
        {
            emitter.Emit(KeyEnvironmentVariables);
            WriteStringMap(emitter, overrides.EnvironmentVariables);
        }

        emitter.Emit(MappingEndEvent);
    }

    private static void WriteProxy(Emitter emitter, ProxyConfig proxy)
    {
        emitter.Emit(BlockMappingStart);
        EmitQuoted(emitter, KeyType, proxy.Type);
        EmitOptionalQuoted(emitter, KeyHost, proxy.Host);

        if (proxy.Port != 0)
        {
            EmitPlain(emitter, KeyPort, proxy.Port.ToString(CultureInfo.InvariantCulture));
        }

        EmitOptionalQuoted(emitter, KeyCredentialRef, proxy.CredentialRef);
        EmitOptionalQuoted(emitter, KeyJumpSessionId, proxy.JumpSessionId);
        emitter.Emit(MappingEndEvent);
    }

    private static void WriteStringSequence(Emitter emitter, Scalar key, IReadOnlyList<string> items)
    {
        emitter.Emit(key);
        emitter.Emit(FlowSequenceStart);
        for (int i = 0; i < items.Count; i++)
        {
            emitter.Emit(QuotedScalar(items[i]));
        }

        emitter.Emit(SequenceEndEvent);
    }

    private static void WriteStringMap(Emitter emitter, IReadOnlyDictionary<string, string> map)
    {
        emitter.Emit(BlockMappingStart);
        foreach (KeyValuePair<string, string> pair in map.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
        {
            emitter.Emit(new Scalar(AnchorName.Empty, TagName.Empty, pair.Key, ScalarStyle.Any, isPlainImplicit: true, isQuotedImplicit: true));
            emitter.Emit(QuotedScalar(pair.Value));
        }

        emitter.Emit(MappingEndEvent);
    }

    private static void EmitPlain(Emitter emitter, Scalar key, string value)
    {
        emitter.Emit(key);
        emitter.Emit(PlainScalar(value));
    }

    private static void EmitBool(Emitter emitter, Scalar key, bool value)
    {
        emitter.Emit(key);
        emitter.Emit(value ? TrueScalar : FalseScalar);
    }

    private static void EmitQuoted(Emitter emitter, Scalar key, string value)
    {
        emitter.Emit(key);
        emitter.Emit(QuotedScalar(value));
    }

    private static void EmitNullableQuoted(Emitter emitter, Scalar key, string? value)
    {
        emitter.Emit(key);
        emitter.Emit(value is null ? NullScalar : QuotedScalar(value));
    }

    private static void EmitOptionalQuoted(Emitter emitter, Scalar key, string? value)
    {
        if (value is null)
        {
            return;
        }

        emitter.Emit(key);
        emitter.Emit(QuotedScalar(value));
    }

    private static Scalar PlainScalar(string value) =>
        new(AnchorName.Empty, TagName.Empty, value, ScalarStyle.Plain, isPlainImplicit: true, isQuotedImplicit: false);

    private static Scalar QuotedScalar(string value) =>
        new(AnchorName.Empty, TagName.Empty, value, ScalarStyle.DoubleQuoted, isPlainImplicit: false, isQuotedImplicit: true);

    private static bool HasAnyOverrides(SessionOverrides o) =>
        o.Username is not null ||
        o.CredentialRef is not null ||
        o.Proxy is not null ||
        o.ThemeName is not null ||
        o.FontFamily is not null ||
        o.FontSize is not null ||
        o.SftpAutoOpen is not null ||
        o.X11Forwarding is not null ||
        o.KeepAliveSeconds is not null ||
        o.Tags is { Count: > 0 } ||
        o.EnvironmentVariables is { Count: > 0 };
}
