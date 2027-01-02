using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.UI.ViewModels.Protocols;

internal sealed class ResolvedSshLaunchBundle : IDisposable
{
    private readonly List<byte[]> _ownedKeyBuffers;

    public ResolvedSshLaunchBundle(SshConnectionOptions options, List<byte[]> ownedKeyBuffers)
    {
        Options = options;
        _ownedKeyBuffers = ownedKeyBuffers;
    }

    public SshConnectionOptions Options { get; }

    public void Dispose()
    {
        for (int i = 0; i < _ownedKeyBuffers.Count; i++)
        {
            if (_ownedKeyBuffers[i].Length > 0)
            {
                CryptographicOperations.ZeroMemory(_ownedKeyBuffers[i]);
            }
        }

        _ownedKeyBuffers.Clear();
    }
}

internal static class SshConnectionOptionsResolver
{
    public static async Task<ResolvedSshLaunchBundle> ResolveAsync(
        EffectiveSession effective,
        SessionTreeSnapshot? userSnapshot,
        OpenSshConfigSnapshot? openSshSnapshot,
        ISecretResolver? secretResolver,
        string? knownHostsPath,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(effective);

        var ownedKeyBuffers = new List<byte[]>();
        try
        {
            string username = !string.IsNullOrWhiteSpace(effective.Username)
                ? effective.Username.Trim()
                : Environment.UserName;
            int port = effective.Port > 0 ? effective.Port : 22;

            (string? password, byte[]? privateKeyBytes, string? passphrase) =
                await ResolveCredentialsAsync(effective.CredentialRef, effective.ProtocolOptions, secretResolver, ownedKeyBuffers, ct)
                    .ConfigureAwait(false);

            SshProxyOptions? networkProxy = await ResolveNetworkProxyAsync(effective.Proxy, secretResolver, ct)
                .ConfigureAwait(false);

            IReadOnlyList<SshConnectionOptions>? jumpChain = await SshJumpChainResolver.ResolveJumpChainAsync(
                effective,
                userSnapshot,
                openSshSnapshot,
                secretResolver,
                knownHostsPath,
                ownedKeyBuffers,
                ct).ConfigureAwait(false);

            bool allowLegacyCrypto = ParseBoolOption(effective.ProtocolOptions, ProtocolOptionKeys.AllowLegacyCrypto);
            bool useAgent = ParseBoolOption(effective.ProtocolOptions, ProtocolOptionKeys.UseAgent);
            bool forwardAgent = ParseBoolOption(effective.ProtocolOptions, ProtocolOptionKeys.ForwardAgent);
            string? proxyCommand = TryGetNonEmptyOption(effective.ProtocolOptions, ProtocolOptionKeys.ProxyCommand);

            var options = new SshConnectionOptions(
                Host: effective.Host.Trim(),
                Port: port,
                Username: username,
                Password: password,
                PrivateKeyBytes: privateKeyBytes is { Length: > 0 } ? privateKeyBytes : null,
                PrivateKeyPassphrase: passphrase,
                UseAgent: useAgent,
                ForwardAgent: forwardAgent,
                ForwardX11: effective.X11Forwarding,
                X11Display: null,
                AllowLegacyCrypto: allowLegacyCrypto,
                KeepAliveSeconds: Math.Max(0, effective.KeepAliveSeconds),
                JumpChain: jumpChain,
                NetworkProxy: networkProxy,
                KnownHostsPath: knownHostsPath,
                ProxyCommand: proxyCommand);

            return new ResolvedSshLaunchBundle(options, ownedKeyBuffers);
        }
        catch
        {
            foreach (byte[] buf in ownedKeyBuffers)
            {
                CryptographicOperations.ZeroMemory(buf);
            }

            throw;
        }
    }

    internal static async Task<(string? Password, byte[]? PrivateKey, string? Passphrase)> ResolveCredentialsAsync(
        string? credentialRef,
        IReadOnlyDictionary<string, string>? protocolOptions,
        ISecretResolver? secretResolver,
        List<byte[]> ownedKeyBuffers,
        CancellationToken ct)
    {
        string? password = null;
        byte[]? privateKeyBytes = null;
        string? passphrase = null;

        if (!string.IsNullOrWhiteSpace(credentialRef) && secretResolver is not null)
        {
            using SecretEntry? entry = await TryResolveSecretSafeAsync(secretResolver, credentialRef, ct)
                .ConfigureAwait(false);
            if (entry is not null)
            {
                switch (entry.Kind)
                {
                    case SecretKind.Password:
                        password = Encoding.UTF8.GetString(entry.SecretBytes);
                        break;
                    case SecretKind.PrivateKey:
                        privateKeyBytes = entry.SecretBytes.ToArray();
                        ownedKeyBuffers.Add(privateKeyBytes);
                        break;
                    case SecretKind.Passphrase:
                        passphrase = Encoding.UTF8.GetString(entry.SecretBytes);
                        break;
                }
            }
        }

        if (privateKeyBytes is null && protocolOptions is not null)
        {
            privateKeyBytes = await TryLoadIdentityFileAsync(protocolOptions, ct).ConfigureAwait(false);
            if (privateKeyBytes is not null)
            {
                ownedKeyBuffers.Add(privateKeyBytes);
            }
        }

        return (password, privateKeyBytes, passphrase);
    }

    internal static async Task<SecretEntry?> TryResolveSecretSafeAsync(
        ISecretResolver resolver,
        string credentialRef,
        CancellationToken ct)
    {
        try
        {
            return await resolver.ResolveAsync(credentialRef, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    internal static bool ParseBoolOption(IReadOnlyDictionary<string, string> options, string key) =>
        options.TryGetValue(key, out string? raw) && bool.TryParse(raw, out bool value) && value;

    internal static string? TryGetNonEmptyOption(IReadOnlyDictionary<string, string> options, string key) =>
        options.TryGetValue(key, out string? raw) && !string.IsNullOrWhiteSpace(raw) ? raw.Trim() : null;

    private static async Task<byte[]?> TryLoadIdentityFileAsync(
        IReadOnlyDictionary<string, string> options,
        CancellationToken ct)
    {
        string? rawPaths = TryGetNonEmptyOption(options, ProtocolOptionKeys.IdentityFile);
        if (string.IsNullOrWhiteSpace(rawPaths))
        {
            return null;
        }

        foreach (string candidate in rawPaths.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string expanded = ExpandUserPath(candidate);
            if (!File.Exists(expanded))
            {
                continue;
            }

            var info = new FileInfo(expanded);
            if (info.Length is <= 0 or > 1024 * 1024)
            {
                continue;
            }

            return await File.ReadAllBytesAsync(expanded, ct).ConfigureAwait(false);
        }

        return null;
    }

    private static async Task<SshProxyOptions?> ResolveNetworkProxyAsync(
        ProxyConfig? proxy,
        ISecretResolver? secretResolver,
        CancellationToken ct)
    {
        if (proxy is null || string.IsNullOrWhiteSpace(proxy.Host) || proxy.Port <= 0)
        {
            return null;
        }

        SshProxyType proxyType = proxy.Type switch
        {
            ProxyConfig.TypeSocks4 => SshProxyType.Socks4,
            ProxyConfig.TypeSocks5 => SshProxyType.Socks5,
            ProxyConfig.TypeHttpConnect => SshProxyType.HttpConnect,
            _ => SshProxyType.None,
        };

        if (proxyType == SshProxyType.None)
        {
            return null;
        }

        string? proxyUser = null;
        string? proxyPass = null;
        if (!string.IsNullOrWhiteSpace(proxy.CredentialRef) && secretResolver is not null)
        {
            using SecretEntry? secret = await TryResolveSecretSafeAsync(secretResolver, proxy.CredentialRef, ct)
                .ConfigureAwait(false);
            if (secret is not null)
            {
                proxyUser = secret.Username;
                proxyPass = Encoding.UTF8.GetString(secret.SecretBytes);
            }
        }

        return new SshProxyOptions(proxyType, proxy.Host.Trim(), proxy.Port, proxyUser, proxyPass, RemoteDnsResolution: true);
    }

    private static string ExpandUserPath(string path)
    {
        if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, path[2..]);
        }

        return path;
    }
}
