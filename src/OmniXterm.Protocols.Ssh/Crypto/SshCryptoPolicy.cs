using Renci.SshNet;

namespace OmniXterm.Protocols.Ssh.Crypto;

public static class SshCryptoPolicy
{
    public static IReadOnlyList<string> ModernKexAlgorithms { get; } =
    [
        "mlkem768x25519-sha256",
        "sntrup761x25519-sha512",
        "sntrup761x25519-sha512@openssh.com",
        "curve25519-sha256",
        "curve25519-sha256@libssh.org",
        "ecdh-sha2-nistp256",
        "ecdh-sha2-nistp384",
        "ecdh-sha2-nistp521",
        "diffie-hellman-group16-sha512",
        "diffie-hellman-group18-sha512",
        "diffie-hellman-group-exchange-sha256",
        "diffie-hellman-group14-sha256",
    ];

    public static IReadOnlyList<string> ModernHostKeyAlgorithms { get; } =
    [
        "ssh-ed25519-cert-v01@openssh.com",
        "ecdsa-sha2-nistp256-cert-v01@openssh.com",
        "ecdsa-sha2-nistp384-cert-v01@openssh.com",
        "ecdsa-sha2-nistp521-cert-v01@openssh.com",
        "rsa-sha2-512-cert-v01@openssh.com",
        "rsa-sha2-256-cert-v01@openssh.com",
        "ssh-ed25519",
        "ecdsa-sha2-nistp256",
        "ecdsa-sha2-nistp384",
        "ecdsa-sha2-nistp521",
        "rsa-sha2-512",
        "rsa-sha2-256",
    ];

    public static IReadOnlyList<string> ModernCiphers { get; } =
    [
        "chacha20-poly1305@openssh.com",
        "aes256-gcm@openssh.com",
        "aes128-gcm@openssh.com",
        "aes256-ctr",
        "aes192-ctr",
        "aes128-ctr",
    ];

    public static IReadOnlyList<string> ModernHmacAlgorithms { get; } =
    [
        "hmac-sha2-256-etm@openssh.com",
        "hmac-sha2-512-etm@openssh.com",
        "hmac-sha2-256",
        "hmac-sha2-512",
    ];

    public static void Apply(ConnectionInfo connectionInfo, bool allowLegacyCrypto)
    {
        ArgumentNullException.ThrowIfNull(connectionInfo);

        ApplyAlgorithmList(connectionInfo.KeyExchangeAlgorithms, ModernKexAlgorithms, allowLegacyCrypto);
        ApplyAlgorithmList(connectionInfo.HostKeyAlgorithms, ModernHostKeyAlgorithms, allowLegacyCrypto);
        ApplyAlgorithmList(connectionInfo.Encryptions, ModernCiphers, allowLegacyCrypto);
        ApplyAlgorithmList(connectionInfo.HmacAlgorithms, ModernHmacAlgorithms, allowLegacyCrypto);
    }

    private static void ApplyAlgorithmList<TValue>(
        IOrderedDictionary<string, TValue> algorithms,
        IReadOnlyList<string> modernPreferred,
        bool allowLegacyCrypto)
    {
        var snapshot = new Dictionary<string, TValue>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, TValue> kvp in algorithms)
        {
            snapshot[kvp.Key] = kvp.Value;
        }

        algorithms.Clear();

        var added = new HashSet<string>(StringComparer.Ordinal);
        foreach (string name in modernPreferred)
        {
            if (snapshot.TryGetValue(name, out TValue? value))
            {
                algorithms[name] = value;
                added.Add(name);
            }
        }

        if (!allowLegacyCrypto)
        {
            return;
        }

        foreach (KeyValuePair<string, TValue> kvp in snapshot)
        {
            if (added.Add(kvp.Key))
            {
                algorithms[kvp.Key] = kvp.Value;
            }
        }
    }
}
