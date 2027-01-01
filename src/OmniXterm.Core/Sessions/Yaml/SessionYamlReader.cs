using System.Text;
using OmniXterm.Contracts.Sessions;
using YamlDotNet.Core.Events;

namespace OmniXterm.Core.Sessions.Yaml;

internal sealed partial class SessionYamlReader
{
    private const int StreamBufferSize = 65_536;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly SafeYamlEventReader _events;
    private readonly StringPool _pool = new();
    private readonly FolderBuilder _folderBuilder = new();
    private readonly SessionBuilder _sessionBuilder = new();
    private readonly RecentBuilder _recentBuilder = new();

    private SessionYamlReader(TextReader reader)
    {
        _events = new SafeYamlEventReader(reader);
    }

    public static SessionTreeSnapshot Read(Stream stream, long maxInputBytes = YamlSessionRepository.MaxYamlFileBytes)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var bounded = new BoundedReadStream(stream, maxInputBytes);
        using var reader = new StreamReader(bounded, Utf8NoBom, detectEncodingFromByteOrderMarks: true, StreamBufferSize, leaveOpen: true);
        return new SessionYamlReader(reader).ParseDocument();
    }

    public static SessionTreeSnapshot Read(TextReader reader, long maxInputBytes = YamlSessionRepository.MaxYamlFileBytes)
    {
        ArgumentNullException.ThrowIfNull(reader);
        using var bounded = new BoundedTextReader(reader, maxInputBytes);
        return new SessionYamlReader(bounded).ParseDocument();
    }

    private SessionTreeSnapshot ParseDocument()
    {
        if (!_events.MoveNext())
        {
            return SessionTreeSnapshot.Empty;
        }

        _events.Expect<StreamStart>("stream start");
        if (_events.Current is StreamEnd)
        {
            return SessionTreeSnapshot.Empty;
        }

        _events.Expect<DocumentStart>("document start");
        SessionTreeSnapshot snapshot = ParseDocumentBody();
        _events.Expect<DocumentEnd>("document end");

        if (_events.Current is not StreamEnd)
        {
            throw new InvalidDataException("Multiple YAML documents are not supported in sessions.yaml.");
        }

        return snapshot;
    }

    private SessionTreeSnapshot ParseDocumentBody()
    {
        if (_events.Current is DocumentEnd || _events.TryConsumeNullScalar())
        {
            return SessionTreeSnapshot.Empty;
        }

        _events.Expect<MappingStart>("root mapping");

        int schemaVersion = SessionTreeSnapshot.CurrentSchemaVersion;
        SessionFolder[] folders = Array.Empty<SessionFolder>();
        SessionDefinition[] sessions = Array.Empty<SessionDefinition>();
        RecentSessionEntry[] recent = Array.Empty<RecentSessionEntry>();

        while (_events.Current is not MappingEnd)
        {
            string key = _events.ReadScalar("root key").Value;
            switch (key)
            {
                case "schema_version":
                    schemaVersion = ParseSchemaVersion();
                    break;
                case "folders":
                    folders = ReadFolders();
                    break;
                case "sessions":
                    sessions = ReadSessions();
                    break;
                case "recent_sessions":
                    recent = ReadRecentSessions();
                    break;
                default:
                    _events.SkipValue();
                    break;
            }
        }

        _events.MoveNext();
        return new SessionTreeSnapshot(schemaVersion, folders, sessions, recent);
    }

    private int ParseSchemaVersion()
    {
        int version = SessionYamlScalarParser.ParseInt(_events.ReadScalar("schema_version"));
        if (version != SessionTreeSnapshot.CurrentSchemaVersion)
        {
            throw new InvalidDataException($"Unsupported sessions.yaml schema_version '{version}'.");
        }

        return version;
    }

    private SessionFolder[] ReadFolders()
    {
        if (_events.TryConsumeNullScalar())
        {
            return Array.Empty<SessionFolder>();
        }

        _events.Expect<SequenceStart>("folders sequence");
        var list = new List<SessionFolder>();
        while (_events.Current is not SequenceEnd)
        {
            list.Add(ReadFolder());
        }

        _events.MoveNext();
        return list.Count == 0 ? Array.Empty<SessionFolder>() : list.ToArray();
    }

    private SessionFolder ReadFolder()
    {
        _events.Expect<MappingStart>("folder entry");
        _folderBuilder.Reset();

        while (_events.Current is not MappingEnd)
        {
            string key = _events.ReadScalar("folder key").Value;
            switch (key)
            {
                case "id":
                    _folderBuilder.Id = SessionYamlScalarParser.ParseString(_events.ReadScalar("folder.id"));
                    break;
                case "parent_id":
                    _folderBuilder.ParentId = SessionYamlScalarParser.ParseNullableString(_events.ReadScalar("folder.parent_id"), _pool);
                    break;
                case "name":
                    _folderBuilder.Name = SessionYamlScalarParser.ParseString(_events.ReadScalar("folder.name"));
                    break;
                case "color_hex":
                    _folderBuilder.ColorHex = SessionYamlScalarParser.ParseNullableString(_events.ReadScalar("folder.color_hex"), _pool);
                    break;
                case "is_read_only":
                    _folderBuilder.IsReadOnly = SessionYamlScalarParser.ParseBool(_events.ReadScalar("folder.is_read_only"));
                    break;
                case "overrides":
                    if (!_events.TryConsumeNullScalar())
                    {
                        ReadOverridesInto(_folderBuilder.GetOrCreateOverrides());
                    }

                    break;
                default:
                    _events.SkipValue();
                    break;
            }
        }

        _events.MoveNext();
        return _folderBuilder.Build();
    }

    private SessionDefinition[] ReadSessions()
    {
        if (_events.TryConsumeNullScalar())
        {
            return Array.Empty<SessionDefinition>();
        }

        _events.Expect<SequenceStart>("sessions sequence");
        var list = new List<SessionDefinition>();
        while (_events.Current is not SequenceEnd)
        {
            list.Add(ReadSession());
        }

        _events.MoveNext();
        return list.Count == 0 ? Array.Empty<SessionDefinition>() : list.ToArray();
    }

    private SessionDefinition ReadSession()
    {
        _events.Expect<MappingStart>("session entry");
        _sessionBuilder.Reset();

        while (_events.Current is not MappingEnd)
        {
            string key = _events.ReadScalar("session key").Value;
            ApplySessionField(_sessionBuilder, key);
        }

        _events.MoveNext();
        return _sessionBuilder.Build();
    }

    private void ApplySessionField(SessionBuilder builder, string key)
    {
        switch (key)
        {
            case "id":
                builder.Id = SessionYamlScalarParser.ParseString(_events.ReadScalar("session.id"));
                break;
            case "folder_id":
                builder.FolderId = SessionYamlScalarParser.ParseNullableString(_events.ReadScalar("session.folder_id"), _pool);
                break;
            case "name":
                builder.Name = SessionYamlScalarParser.ParseString(_events.ReadScalar("session.name"));
                break;
            case "protocol":
                builder.Protocol = SessionYamlScalarParser.ParseProtocol(_events.ReadScalar("session.protocol"));
                break;
            case "host":
                builder.Host = SessionYamlScalarParser.ParseNullableString(_events.ReadScalar("session.host")) ?? string.Empty;
                break;
            case "port":
                builder.Port = SessionYamlScalarParser.ParseInt(_events.ReadScalar("session.port"));
                break;
            case "is_favorite":
                builder.IsFavorite = SessionYamlScalarParser.ParseBool(_events.ReadScalar("session.is_favorite"));
                break;
            case "is_read_only":
                builder.IsReadOnly = SessionYamlScalarParser.ParseBool(_events.ReadScalar("session.is_read_only"));
                break;
            default:
                ApplySessionExtendedField(builder, key);
                break;
        }
    }

    private void ApplySessionExtendedField(SessionBuilder builder, string key)
    {
        switch (key)
        {
            case "notes":
                builder.Notes = SessionYamlScalarParser.ParseNotes(_events.ReadScalar("session.notes"));
                break;
            case "overrides":
                if (!_events.TryConsumeNullScalar())
                {
                    ReadOverridesInto(builder.GetOrCreateOverrides());
                }

                break;
            case "protocol_options":
                if (!_events.TryConsumeNullScalar())
                {
                    ReadStringMapInto(builder.GetOrCreateProtocolOptions());
                }

                break;
            case "username":
            case "credential_ref":
            case "tags":
            case "proxy_jump_session_id":
                if (!_events.TryConsumeNullScalar())
                {
                    ApplyOverridesField(builder.GetOrCreateOverrides(), key);
                }

                break;
            default:
                _events.SkipValue();
                break;
        }
    }
}
