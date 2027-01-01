using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Contracts.Protocols;

public enum HostKeyDecision
{
    Reject = 0,
    AcceptOnce = 1,
    AcceptAndSave = 2,
}

public enum SshProxyType
{
    None = 0,
    Socks4 = 1,
    Socks5 = 2,
    HttpConnect = 3,
}

public sealed record SshProxyOptions(
    SshProxyType Type,
    string Host,
    int Port,
    string? Username = null,
    string? Password = null,
    bool RemoteDnsResolution = true);

public sealed record HostKeyChallenge(
    string Host,
    int Port,
    string Algorithm,
    string Sha256Fingerprint,
    bool IsKeyMismatch,
    string? ExpectedFingerprint);

public sealed record SshConnectionOptions(
    string Host,
    int Port,
    string Username,
    string? Password,
    ReadOnlyMemory<byte>? PrivateKeyBytes,
    string? PrivateKeyPassphrase,
    bool UseAgent,
    bool ForwardAgent,
    bool ForwardX11,
    string? X11Display,
    bool AllowLegacyCrypto,
    int KeepAliveSeconds,
    IReadOnlyList<SshConnectionOptions>? JumpChain = null,
    SshProxyOptions? NetworkProxy = null,
    string? KnownHostsPath = null,
    string? ProxyCommand = null);

public sealed record SshExecResult(
    int ExitCode,
    string StandardOutput,
    string StandardError,
    bool Truncated = false);

public interface ISshTransport : IPtySession
{
    bool IsConnected { get; }

    Task ConnectAsync(
        SshConnectionOptions options,
        Func<HostKeyChallenge, Task<HostKeyDecision>> hostKeyVerifier,
        Func<string, string, bool, Task<string?>> interactivePrompt,
        CancellationToken ct = default);

    Task<ISftpClient> OpenSftpAsync(CancellationToken ct = default);

    Task<SshExecResult> ExecuteCommandAsync(
        string command,
        TimeSpan timeout,
        int maxOutputBytes = 65_536,
        CancellationToken ct = default);

    event Action<bool, string?>? ConnectionStateChanged;
}
