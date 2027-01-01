using System.Globalization;
using System.Text;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Import;

internal static class ImportFieldHelpers
{
    public static int GetDefaultPort(ProtocolType protocol) => protocol switch
    {
        ProtocolType.Ssh or ProtocolType.Sftp => 22,
        ProtocolType.Ftp or ProtocolType.Ftps => 21,
        ProtocolType.Telnet => 23,
        ProtocolType.Rdp => 3389,
        ProtocolType.Vnc => 5900,
        ProtocolType.Rsh => 514,
        ProtocolType.Xdmcp => 177,
        ProtocolType.Mosh => 60001,
        _ => 0,
    };

    public static bool TryParsePort(string? raw, out int port)
    {
        if (!string.IsNullOrWhiteSpace(raw) &&
            int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) &&
            parsed is >= 1 and <= 65535)
        {
            port = parsed;
            return true;
        }

        port = 0;
        return false;
    }

    public static bool TryParseProtocol(string? raw, out ProtocolType protocol)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            protocol = ProtocolType.Ssh;
            return false;
        }

        string trimmed = raw.Trim();
        if (char.IsDigit(trimmed[0]) || trimmed[0] is '+' or '-')
        {
            protocol = ProtocolType.Ssh;
            return false;
        }

        if (Enum.TryParse(trimmed, ignoreCase: true, out protocol) && Enum.IsDefined(protocol))
        {
            return true;
        }

        switch (trimmed.ToLowerInvariant())
        {
            case "ssh2":
            case "openssh":
                protocol = ProtocolType.Ssh;
                return true;
            case "local":
            case "shell":
                protocol = ProtocolType.LocalShell;
                return true;
            case "docker":
                protocol = ProtocolType.DockerExec;
                return true;
            case "k8s":
            case "kubectl":
            case "kubernetes":
                protocol = ProtocolType.KubernetesExec;
                return true;
            case "rlogin":
                protocol = ProtocolType.Rsh;
                return true;
            default:
                protocol = ProtocolType.Ssh;
                return false;
        }
    }

    public static bool IsSecretFieldName(string name)
    {
        string lower = name.Trim().ToLowerInvariant();
        if (lower is "credential_ref" or "credentialref")
        {
            return false;
        }

        return lower.Contains("password", StringComparison.Ordinal) ||
               lower.Contains("passwd", StringComparison.Ordinal) ||
               lower.Equals("pass", StringComparison.Ordinal) ||
               lower.Contains("_pass", StringComparison.Ordinal) ||
               lower.Contains("-pass", StringComparison.Ordinal) ||
               lower.Equals("pwd", StringComparison.Ordinal) ||
               lower.EndsWith("_pwd", StringComparison.Ordinal) ||
               lower.EndsWith("-pwd", StringComparison.Ordinal) ||
               lower.StartsWith("pwd_", StringComparison.Ordinal) ||
               lower.StartsWith("pwd-", StringComparison.Ordinal) ||
               lower.Contains("passphrase", StringComparison.Ordinal) ||
               lower.Contains("secret", StringComparison.Ordinal) ||
               lower.Contains("private_key", StringComparison.Ordinal) ||
               lower.Contains("private-key", StringComparison.Ordinal) ||
               lower.Contains("privatekey", StringComparison.Ordinal) ||
               lower.Contains("api_key", StringComparison.Ordinal) ||
               lower.Contains("api-key", StringComparison.Ordinal) ||
               lower.Contains("apikey", StringComparison.Ordinal) ||
               lower.Contains("token", StringComparison.Ordinal);
    }

    public static bool IsAutoCommandFieldName(string name)
    {
        string lower = name.Trim().ToLowerInvariant();
        return lower is "command" or "cmd" or "startup_command" or "startupcommand" or "startup-command"
            or "autocommand" or "auto_command" or "auto-command" or "auto_exec" or "autoexec"
            or "remote_command" or "remotecommand" or "remote-command" or "exec" or "login_command"
            or "alternate shell" or "remoteapplicationprogram" or "remoteapplicationcmdline";
    }

    public static (string Host, int? Port) SplitHostPort(string rawAddress)
    {
        string trimmed = rawAddress.Trim();
        if (trimmed.StartsWith('['))
        {
            int close = trimmed.IndexOf(']');
            if (close > 1)
            {
                string ipv6 = trimmed[1..close];
                if (close + 2 < trimmed.Length && trimmed[close + 1] == ':' &&
                    TryParsePort(trimmed[(close + 2)..], out int p))
                {
                    return (ipv6, p);
                }

                return (ipv6, null);
            }
        }

        int firstColon = trimmed.IndexOf(':');
        int lastColon = trimmed.LastIndexOf(':');
        if (firstColon > 0 && firstColon == lastColon &&
            TryParsePort(trimmed[(lastColon + 1)..], out int port))
        {
            return (trimmed[..lastColon].Trim(), port);
        }

        return (trimmed, null);
    }
}

internal sealed class ImportFolderBuilder
{
    private readonly List<SessionFolder> _folders = [];
    private readonly Dictionary<string, string> _pathToId = new(StringComparer.OrdinalIgnoreCase);
    private int _nextId = 1;

    public IReadOnlyList<SessionFolder> Folders => _folders;

    public string? EnsureFolderPath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return null;
        }

        string[] segments = rawPath.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length == 0)
        {
            return null;
        }

        string? parentId = null;
        var keyBuilder = new StringBuilder();
        for (int i = 0; i < segments.Length; i++)
        {
            if (i > 0)
            {
                keyBuilder.Append('/');
            }

            keyBuilder.Append(segments[i]);
            string pathKey = keyBuilder.ToString();

            if (!_pathToId.TryGetValue(pathKey, out string? folderId))
            {
                folderId = $"imp-f-{_nextId++}";
                _pathToId[pathKey] = folderId;
                _folders.Add(new SessionFolder(folderId, parentId, segments[i]));
            }

            parentId = folderId;
        }

        return parentId;
    }
}
