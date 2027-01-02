namespace OmniXterm.Contracts.Protocols;

public enum SshAgentKind
{
    WindowsOpenSshPipe = 0,
    Pageant = 1,
    BuiltInVault = 2,
}

public sealed record SshAgentIdentity(
    string Algorithm,
    ReadOnlyMemory<byte> PublicKeyBlob,
    string Sha256Fingerprint,
    string Comment,
    SshAgentKind SourceKind);

public sealed record SshAgentSignRequest(
    ReadOnlyMemory<byte> PublicKeyBlob,
    ReadOnlyMemory<byte> DataToSign,
    uint Flags,
    string? TargetHost = null,
    bool IsForwardedRequest = false);

public interface ISshAgent : IAsyncDisposable
{
    SshAgentKind Kind { get; }

    bool IsAvailable { get; }

    Task<IReadOnlyList<SshAgentIdentity>> ListIdentitiesAsync(CancellationToken ct = default);

    Task<byte[]> SignAsync(
        SshAgentSignRequest request,
        Func<SshAgentSignRequest, Task<bool>>? confirmationCallback = null,
        CancellationToken ct = default);
}

public interface IPageantTransport
{
    bool IsAvailable { get; }

    Task<byte[]> SendRequestAsync(ReadOnlyMemory<byte> requestPayload, CancellationToken ct = default);
}
