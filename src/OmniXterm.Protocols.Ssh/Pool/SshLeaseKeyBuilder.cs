using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Protocols;

namespace OmniXterm.Protocols.Ssh.Pool;

internal static class SshLeaseKeyBuilder
{
    public const int MaxJumpChainDepth = 8;

    public static string ComputeLeaseKey(SshConnectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var sb = new StringBuilder(128);
        sb.Append(options.Username).Append('@')
            .Append(options.Host.Trim().ToLowerInvariant()).Append(':')
            .Append(options.Port.ToString(CultureInfo.InvariantCulture))
            .Append("|legacy=").Append(options.AllowLegacyCrypto ? '1' : '0')
            .Append("|agent=").Append(options.UseAgent ? '1' : '0')
            .Append("|fwdagent=").Append(options.ForwardAgent ? '1' : '0');

        if (options.PrivateKeyBytes is { IsEmpty: false } keyBytes)
        {
            string keyHash = Convert.ToHexStringLower(SHA256.HashData(keyBytes.Span));
            sb.Append("|key=").Append(keyHash.AsSpan(0, 16));
        }

        if (options.NetworkProxy is { Type: not SshProxyType.None } proxy)
        {
            sb.Append("|proxy=").Append(proxy.Type).Append(':').Append(proxy.Host.Trim().ToLowerInvariant())
                .Append(':').Append(proxy.Port.ToString(CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrWhiteSpace(options.ProxyCommand))
        {
            string cmdHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(options.ProxyCommand.Trim())));
            sb.Append("|pc=").Append(cmdHash.AsSpan(0, 16));
        }

        if (options.JumpChain is { Count: > 0 } jumps)
        {
            sb.Append("|jumps=");
            for (int i = 0; i < jumps.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(',');
                }

                sb.Append(jumps[i].Username).Append('@')
                    .Append(jumps[i].Host.Trim().ToLowerInvariant()).Append(':')
                    .Append(jumps[i].Port.ToString(CultureInfo.InvariantCulture));
            }
        }

        return sb.ToString();
    }

    public static void ValidateJumpChain(SshConnectionOptions options)
    {
        if (options.JumpChain is not { Count: > 0 } jumps)
        {
            return;
        }

        if (jumps.Count > MaxJumpChainDepth)
        {
            throw new InvalidOperationException($"ProxyJump chain exceeds maximum depth of {MaxJumpChainDepth} hops.");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            $"{options.Host.Trim()}:{(options.Port > 0 ? options.Port : 22)}",
        };

        foreach (SshConnectionOptions hop in jumps)
        {
            string hopEndpoint = $"{hop.Host.Trim()}:{(hop.Port > 0 ? hop.Port : 22)}";
            if (!seen.Add(hopEndpoint))
            {
                throw new InvalidOperationException($"Cyclic ProxyJump configuration detected at '{hopEndpoint}'.");
            }
        }
    }
}
