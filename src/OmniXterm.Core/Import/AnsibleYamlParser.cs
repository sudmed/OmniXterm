using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Sessions.Yaml;
using YamlDotNet.Core.Events;

namespace OmniXterm.Core.Import;

internal static class AnsibleYamlParser
{
    private const int MaxGroupDepth = 32;

    public static ImportResult Parse(string text, string formatName, string sourceName, CancellationToken ct)
    {
        using var stringReader = new StringReader(text);
        using var boundedReader = new BoundedTextReader(stringReader, ImportEncodingHelper.MaxImportBytes);
        var reader = new SafeYamlEventReader(boundedReader);

        var folders = new List<SessionFolder>();
        var sessions = new List<SessionDefinition>();
        var warnings = new List<ImportWarning>();
        var state = new YamlParseState(sourceName, folders, sessions, warnings, ct);
        var rootGroups = new List<YamlGroupNode>();

        if (!reader.MoveNext())
        {
            return new ImportResult(formatName, sourceName, folders, sessions, warnings);
        }

        reader.Expect<StreamStart>("Ansible YAML stream start");
        if (reader.Current is DocumentStart)
        {
            reader.MoveNext();
            if (reader.Current is MappingStart)
            {
                reader.MoveNext();
                while (reader.Current is not MappingEnd)
                {
                    ct.ThrowIfCancellationRequested();
                    string groupName = reader.ReadScalar("root group key").Value;
                    rootGroups.Add(ReadGroupNode(reader, groupName, depth: 0, state));
                }

                reader.MoveNext();
            }
            else if (reader.Current is not DocumentEnd and not StreamEnd)
            {
                reader.SkipValue();
            }
        }

        foreach (YamlGroupNode root in rootGroups)
        {
            MaterializeGroup(root, parentFolderId: null, inheritedVars: null, state);
        }

        return new ImportResult(formatName, sourceName, folders, sessions, warnings);
    }

    private static YamlGroupNode ReadGroupNode(
        SafeYamlEventReader reader,
        string groupName,
        int depth,
        YamlParseState state)
    {
        state.CancellationToken.ThrowIfCancellationRequested();
        if (depth > MaxGroupDepth)
        {
            throw new InvalidDataException($"Ansible YAML group nesting exceeds maximum depth of {MaxGroupDepth}.");
        }

        var node = new YamlGroupNode(groupName);
        if (reader.TryConsumeNullScalar())
        {
            return node;
        }

        if (reader.Current is not MappingStart)
        {
            reader.SkipValue();
            return node;
        }

        reader.MoveNext();
        while (reader.Current is not MappingEnd)
        {
            state.CancellationToken.ThrowIfCancellationRequested();
            ReadGroupSectionEntry(reader, groupName, node, depth, state);
        }

        reader.MoveNext();
        return node;
    }

    private static void ReadGroupSectionEntry(
        SafeYamlEventReader reader,
        string groupName,
        YamlGroupNode node,
        int depth,
        YamlParseState state)
    {
        string sectionKey = reader.ReadScalar($"group '{groupName}' key").Value;
        if (string.Equals(sectionKey, "vars", StringComparison.OrdinalIgnoreCase))
        {
            ReadVarsMapping(reader, $"group '{groupName}'", node.Vars, state);
        }
        else if (string.Equals(sectionKey, "hosts", StringComparison.OrdinalIgnoreCase))
        {
            ReadHostsMapping(reader, node.Hosts, state);
        }
        else if (string.Equals(sectionKey, "children", StringComparison.OrdinalIgnoreCase))
        {
            ReadChildrenMapping(reader, node.Children, depth + 1, state);
        }
        else
        {
            reader.SkipValue();
        }
    }

    private static void MaterializeGroup(
        YamlGroupNode node,
        string? parentFolderId,
        IReadOnlyDictionary<string, string>? inheritedVars,
        YamlParseState state)
    {
        state.CancellationToken.ThrowIfCancellationRequested();

        string? folderId = parentFolderId;
        if (!string.Equals(node.Name, "all", StringComparison.OrdinalIgnoreCase))
        {
            folderId = $"ansible-f-{state.NextFolderId++}";
            state.Folders.Add(new SessionFolder(folderId, parentFolderId, node.Name));
        }

        IReadOnlyDictionary<string, string> effectiveGroupVars =
            AnsibleInventoryHelpers.MergeVars(inheritedVars, node.Vars);

        foreach ((string alias, int lineNumber, Dictionary<string, string> hostVars) in node.Hosts)
        {
            Dictionary<string, string> merged = AnsibleInventoryHelpers.MergeVars(effectiveGroupVars, hostVars);
            state.Sessions.Add(AnsibleInventoryHelpers.BuildHostSession(
                alias,
                folderId,
                state.NextSessionId++,
                merged,
                state.SourceName,
                lineNumber,
                state.Warnings));
        }

        foreach (YamlGroupNode child in node.Children)
        {
            MaterializeGroup(child, folderId, effectiveGroupVars, state);
        }
    }

    private static void ReadChildrenMapping(
        SafeYamlEventReader reader,
        List<YamlGroupNode> children,
        int nextDepth,
        YamlParseState state)
    {
        if (reader.TryConsumeNullScalar())
        {
            return;
        }

        if (reader.Current is not MappingStart)
        {
            reader.SkipValue();
            return;
        }

        reader.MoveNext();
        while (reader.Current is not MappingEnd)
        {
            state.CancellationToken.ThrowIfCancellationRequested();
            string childGroup = reader.ReadScalar("child group name").Value;
            children.Add(ReadGroupNode(reader, childGroup, nextDepth, state));
        }

        reader.MoveNext();
    }

    private static void ReadHostsMapping(
        SafeYamlEventReader reader,
        List<(string Alias, int LineNumber, Dictionary<string, string> Vars)> hosts,
        YamlParseState state)
    {
        if (reader.TryConsumeNullScalar())
        {
            return;
        }

        if (reader.Current is not MappingStart)
        {
            reader.SkipValue();
            return;
        }

        reader.MoveNext();
        while (reader.Current is not MappingEnd)
        {
            state.CancellationToken.ThrowIfCancellationRequested();
            Scalar aliasScalar = reader.ReadScalar("host alias");
            string alias = aliasScalar.Value;
            int lineNumber = (int)aliasScalar.Start.Line;
            var hostVars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            ReadVarsMapping(reader, $"host '{alias}'", hostVars, state);
            hosts.Add((alias, lineNumber, hostVars));
        }

        reader.MoveNext();
    }

    private static void ReadVarsMapping(
        SafeYamlEventReader reader,
        string scopeLabel,
        Dictionary<string, string> target,
        YamlParseState state)
    {
        if (reader.TryConsumeNullScalar())
        {
            return;
        }

        if (reader.Current is not MappingStart)
        {
            reader.SkipValue();
            return;
        }

        reader.MoveNext();
        while (reader.Current is not MappingEnd)
        {
            state.CancellationToken.ThrowIfCancellationRequested();
            Scalar keyScalar = reader.ReadScalar($"{scopeLabel} var key");
            string key = keyScalar.Value;
            int lineNumber = (int)keyScalar.Start.Line;

            if (reader.Current is Scalar valScalar)
            {
                reader.MoveNext();
                string val = SessionYamlScalarParser.IsNull(valScalar) ? string.Empty : valScalar.Value;
                if (!AnsibleInventoryHelpers.TryStripSensitiveVar(key, val, scopeLabel, state.SourceName, lineNumber, state.Warnings))
                {
                    target[key] = val;
                }
            }
            else
            {
                reader.SkipValue();
            }
        }

        reader.MoveNext();
    }

    private sealed class YamlGroupNode(string name)
    {
        public string Name { get; } = name;
        public Dictionary<string, string> Vars { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<(string Alias, int LineNumber, Dictionary<string, string> Vars)> Hosts { get; } = [];
        public List<YamlGroupNode> Children { get; } = [];
    }

    private sealed class YamlParseState(
        string sourceName,
        List<SessionFolder> folders,
        List<SessionDefinition> sessions,
        List<ImportWarning> warnings,
        CancellationToken ct)
    {
        public string SourceName { get; } = sourceName;
        public List<SessionFolder> Folders { get; } = folders;
        public List<SessionDefinition> Sessions { get; } = sessions;
        public List<ImportWarning> Warnings { get; } = warnings;
        public CancellationToken CancellationToken { get; } = ct;
        public int NextFolderId { get; set; } = 1;
        public int NextSessionId { get; set; } = 1;
    }
}
