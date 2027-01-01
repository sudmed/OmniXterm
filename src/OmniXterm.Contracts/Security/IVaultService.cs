namespace OmniXterm.Contracts.Security;

public sealed record VaultOptions(
    string VaultFilePath,
    string? QuickUnlockKeyFilePath = null,
    TimeSpan IdleLockTimeout = default,
    int Argon2MemoryKiB = 65_536,
    int Argon2Iterations = 3,
    int Argon2Parallelism = 4)
{
    public static readonly TimeSpan DefaultIdleLockTimeout = TimeSpan.FromMinutes(15);

    public TimeSpan EffectiveIdleLockTimeout =>
        IdleLockTimeout > TimeSpan.Zero ? IdleLockTimeout : DefaultIdleLockTimeout;
}

public interface IVaultService : ISecretProvider, IDisposable
{
    bool Exists { get; }

    bool IsQuickUnlockEnabled { get; }

    Task CreateAsync(ReadOnlyMemory<char> masterPassword, CancellationToken ct = default);

    Task<bool> UnlockAsync(ReadOnlyMemory<char> masterPassword, CancellationToken ct = default);

    Task<bool> TryQuickUnlockAsync(CancellationToken ct = default);

    Task EnableQuickUnlockAsync(bool requireUserVerification = false, CancellationToken ct = default);

    Task DisableQuickUnlockAsync(CancellationToken ct = default);

    Task RotateMasterPasswordAsync(
        ReadOnlyMemory<char> currentPassword,
        ReadOnlyMemory<char> newPassword,
        CancellationToken ct = default);

    Task SetSecretAsync(
        string id,
        string name,
        SecretKind kind,
        string? username,
        ReadOnlyMemory<byte> secretBytes,
        CancellationToken ct = default);

    Task DeleteSecretAsync(string id, CancellationToken ct = default);

    Task<IReadOnlyList<SecretMetadata>> ListSecretsAsync(CancellationToken ct = default);

    void NotifyUserActivity();

    void Lock();

    event Action<bool>? LockStateChanged;
}
