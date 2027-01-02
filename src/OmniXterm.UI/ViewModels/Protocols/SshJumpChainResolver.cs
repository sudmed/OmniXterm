using System.Globalization;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.UI.ViewModels.Protocols;

internal static class SshJumpChainResolver
{
    public static async Task<IReadOnlyList<SshConnectionOptions>?> ResolveJumpChainAsync(
        EffectiveSession effective,
        SessionTreeSnapshot? userSnapshot,
        OpenSshConfigSnapshot? openSshSnapshot,
        ISecretResolver? secretResolver,
        string? knownHostsPath,
        List<byte[]> ownedKeyBuffers,
        CancellationToken ct)
    {
        string? rawJumpSpec = ExtractRawJumpSpec(effective);
        if (string.IsNullOrWhiteSpace(rawJumpSpec))
        {
            return null;
        }

        string[] tokens = rawJumpSpec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            return null;
        }

        var hops = new List<SshConnectionOptions>(tokens.Length);
        foreach (string token in tokens)
        {
            SshConnectionOptions hop = await ResolveSingleJumpHopAsync(
                token,
                effective.Username,
                userSnapshot,
                openSshSnapshot,
                secretResolver,
                knownHostsPath,
                ownedKeyBuffers,
                ct).ConfigureAwait(false);
            hops.Add(hop);
        }

        return hops;
    }

    internal static (string? User, string Host, int Port) ParseJumpHostToken(string token)
    {
        string working = token.Trim();
        string? user = null;
        int atIdx = working.LastIndexOf('@');
        if (atIdx > 0 && atIdx < working.Length - 1)
        {
            user = working[..atIdx].Trim();
            working = working[(atIdx + 1)..].Trim();
        }

        int port = 22;
        if (working.StartsWith('['))
        {
            int close = working.IndexOf(']');
            if (close > 1)
            {
                string bracketHost = working[1..close].Trim();
                if (close + 2 < working.Length && working[close + 1] == ':'
                    && int.TryParse(working[(close + 2)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int p)
                    && p is >= 1 and <= 65535)
                {
                    port = p;
                }

                return (user, bracketHost, port);
            }
        }

        int colonIdx = working.LastIndexOf(':');
        if (colonIdx > 0
            && int.TryParse(working[(colonIdx + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
            && parsed is >= 1 and <= 65535)
        {
            return (user, working[..colonIdx].Trim(), parsed);
        }

        return (user, working, port);
    }

    private static string? ExtractRawJumpSpec(EffectiveSession effective)
    {
        string? rawJumpSpec = SshConnectionOptionsResolver.TryGetNonEmptyOption(
            effective.ProtocolOptions,
            ProtocolOptionKeys.ProxyJump);

        if (!string.IsNullOrWhiteSpace(rawJumpSpec))
        {
            return rawJumpSpec;
        }

        if (effective.Proxy is not { Type: ProxyConfig.TypeJumpHost } proxyConfig)
        {
            return null;
        }

        return !string.IsNullOrWhiteSpace(proxyConfig.JumpSessionId)
            ? proxyConfig.JumpSessionId
            : !string.IsNullOrWhiteSpace(proxyConfig.Host)
                ? $"{proxyConfig.Host}:{(proxyConfig.Port > 0 ? proxyConfig.Port : 22)}"
                : null;
    }

    private static async Task<SshConnectionOptions> ResolveSingleJumpHopAsync(
        string token,
        string? fallbackUser,
        SessionTreeSnapshot? userSnapshot,
        OpenSshConfigSnapshot? openSshSnapshot,
        ISecretResolver? secretResolver,
        string? knownHostsPath,
        List<byte[]> ownedKeyBuffers,
        CancellationToken ct)
    {
        SessionDefinition? matched = FindMatchingSession(token, userSnapshot, openSshSnapshot);
        if (matched is not null)
        {
            return await BuildHopFromSessionAsync(
                matched,
                fallbackUser,
                secretResolver,
                knownHostsPath,
                ownedKeyBuffers,
                ct).ConfigureAwait(false);
        }

        (string? user, string host, int port) = ParseJumpHostToken(token);
        return new SshConnectionOptions(
            Host: host,
            Port: port,
            Username: user ?? fallbackUser ?? Environment.UserName,
            Password: null,
            PrivateKeyBytes: null,
            PrivateKeyPassphrase: null,
            UseAgent: false,
            ForwardAgent: false,
            ForwardX11: false,
            X11Display: null,
            AllowLegacyCrypto: false,
            KeepAliveSeconds: EffectiveSession.DefaultKeepAliveSeconds,
            KnownHostsPath: knownHostsPath);
    }

    private static async Task<SshConnectionOptions> BuildHopFromSessionAsync(
        SessionDefinition matched,
        string? fallbackUser,
        ISecretResolver? secretResolver,
        string? knownHostsPath,
        List<byte[]> ownedKeyBuffers,
        CancellationToken ct)
    {
        (string? hopPass, byte[]? hopKey, string? hopPassphrase) = await SshConnectionOptionsResolver
            .ResolveCredentialsAsync(
                matched.Overrides?.CredentialRef,
                matched.ProtocolOptions,
                secretResolver,
                ownedKeyBuffers,
                ct).ConfigureAwait(false);

        bool allowLegacy = matched.ProtocolOptions is not null
            && SshConnectionOptionsResolver.ParseBoolOption(matched.ProtocolOptions, ProtocolOptionKeys.AllowLegacyCrypto);

        return new SshConnectionOptions(
            Host: matched.Host,
            Port: matched.Port > 0 ? matched.Port : 22,
            Username: matched.Overrides?.Username ?? fallbackUser ?? Environment.UserName,
            Password: hopPass,
            PrivateKeyBytes: hopKey is { Length: > 0 } ? hopKey : null,
            PrivateKeyPassphrase: hopPassphrase,
            UseAgent: false,
            ForwardAgent: false,
            ForwardX11: false,
            X11Display: null,
            AllowLegacyCrypto: allowLegacy,
            KeepAliveSeconds: matched.Overrides?.KeepAliveSeconds ?? EffectiveSession.DefaultKeepAliveSeconds,
            KnownHostsPath: knownHostsPath);
    }

    private static SessionDefinition? FindMatchingSession(
        string token,
        SessionTreeSnapshot? userSnapshot,
        OpenSshConfigSnapshot? openSshSnapshot)
    {
        if (userSnapshot is not null)
        {
            SessionDefinition? byId = userSnapshot.Sessions.FirstOrDefault(
                s => string.Equals(s.Id, token, StringComparison.OrdinalIgnoreCase)
                     || string.Equals(s.Name, token, StringComparison.OrdinalIgnoreCase));
            if (byId is not null)
            {
                return byId;
            }
        }

        return openSshSnapshot?.Sessions.FirstOrDefault(
            s => string.Equals(s.Name, token, StringComparison.OrdinalIgnoreCase)
                 || string.Equals(s.Id, token, StringComparison.OrdinalIgnoreCase));
    }
}
