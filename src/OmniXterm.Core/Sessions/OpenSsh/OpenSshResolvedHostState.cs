using System.Globalization;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Sessions.OpenSsh;

internal sealed class OpenSshResolvedHostState
{
    public string? HostName { get; private set; }
    public int? Port { get; private set; }
    public string? User { get; private set; }
    public string? ProxyJump { get; private set; }
    public string? ProxyJumpSource { get; private set; }
    public int? ProxyJumpLine { get; private set; }
    public string? ProxyCommand { get; private set; }
    public string? ProxyCommandSource { get; private set; }
    public int? ProxyCommandLine { get; private set; }
    public bool? ForwardAgent { get; private set; }
    public bool? ForwardX11 { get; private set; }
    public int? KeepAliveSeconds { get; private set; }
    public List<string> IdentityFiles { get; } = [];
    public List<string> LocalForwards { get; } = [];
    public List<string> RemoteForwards { get; } = [];
    public List<string> DynamicForwards { get; } = [];

    public void Apply(OpenSshDirective directive, string alias, List<ImportWarning> warnings)
    {
        switch (directive.Keyword.ToLowerInvariant())
        {
            case "hostname": HostName ??= UnquoteSingle(directive.Value); break;
            case "user": User ??= UnquoteSingle(directive.Value); break;
            case "port": ApplyPort(directive, alias, warnings); break;
            case "identityfile": AddUnique(IdentityFiles, UnquoteSingle(directive.Value)); break;
            case "proxyjump": ApplyProxyJump(directive); break;
            case "proxycommand": ApplyProxyCommand(directive); break;
            case "forwardagent": ForwardAgent ??= TryParseSshBool(directive.Value); break;
            case "forwardx11": ForwardX11 ??= TryParseSshBool(directive.Value); break;
            case "serveraliveinterval": ApplyKeepAlive(directive.Value); break;
            case "localforward": AddUnique(LocalForwards, directive.Value.Trim()); break;
            case "remoteforward": AddUnique(RemoteForwards, directive.Value.Trim()); break;
            case "dynamicforward": AddUnique(DynamicForwards, directive.Value.Trim()); break;
        }
    }

    private void ApplyProxyJump(OpenSshDirective directive)
    {
        if (ProxyJump is null)
        {
            ProxyJump = UnquoteSingle(directive.Value);
            ProxyJumpSource = directive.SourceFile;
            ProxyJumpLine = directive.LineNumber;
        }
    }

    private void ApplyProxyCommand(OpenSshDirective directive)
    {
        if (ProxyCommand is null)
        {
            ProxyCommand = directive.Value.Trim();
            ProxyCommandSource = directive.SourceFile;
            ProxyCommandLine = directive.LineNumber;
        }
    }

    private void ApplyKeepAlive(string value)
    {
        if (!KeepAliveSeconds.HasValue &&
            int.TryParse(FirstToken(value), NumberStyles.Integer, CultureInfo.InvariantCulture, out int secs) &&
            secs >= 0)
        {
            KeepAliveSeconds = secs;
        }
    }

    private void ApplyPort(OpenSshDirective directive, string alias, List<ImportWarning> warnings)
    {
        if (Port.HasValue)
        {
            return;
        }

        string token = FirstToken(directive.Value);
        if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) &&
            parsed is >= 1 and <= 65535)
        {
            Port = parsed;
        }
        else
        {
            warnings.Add(new ImportWarning(
                directive.SourceFile,
                directive.LineNumber,
                $"Invalid Port '{token}' for host '{alias}'; defaulting to 22."));
        }
    }

    private static void AddUnique(List<string> list, string value)
    {
        if (!string.IsNullOrWhiteSpace(value) && !list.Contains(value, StringComparer.Ordinal))
        {
            list.Add(value);
        }
    }

    private static string FirstToken(string value)
    {
        List<string> tokens = OpenSshConfigRuleMatcher.TokenizeArguments(value);
        return tokens.Count > 0 ? tokens[0] : string.Empty;
    }

    private static string UnquoteSingle(string value)
    {
        string trimmed = value.Trim();
        return trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"'
            ? trimmed[1..^1]
            : trimmed;
    }

    private static bool? TryParseSshBool(string value)
    {
        string token = FirstToken(value);
        if (string.Equals(token, "yes", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(token, "true", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(token, "no", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(token, "false", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return null;
    }
}
