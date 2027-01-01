using System.Globalization;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Sessions.OpenSsh;

internal static class OpenSshConfigDirectiveApplier
{
    public static async Task<SessionDefinition> ResolveHostAsync(
        string alias,
        string virtualFolderId,
        IReadOnlyList<OpenSshConfigBlock> blocks,
        IProxyCommandTrustStore? trustStore,
        List<ImportWarning> warnings,
        CancellationToken ct)
    {
        OpenSshResolvedHostState state = AccumulateDirectives(alias, blocks, warnings);
        var protocolOptions = new Dictionary<string, string>(StringComparer.Ordinal);
        PopulateMultiOptions(protocolOptions, state);

        if (state.ForwardAgent.HasValue)
        {
            protocolOptions[ProtocolOptionKeys.ForwardAgent] = state.ForwardAgent.Value ? "true" : "false";
        }

        ProxyConfig? proxy = ResolveProxyJump(alias, state, protocolOptions, warnings);
        await ApplyProxyCommandAsync(alias, state, trustStore, protocolOptions, warnings, ct).ConfigureAwait(false);

        return new SessionDefinition(
            Id: $"openssh:{alias}",
            FolderId: virtualFolderId,
            Name: alias,
            Protocol: ProtocolType.Ssh,
            Host: ExpandHostTokens(state.HostName ?? alias, alias),
            Port: state.Port ?? 22,
            Overrides: BuildOverrides(state, proxy),
            IsFavorite: false,
            Notes: null,
            ProtocolOptions: protocolOptions.Count > 0 ? protocolOptions : null,
            IsReadOnly: true);
    }

    private static OpenSshResolvedHostState AccumulateDirectives(
        string alias,
        IReadOnlyList<OpenSshConfigBlock> blocks,
        List<ImportWarning> warnings)
    {
        var state = new OpenSshResolvedHostState();
        for (int i = 0; i < blocks.Count; i++)
        {
            OpenSshConfigBlock block = blocks[i];
            if (!OpenSshConfigRuleMatcher.MatchesCondition(block.Condition, alias, state.HostName, state.User))
            {
                continue;
            }

            foreach (OpenSshDirective directive in block.Directives)
            {
                state.Apply(directive, alias, warnings);
            }
        }

        return state;
    }

    private static ProxyConfig? ResolveProxyJump(
        string alias,
        OpenSshResolvedHostState state,
        Dictionary<string, string> protocolOptions,
        List<ImportWarning> warnings)
    {
        if (string.IsNullOrWhiteSpace(state.ProxyJump) ||
            string.Equals(state.ProxyJump, "none", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        ProxyConfig? proxy = ParseProxyJump(state.ProxyJump);
        if (proxy is not null)
        {
            protocolOptions[ProtocolOptionKeys.ProxyJump] = state.ProxyJump;
            return proxy;
        }

        warnings.Add(new ImportWarning(
            state.ProxyJumpSource ?? alias,
            state.ProxyJumpLine,
            $"Host '{alias}' has malformed ProxyJump '{state.ProxyJump}'; ignored."));
        return null;
    }

    private static async Task ApplyProxyCommandAsync(
        string alias,
        OpenSshResolvedHostState state,
        IProxyCommandTrustStore? trustStore,
        Dictionary<string, string> protocolOptions,
        List<ImportWarning> warnings,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(state.ProxyCommand) ||
            string.Equals(state.ProxyCommand, "none", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string hash = trustStore is not null
            ? trustStore.ComputeCommandHash(state.ProxyCommand)
            : LocalTrustProxyCommandStore.ComputeStaticCommandHash(state.ProxyCommand);

        bool isTrusted = trustStore is not null &&
            await trustStore.IsTrustedAsync(state.ProxyCommand, ct).ConfigureAwait(false);

        protocolOptions[ProtocolOptionKeys.ProxyCommand] = state.ProxyCommand;
        protocolOptions[ProtocolOptionKeys.ProxyCommandSha256] = hash;
        protocolOptions[ProtocolOptionKeys.ProxyCommandTrusted] = isTrusted ? "true" : "false";

        if (!isTrusted)
        {
            warnings.Add(new ImportWarning(
                state.ProxyCommandSource ?? alias,
                state.ProxyCommandLine,
                $"Host '{alias}' defines an unconsented ProxyCommand (SHA-256: {hash}). Explicit approval in local-trust.json is required before execution."));
        }
    }

    private static void PopulateMultiOptions(Dictionary<string, string> options, OpenSshResolvedHostState state)
    {
        if (state.IdentityFiles.Count > 0)
        {
            options[ProtocolOptionKeys.IdentityFile] = string.Join(';', state.IdentityFiles);
        }

        if (state.LocalForwards.Count > 0)
        {
            options[ProtocolOptionKeys.LocalForward] = string.Join(';', state.LocalForwards);
        }

        if (state.RemoteForwards.Count > 0)
        {
            options[ProtocolOptionKeys.RemoteForward] = string.Join(';', state.RemoteForwards);
        }

        if (state.DynamicForwards.Count > 0)
        {
            options[ProtocolOptionKeys.DynamicForward] = string.Join(';', state.DynamicForwards);
        }
    }

    private static SessionOverrides? BuildOverrides(OpenSshResolvedHostState state, ProxyConfig? proxy)
    {
        if (state.User is null && proxy is null && !state.ForwardX11.HasValue && !state.KeepAliveSeconds.HasValue)
        {
            return null;
        }

        return new SessionOverrides(
            Username: state.User,
            Proxy: proxy,
            X11Forwarding: state.ForwardX11,
            KeepAliveSeconds: state.KeepAliveSeconds);
    }

    internal static ProxyConfig? ParseProxyJump(string rawProxyJump)
    {
        string[] hops = rawProxyJump.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (hops.Length == 0)
        {
            return null;
        }

        string firstHop = hops[0];
        int atIdx = firstHop.LastIndexOf('@');
        string hostPort = (atIdx >= 0 ? firstHop[(atIdx + 1)..] : firstHop).Trim();
        if (!TryExtractJumpHostPort(hostPort, out string host, out int port))
        {
            return null;
        }

        return new ProxyConfig(ProxyConfig.TypeJumpHost, Host: host, Port: port, JumpSessionId: rawProxyJump);
    }

    private static bool TryExtractJumpHostPort(string hostPort, out string host, out int port)
    {
        host = string.Empty;
        port = 22;
        if (string.IsNullOrWhiteSpace(hostPort))
        {
            return false;
        }

        if (hostPort.StartsWith('['))
        {
            int close = hostPort.IndexOf(']');
            if (close <= 1)
            {
                return false;
            }

            host = hostPort[1..close].Trim();
            if (close + 2 < hostPort.Length && hostPort[close + 1] == ':')
            {
                TryParsePortToken(hostPort[(close + 2)..], ref port);
            }

            return !string.IsNullOrWhiteSpace(host);
        }

        int colonIdx = hostPort.LastIndexOf(':');
        if (colonIdx > 0 && TryParsePortToken(hostPort[(colonIdx + 1)..], ref port))
        {
            host = hostPort[..colonIdx].Trim();
        }
        else
        {
            host = hostPort;
        }

        return !string.IsNullOrWhiteSpace(host);
    }

    private static bool TryParsePortToken(string token, ref int port)
    {
        if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) &&
            parsed is >= 1 and <= 65535)
        {
            port = parsed;
            return true;
        }

        return false;
    }

    private static string ExpandHostTokens(string template, string alias)
    {
        if (!template.Contains('%', StringComparison.Ordinal))
        {
            return template;
        }

        return template
            .Replace("%h", alias, StringComparison.Ordinal)
            .Replace("%%", "%", StringComparison.Ordinal);
    }
}
