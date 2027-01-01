using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Sessions.Yaml;

internal sealed class SessionYamlReader
{
    private readonly StringPool _pool = new();
    private readonly List<SessionFolder> _folders = [];
    private readonly List<SessionDefinition> _sessions = [];
    private readonly List<RecentSessionEntry> _recent = [];
    private readonly Stack<(SubSectionKind Kind, int HeaderIndent)> _subStack = new(4);

    private int _schemaVersion = SessionTreeSnapshot.CurrentSchemaVersion;
    private TopSectionKind _topSection = TopSectionKind.None;
    private int _itemIndent = -1;
    private FolderBuilder? _currentFolder;
    private SessionBuilder? _currentSession;
    private RecentBuilder? _currentRecent;
    private string? _pendingLine;

    public static SessionTreeSnapshot Read(TextReader reader)
    {
        var parser = new SessionYamlReader();
        return parser.Parse(reader);
    }

    private SessionTreeSnapshot Parse(TextReader reader)
    {
        while (ReadNextLine(reader, out string? rawLine))
        {
            ProcessRawLine(reader, rawLine!);
        }

        FlushCurrentItem();
        return new SessionTreeSnapshot(
            _schemaVersion,
            _folders.Count == 0 ? Array.Empty<SessionFolder>() : _folders.ToArray(),
            _sessions.Count == 0 ? Array.Empty<SessionDefinition>() : _sessions.ToArray(),
            _recent.Count == 0 ? Array.Empty<RecentSessionEntry>() : _recent.ToArray());
    }

    private bool ReadNextLine(TextReader reader, out string? line)
    {
        if (_pendingLine is not null)
        {
            line = _pendingLine;
            _pendingLine = null;
            return true;
        }

        line = reader.ReadLine();
        return line is not null;
    }

    private void ProcessRawLine(TextReader reader, string rawLine)
    {
        ReadOnlySpan<char> span = rawLine.AsSpan();
        int indent = YamlScalarCodec.CountLeadingSpaces(span);
        ReadOnlySpan<char> content = YamlScalarCodec.StripComment(span[indent..]);

        if (content.IsEmpty)
        {
            return;
        }

        if (indent == 0 && (content.Equals("---", StringComparison.Ordinal) || content.Equals("...", StringComparison.Ordinal)))
        {
            return;
        }

        if (indent == 0)
        {
            HandleRootLine(content);
            return;
        }

        if (_topSection == TopSectionKind.Skip || _topSection == TopSectionKind.None)
        {
            return;
        }

        PopFinishedSubSections(indent, content);

        if (_subStack.Count > 0 && _subStack.Peek().Kind == SubSectionKind.SkipBlock)
        {
            return;
        }

        if (_subStack.Count > 0 && _subStack.Peek().Kind == SubSectionKind.TagsBlock)
        {
            HandleTagSequenceLine(content);
            return;
        }

        if (IsNewSequenceItem(indent, content))
        {
            StartNewSequenceItem(reader, indent, content);
            return;
        }

        ApplyPropertyLine(reader, indent, content);
    }

    private void HandleRootLine(ReadOnlySpan<char> content)
    {
        FlushCurrentItem();
        _itemIndent = -1;
        _subStack.Clear();

        if (!YamlScalarCodec.TrySplitKeyValue(content, out ReadOnlySpan<char> key, out ReadOnlySpan<char> value))
        {
            throw new InvalidDataException($"Expected root YAML key-value pair near '{content.ToString()}'.");
        }

        if (key.Equals("schema_version", StringComparison.Ordinal))
        {
            _schemaVersion = YamlScalarCodec.ParseInt(value);
            if (_schemaVersion != SessionTreeSnapshot.CurrentSchemaVersion)
            {
                throw new InvalidDataException($"Unsupported sessions.yaml schema_version '{_schemaVersion}'.");
            }

            _topSection = TopSectionKind.None;
            return;
        }

        if (key.Equals("folders", StringComparison.Ordinal))
        {
            _topSection = value.Equals("[]", StringComparison.Ordinal) ? TopSectionKind.None : TopSectionKind.Folders;
        }
        else if (key.Equals("sessions", StringComparison.Ordinal))
        {
            _topSection = value.Equals("[]", StringComparison.Ordinal) ? TopSectionKind.None : TopSectionKind.Sessions;
        }
        else if (key.Equals("recent_sessions", StringComparison.Ordinal))
        {
            _topSection = value.Equals("[]", StringComparison.Ordinal) ? TopSectionKind.None : TopSectionKind.RecentSessions;
        }
        else
        {
            _topSection = TopSectionKind.Skip;
        }
    }

    private void PopFinishedSubSections(int indent, ReadOnlySpan<char> content)
    {
        while (_subStack.Count > 0)
        {
            (SubSectionKind kind, int headerIndent) = _subStack.Peek();
            if (kind == SubSectionKind.TagsBlock && indent == headerIndent && IsDashSequence(content))
            {
                break;
            }

            if (indent <= headerIndent)
            {
                _subStack.Pop();
            }
            else
            {
                break;
            }
        }
    }

    private bool IsNewSequenceItem(int indent, ReadOnlySpan<char> content)
    {
        if (!IsDashSequence(content))
        {
            return false;
        }

        return _subStack.Count == 0 && (_itemIndent < 0 || indent <= _itemIndent);
    }

    private static bool IsDashSequence(ReadOnlySpan<char> content) =>
        content.Length == 1 && content[0] == '-' ||
        content.Length >= 2 && content[0] == '-' && char.IsWhiteSpace(content[1]);

    private void StartNewSequenceItem(TextReader reader, int indent, ReadOnlySpan<char> content)
    {
        FlushCurrentItem();
        _itemIndent = indent;
        _subStack.Clear();

        switch (_topSection)
        {
            case TopSectionKind.Folders:
                _currentFolder = new FolderBuilder();
                break;
            case TopSectionKind.Sessions:
                _currentSession = new SessionBuilder();
                break;
            case TopSectionKind.RecentSessions:
                _currentRecent = new RecentBuilder();
                break;
        }

        if (content.Length > 1)
        {
            ReadOnlySpan<char> remainder = content[1..].TrimStart();
            if (!remainder.IsEmpty)
            {
                ApplyPropertyLine(reader, indent + 2, remainder);
            }
        }
    }

    private void HandleTagSequenceLine(ReadOnlySpan<char> content)
    {
        if (!IsDashSequence(content))
        {
            return;
        }

        ReadOnlySpan<char> itemValue = content.Length > 1 ? content[1..].Trim() : ReadOnlySpan<char>.Empty;
        if (itemValue.IsEmpty)
        {
            return;
        }

        OverridesBuilder? overrides = _currentSession?.GetOrCreateOverrides() ?? _currentFolder?.GetOrCreateOverrides();
        overrides?.GetOrCreateTags().Add(YamlScalarCodec.ParseString(itemValue, _pool));
    }

    private void ApplyPropertyLine(TextReader reader, int indent, ReadOnlySpan<char> content)
    {
        if (!YamlScalarCodec.TrySplitKeyValue(content, out ReadOnlySpan<char> key, out ReadOnlySpan<char> value))
        {
            throw new InvalidDataException($"Invalid YAML mapping entry '{content.ToString()}'.");
        }

        if (_subStack.Count > 0)
        {
            ApplySubSectionProperty(indent, key, value);
            return;
        }

        if (_currentFolder is not null)
        {
            SessionYamlFieldApplier.ApplyFolderField(_currentFolder, key, value, _pool, out SubSectionKind next);
            PushSubSectionIfNeeded(next, indent);
            return;
        }

        if (_currentSession is not null)
        {
            if (key.Equals("notes", StringComparison.Ordinal) && IsBlockScalarIndicator(value))
            {
                _currentSession.Notes = ReadBlockScalar(reader, indent, value);
                return;
            }

            SessionYamlFieldApplier.ApplySessionField(_currentSession, key, value, _pool, out SubSectionKind next);
            PushSubSectionIfNeeded(next, indent);
            return;
        }

        if (_currentRecent is not null)
        {
            SessionYamlFieldApplier.ApplyRecentField(_currentRecent, key, value);
        }
    }

    private void ApplySubSectionProperty(int indent, ReadOnlySpan<char> key, ReadOnlySpan<char> value)
    {
        SubSectionKind active = _subStack.Peek().Kind;
        switch (active)
        {
            case SubSectionKind.Overrides:
                OverridesBuilder overrides = _currentSession is not null
                    ? _currentSession.GetOrCreateOverrides()
                    : _currentFolder!.GetOrCreateOverrides();
                SessionYamlFieldApplier.ApplyOverridesField(overrides, key, value, _pool, out SubSectionKind next);
                PushSubSectionIfNeeded(next, indent);
                break;

            case SubSectionKind.Proxy:
                ProxyBuilder proxy = (_currentSession?.GetOrCreateOverrides() ?? _currentFolder!.GetOrCreateOverrides())
                    .GetOrCreateProxy();
                SessionYamlFieldApplier.ApplyProxyField(proxy, key, value, _pool);
                break;

            case SubSectionKind.EnvVarsBlock:
                Dictionary<string, string> env = (_currentSession?.GetOrCreateOverrides() ?? _currentFolder!.GetOrCreateOverrides())
                    .GetOrCreateEnvironmentVariables();
                env[YamlScalarCodec.ParseString(key, _pool)] = YamlScalarCodec.ParseNullableString(value) ?? string.Empty;
                break;

            case SubSectionKind.ProtocolOptions:
                if (_currentSession is not null)
                {
                    _currentSession.GetOrCreateProtocolOptions()[YamlScalarCodec.ParseString(key, _pool)] =
                        YamlScalarCodec.ParseNullableString(value) ?? string.Empty;
                }
                break;
        }
    }

    private void PushSubSectionIfNeeded(SubSectionKind next, int indent)
    {
        if (next != SubSectionKind.None)
        {
            _subStack.Push((next, indent));
        }
    }

    private void FlushCurrentItem()
    {
        if (_currentFolder is not null)
        {
            _folders.Add(_currentFolder.Build());
            _currentFolder = null;
        }
        else if (_currentSession is not null)
        {
            _sessions.Add(_currentSession.Build());
            _currentSession = null;
        }
        else if (_currentRecent is not null)
        {
            _recent.Add(_currentRecent.Build());
            _currentRecent = null;
        }
    }

    private static bool IsBlockScalarIndicator(ReadOnlySpan<char> value) =>
        value.Length >= 1 && (value[0] == '|' || value[0] == '>');

    private string ReadBlockScalar(TextReader reader, int keyIndent, ReadOnlySpan<char> indicator)
    {
        string value = YamlBlockScalarReader.Read(reader, keyIndent, indicator, out string? pushedBack);
        _pendingLine = pushedBack;
        return value;
    }

    private enum TopSectionKind
    {
        None,
        Folders,
        Sessions,
        RecentSessions,
        Skip,
    }
}
