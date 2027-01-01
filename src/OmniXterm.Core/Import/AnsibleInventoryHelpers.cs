using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Import;

internal static class AnsibleInventoryHelpers
{
    public static SessionDefinition BuildHostSession(
        string hostAlias,
        string? folderId,
        int index,
        IReadOnlyDictionary<string, string> effectiveVars,
        string sourceName,
        int? lineNumber,
        List<ImportWarning> warnings)
    {
        ProtocolType protocol = MapConnection(GetFirst(effectiveVars, "ansible_connection"));
        string rawHost = GetFirst(effectiveVars, "ansible_host", "ansible_ssh_host") ?? hostAlias;

        (string host, int? inlinePort) = ImportEncodingHelper.SplitHostPort(rawHost);
        int port = ImportEncodingHelper.TryParsePort(GetFirst(effectiveVars, "ansible_port", "ansible_ssh_port"), out int varPort)
            ? varPort
            : inlinePort ?? ImportEncodingHelper.GetDefaultPort(protocol);

        string? username = GetFirst(effectiveVars, "ansible_user", "ansible_ssh_user");

        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        string? keyFile = GetFirst(effectiveVars, "ansible_ssh_private_key_file");
        if (!string.IsNullOrWhiteSpace(keyFile))
        {
            options[ProtocolOptionKeys.IdentityFile] = keyFile;
        }

        string? sshCommonArgs = GetFirst(effectiveVars, "ansible_ssh_common_args", "ansible_ssh_extra_args");
        if (!string.IsNullOrWhiteSpace(sshCommonArgs) &&
            sshCommonArgs.Contains("ProxyCommand", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add(new ImportWarning(
                sourceName,
                lineNumber,
                $"Stripped ProxyCommand from Ansible SSH args on host '{hostAlias}' by default."));
        }

        SessionOverrides? overrides = !string.IsNullOrWhiteSpace(username)
            ? new SessionOverrides(Username: username)
            : null;

        return new SessionDefinition(
            Id: $"ansible-s-{index}",
            FolderId: folderId,
            Name: hostAlias,
            Protocol: protocol,
            Host: host,
            Port: port,
            Overrides: overrides,
            ProtocolOptions: options.Count > 0 ? options : null);
    }

    public static bool TryStripSensitiveVar(
        string key,
        string value,
        string scopeLabel,
        string sourceName,
        int? lineNumber,
        List<ImportWarning> warnings)
    {
        if (!IsAnsibleSecretVar(key) && !ImportEncodingHelper.IsAutoCommandFieldName(key))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(value))
        {
            warnings.Add(new ImportWarning(
                sourceName,
                lineNumber,
                $"Stripped sensitive Ansible variable '{key}' from {scopeLabel} by default."));
        }

        return true;
    }

    public static Dictionary<string, string> MergeVars(
        IReadOnlyDictionary<string, string>? parentVars,
        IReadOnlyDictionary<string, string>? childVars)
    {
        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (parentVars is not null)
        {
            foreach (KeyValuePair<string, string> pair in parentVars)
            {
                merged[pair.Key] = pair.Value;
            }
        }

        if (childVars is not null)
        {
            foreach (KeyValuePair<string, string> pair in childVars)
            {
                merged[pair.Key] = pair.Value;
            }
        }

        return merged;
    }

    private static bool IsAnsibleSecretVar(string key)
    {
        string lower = key.Trim().ToLowerInvariant();
        if (lower is "ansible_ssh_private_key_file")
        {
            return false;
        }

        return lower is "ansible_password" or "ansible_ssh_pass" or "ansible_become_pass"
            or "ansible_become_password" or "ansible_winrm_password"
            || ImportEncodingHelper.IsSecretFieldName(lower);
    }

    private static ProtocolType MapConnection(string? connection) => (connection ?? "ssh").Trim().ToLowerInvariant() switch
    {
        "ssh" or "paramiko" or "paramiko_ssh" or "smart" => ProtocolType.Ssh,
        "local" => ProtocolType.LocalShell,
        "docker" or "podman" => ProtocolType.DockerExec,
        "kubectl" => ProtocolType.KubernetesExec,
        "winrm" or "psrp" => ProtocolType.Rdp,
        _ => ProtocolType.Ssh,
    };

    private static string? GetFirst(IReadOnlyDictionary<string, string> vars, params string[] keys)
    {
        foreach (string key in keys)
        {
            if (vars.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }

    public static string StripInlineComment(string value)
    {
        int hash = value.IndexOf('#');
        int semi = value.IndexOf(';');
        int cut = hash >= 0 && semi >= 0 ? Math.Min(hash, semi) : Math.Max(hash, semi);
        return cut >= 0 ? value[..cut].Trim() : value.Trim();
    }

    public static List<string> TokenizeHostLine(string line)
    {
        var tokens = new List<string>();
        int i = 0;
        while (i < line.Length)
        {
            while (i < line.Length && char.IsWhiteSpace(line[i]))
            {
                i++;
            }

            if (i >= line.Length || line[i] == '#' || line[i] == ';')
            {
                break;
            }

            int start = i;
            char quote = '\0';
            while (i < line.Length)
            {
                char c = line[i];
                if (quote != '\0')
                {
                    if (c == quote)
                    {
                        quote = '\0';
                    }
                }
                else if (c is '"' or '\'')
                {
                    quote = c;
                }
                else if (char.IsWhiteSpace(c))
                {
                    break;
                }

                i++;
            }

            tokens.Add(line[start..i]);
        }

        return tokens;
    }

    public static string Unquote(string value)
    {
        if (value.Length >= 2 &&
            ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
        {
            return value[1..^1];
        }

        return value;
    }
}
