using System.Security.Cryptography;

namespace OmniXterm.Contracts.Security;

public interface IDataProtector
{
    bool IsSupported { get; }

    byte[] Protect(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> entropy = default);

    byte[] Unprotect(ReadOnlySpan<byte> protectedData, ReadOnlySpan<byte> entropy = default);
}

public enum PlatformUnlockResult
{
    Verified = 0,
    Canceled = 1,
    NotAvailable = 2,
    Failed = 3,
}

public interface IPlatformUnlockProvider
{
    Task<bool> IsAvailableAsync(CancellationToken ct = default);

    Task<PlatformUnlockResult> RequestVerificationAsync(string message, CancellationToken ct = default);
}

public enum SystemLockReason
{
    SessionLock = 0,
    RemoteDisconnect = 1,
    Manual = 2,
}

public interface ISystemLockMonitor : IDisposable
{
    bool IsSupported { get; }

    event Action<SystemLockReason>? SystemLocked;
}

public sealed record WindowsCredentialRecord(
    string TargetName,
    string? UserName,
    byte[] SecretBytes) : IDisposable
{
    public void Dispose()
    {
        if (SecretBytes is { Length: > 0 })
        {
            CryptographicOperations.ZeroMemory(SecretBytes);
        }
    }
}

public interface IWindowsCredentialStore
{
    bool IsSupported { get; }

    WindowsCredentialRecord? ReadGeneric(string targetName);

    void WriteGeneric(string targetName, string? userName, ReadOnlySpan<byte> secretBytes);

    bool DeleteGeneric(string targetName);
}
