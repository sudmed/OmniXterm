using System.Globalization;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.UI.ViewModels.Sessions;

public static class QuickConnectParser
{
    public static bool TryParse(string? rawInput, out SessionDefinition? session)
    {
        session = null;
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return false;
        }

        string trimmed = rawInput.Trim();
        if (IsLocalQuickConnect(trimmed, out ProtocolType localProtocol, out string localName))
        {
            session = new SessionDefinition(
                Id: $"quick-{Guid.NewGuid():N}",
                FolderId: null,
                Name: localName,
                Protocol: localProtocol,
                Host: trimmed,
                Port: 0);
            return true;
        }

        (ProtocolType protocol, string remainder) = ExtractProtocolPrefix(trimmed);
        string? username = null;
        int atIndex = remainder.IndexOf('@');
        if (atIndex > 0 && atIndex < remainder.Length - 1)
        {
            username = remainder[..atIndex].Trim();
            remainder = remainder[(atIndex + 1)..].Trim();
        }

        (string host, int port) = SplitHostPort(remainder, GetDefaultPort(protocol));
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        SessionOverrides? overrides = string.IsNullOrWhiteSpace(username)
            ? null
            : new SessionOverrides(Username: username);
        session = new SessionDefinition(
            Id: $"quick-{Guid.NewGuid():N}",
            FolderId: null,
            Name: string.IsNullOrWhiteSpace(username) ? host : $"{username}@{host}",
            Protocol: protocol,
            Host: host,
            Port: port,
            Overrides: overrides);
        return true;
    }

    public static int GetDefaultPort(ProtocolType protocol) => protocol switch
    {
        ProtocolType.Ssh or ProtocolType.Sftp => 22,
        ProtocolType.Ftp => 21,
        ProtocolType.Ftps => 990,
        ProtocolType.Telnet => 23,
        ProtocolType.Rdp => 3389,
        ProtocolType.Vnc => 5900,
        ProtocolType.Rsh => 514,
        ProtocolType.Xdmcp => 177,
        ProtocolType.Mosh => 60001,
        _ => 0,
    };

    private static bool IsLocalQuickConnect(string input, out ProtocolType protocol, out string name)
    {
        if (input.Equals("local", StringComparison.OrdinalIgnoreCase) ||
            input.Equals("pwsh", StringComparison.OrdinalIgnoreCase) ||
            input.Equals("powershell", StringComparison.OrdinalIgnoreCase) ||
            input.Equals("cmd", StringComparison.OrdinalIgnoreCase))
        {
            protocol = ProtocolType.LocalShell;
            name = input;
            return true;
        }

        if (input.Equals("wsl", StringComparison.OrdinalIgnoreCase))
        {
            protocol = ProtocolType.Wsl;
            name = "WSL";
            return true;
        }

        protocol = ProtocolType.Ssh;
        name = string.Empty;
        return false;
    }

    private static (ProtocolType Protocol, string Remainder) ExtractProtocolPrefix(string input)
    {
        int schemeIdx = input.IndexOf("://", StringComparison.Ordinal);
        if (schemeIdx > 0)
        {
            string scheme = input[..schemeIdx];
            if (Enum.TryParse(scheme, ignoreCase: true, out ProtocolType parsed))
            {
                return (parsed, input[(schemeIdx + 3)..].Trim());
            }
        }

        int spaceIdx = input.IndexOf(' ');
        if (spaceIdx > 0)
        {
            string firstWord = input[..spaceIdx];
            if (Enum.TryParse(firstWord, ignoreCase: true, out ProtocolType parsed))
            {
                return (parsed, input[(spaceIdx + 1)..].Trim());
            }
        }

        return (ProtocolType.Ssh, input);
    }

    private static (string Host, int Port) SplitHostPort(string hostSpec, int defaultPort)
    {
        int colonIdx = hostSpec.LastIndexOf(':');
        if (colonIdx > 0 && colonIdx < hostSpec.Length - 1 &&
            int.TryParse(hostSpec[(colonIdx + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int port) &&
            port is >= 1 and <= 65535)
        {
            return (hostSpec[..colonIdx].Trim(), port);
        }

        return (hostSpec.Trim(), defaultPort);
    }
}
