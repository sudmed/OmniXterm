using System.Runtime.CompilerServices;
using Renci.SshNet;

[assembly: InternalsVisibleTo("OmniXterm.UnitTests")]
[assembly: InternalsVisibleTo("OmniXterm.IntegrationTests")]

namespace OmniXterm.Protocols.Ssh;

public static class SshProtocolModule
{
    public const string ModuleName = "OmniXterm.Protocols.Ssh";

    public static string SshNetAssemblyVersion =>
        typeof(SshClient).Assembly.GetName().Version?.ToString() ?? "unknown";

    public static IReadOnlyList<string> DefaultModernHostKeyAlgorithms { get; } =
    [
        "ssh-ed25519",
        "ecdsa-sha2-nistp256",
        "ecdsa-sha2-nistp384",
        "ecdsa-sha2-nistp521",
        "rsa-sha2-512",
        "rsa-sha2-256",
    ];

    public static IReadOnlyList<string> DefaultModernCiphers { get; } =
    [
        "chacha20-poly1305@openssh.com",
        "aes256-gcm@openssh.com",
        "aes256-ctr",
        "aes128-ctr",
    ];

    public static IReadOnlyList<string> DefaultModernKexAlgorithms { get; } =
    [
        "curve25519-sha256",
        "curve25519-sha256@libssh.org",
        "ecdh-sha2-nistp256",
        "ecdh-sha2-nistp384",
        "ecdh-sha2-nistp521",
        "diffie-hellman-group16-sha512",
    ];
}
