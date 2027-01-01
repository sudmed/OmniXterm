using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Import;

internal static class AnsibleIniParser
{
    public static ImportResult Parse(string text, string formatName, string sourceName, CancellationToken ct)
    {
        var state = new IniParseState();
        ParseLines(text, sourceName, state, ct);

        Dictionary<string, string?> parentMap = BuildParentMap(state.GroupChildren);
        (List<SessionFolder> folders, Dictionary<string, string> folderIds) = BuildFolders(state.GroupOrder, parentMap);
        List<SessionDefinition> sessions = BuildSessions(state, parentMap, folderIds, sourceName, ct);

        return new ImportResult(formatName, sourceName, folders, sessions, state.Warnings);
    }

    private static (List<SessionFolder> Folders, Dictionary<string, string> FolderIds) BuildFolders(
        List<string> groupOrder,
        Dictionary<string, string?> parentMap)
    {
        var folders = new List<SessionFolder>();
        var folderIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        int folderCounter = 1;
        foreach (string group in groupOrder)
        {
            if (!string.Equals(group, "all", StringComparison.OrdinalIgnoreCase))
            {
                folderIds[group] = $"ansible-f-{folderCounter++}";
            }
        }

        foreach (string group in groupOrder)
        {
            if (!folderIds.TryGetValue(group, out string? id))
            {
                continue;
            }

            string? parentId = parentMap.TryGetValue(group, out string? parentName) &&
                               parentName is not null &&
                               folderIds.TryGetValue(parentName, out string? pid)
                ? pid
                : null;
            folders.Add(new SessionFolder(id, parentId, group));
        }

        return (folders, folderIds);
    }

    private static List<SessionDefinition> BuildSessions(
        IniParseState state,
        Dictionary<string, string?> parentMap,
        Dictionary<string, string> folderIds,
        string sourceName,
        CancellationToken ct)
    {
        state.GroupVars.TryGetValue("all", out Dictionary<string, string>? allVars);
        var sessions = new List<SessionDefinition>(state.RawHosts.Count);
        int sessionCounter = 1;

        foreach (RawIniHost host in state.RawHosts)
        {
            ct.ThrowIfCancellationRequested();
            IReadOnlyDictionary<string, string> effective = ResolveInheritedVars(
                host.GroupName, allVars, state.GroupVars, parentMap, host.Vars);

            string? folderId = host.GroupName is not null && folderIds.TryGetValue(host.GroupName, out string? fid)
                ? fid
                : null;

            sessions.Add(AnsibleInventoryHelpers.BuildHostSession(
                host.Alias, folderId, sessionCounter++, effective, sourceName, host.LineNumber, state.Warnings));
        }

        return sessions;
    }

    private static void ParseLines(string text, string sourceName, IniParseState state, CancellationToken ct)
    {
        using var reader = new StringReader(text);
        string? currentGroup = null;
        string currentKind = "hosts";
        int lineNumber = 0;
        string? line;

        while ((line = reader.ReadLine()) is not null)
        {
            ct.ThrowIfCancellationRequested();
            lineNumber++;

            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith(';'))
            {
                continue;
            }

            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                ParseSectionHeader(trimmed[1..^1], out currentGroup, out currentKind);
                RegisterGroup(currentGroup, state.GroupOrder, state.KnownGroups);
                continue;
            }

            DispatchIniLine(trimmed, currentGroup, currentKind, sourceName, lineNumber, state);
        }
    }

    private static void DispatchIniLine(
        string trimmed,
        string? currentGroup,
        string currentKind,
        string sourceName,
        int lineNumber,
        IniParseState state)
    {
        if (currentKind == "vars" && currentGroup is not null)
        {
            ParseGroupVarLine(trimmed, currentGroup, sourceName, lineNumber, state.GroupVars, state.Warnings);
            return;
        }

        if (currentKind == "children" && currentGroup is not null)
        {
            string childGroup = AnsibleInventoryHelpers.StripInlineComment(trimmed);
            if (!string.IsNullOrWhiteSpace(childGroup))
            {
                RegisterGroup(childGroup, state.GroupOrder, state.KnownGroups);
                if (!state.GroupChildren.TryGetValue(currentGroup, out List<string>? list))
                {
                    list = [];
                    state.GroupChildren[currentGroup] = list;
                }

                list.Add(childGroup);
            }

            return;
        }

        ParseHostLine(trimmed, currentGroup, sourceName, lineNumber, state.RawHosts, state.Warnings);
    }

    private static void ParseSectionHeader(string header, out string groupName, out string kind)
    {
        int colon = header.IndexOf(':');
        if (colon > 0)
        {
            groupName = header[..colon].Trim();
            kind = header[(colon + 1)..].Trim().ToLowerInvariant();
        }
        else
        {
            groupName = header.Trim();
            kind = "hosts";
        }
    }

    private static void ParseGroupVarLine(
        string trimmed,
        string groupName,
        string sourceName,
        int lineNumber,
        Dictionary<string, Dictionary<string, string>> groupVars,
        List<ImportWarning> warnings)
    {
        int eq = trimmed.IndexOf('=');
        if (eq <= 0)
        {
            return;
        }

        string key = trimmed[..eq].Trim();
        string val = AnsibleInventoryHelpers.Unquote(trimmed[(eq + 1)..].Trim());

        if (AnsibleInventoryHelpers.TryStripSensitiveVar(key, val, $"group '{groupName}'", sourceName, lineNumber, warnings))
        {
            return;
        }

        if (!groupVars.TryGetValue(groupName, out Dictionary<string, string>? vars))
        {
            vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            groupVars[groupName] = vars;
        }

        vars[key] = val;
    }

    private static void ParseHostLine(
        string trimmed,
        string? groupName,
        string sourceName,
        int lineNumber,
        List<RawIniHost> rawHosts,
        List<ImportWarning> warnings)
    {
        List<string> tokens = AnsibleInventoryHelpers.TokenizeHostLine(trimmed);
        if (tokens.Count == 0)
        {
            return;
        }

        string alias = tokens[0];
        var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 1; i < tokens.Count; i++)
        {
            string token = tokens[i];
            int eq = token.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            string key = token[..eq].Trim();
            string val = AnsibleInventoryHelpers.Unquote(token[(eq + 1)..].Trim());
            if (!AnsibleInventoryHelpers.TryStripSensitiveVar(key, val, $"host '{alias}'", sourceName, lineNumber, warnings))
            {
                vars[key] = val;
            }
        }

        rawHosts.Add(new RawIniHost(alias, groupName, lineNumber, vars));
    }

    private static Dictionary<string, string?> BuildParentMap(Dictionary<string, List<string>> groupChildren)
    {
        var parentMap = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, List<string>> pair in groupChildren)
        {
            string parent = pair.Key;
            if (string.Equals(parent, "all", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (string child in pair.Value)
            {
                if (!string.Equals(child, parent, StringComparison.OrdinalIgnoreCase) &&
                    !WouldCreateCycle(parent, child, parentMap))
                {
                    parentMap.TryAdd(child, parent);
                }
            }
        }

        return parentMap;
    }

    private static bool WouldCreateCycle(
        string candidateParent,
        string child,
        Dictionary<string, string?> parentMap)
    {
        string? current = candidateParent;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { child };
        while (current is not null)
        {
            if (!visited.Add(current))
            {
                return true;
            }

            parentMap.TryGetValue(current, out current);
        }

        return false;
    }

    private static Dictionary<string, string> ResolveInheritedVars(
        string? groupName,
        Dictionary<string, string>? allVars,
        Dictionary<string, Dictionary<string, string>> groupVars,
        Dictionary<string, string?> parentMap,
        Dictionary<string, string> hostVars)
    {
        var chain = new List<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? current = groupName;
        while (!string.IsNullOrWhiteSpace(current) && visited.Add(current))
        {
            chain.Add(current);
            parentMap.TryGetValue(current, out current);
        }

        chain.Reverse();
        Dictionary<string, string> merged = AnsibleInventoryHelpers.MergeVars(allVars, null);
        foreach (string group in chain)
        {
            if (groupVars.TryGetValue(group, out Dictionary<string, string>? gv))
            {
                merged = AnsibleInventoryHelpers.MergeVars(merged, gv);
            }
        }

        return AnsibleInventoryHelpers.MergeVars(merged, hostVars);
    }

    private static void RegisterGroup(string groupName, List<string> order, HashSet<string> known)
    {
        if (!string.IsNullOrWhiteSpace(groupName) && known.Add(groupName))
        {
            order.Add(groupName);
        }
    }

    private sealed class IniParseState
    {
        public Dictionary<string, Dictionary<string, string>> GroupVars { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<string>> GroupChildren { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> GroupOrder { get; } = [];
        public HashSet<string> KnownGroups { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<RawIniHost> RawHosts { get; } = [];
        public List<ImportWarning> Warnings { get; } = [];
    }

    private sealed record RawIniHost(
        string Alias,
        string? GroupName,
        int LineNumber,
        Dictionary<string, string> Vars);
}
