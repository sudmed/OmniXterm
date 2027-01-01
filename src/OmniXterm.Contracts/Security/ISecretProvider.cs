using System.Security.Cryptography;

namespace OmniXterm.Contracts.Security;

public enum SecretKind
{
    Password = 0,
    PrivateKey = 1,
    Passphrase = 2,
    ApiToken = 3,
}

public static class CredentialSchemes
{
    public const string Vault = "vault";
    public const string WinCred = "wincred";
    public const string KeePass = "keepass";
    public const string Cli = "cli";
}

public readonly record struct CredentialReference(string Scheme, string Key)
{
    public static bool TryParse(string? raw, out CredentialReference reference)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            reference = default;
            return false;
        }

        var separatorIndex = raw.IndexOf(':');
        if (separatorIndex <= 0 || separatorIndex >= raw.Length - 1)
        {
            reference = default;
            return false;
        }

        var scheme = raw[..separatorIndex].Trim().ToLowerInvariant();
        var key = raw[(separatorIndex + 1)..].Trim();
        if (scheme.Length == 0 || key.Length == 0)
        {
            reference = default;
            return false;
        }

        reference = new CredentialReference(scheme, key);
        return true;
    }

    public override string ToString() => $"{Scheme}:{Key}";
}

public sealed record SecretEntry(
    string Id,
    string Name,
    SecretKind Kind,
    string? Username,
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

public sealed record SecretMetadata(
    string Id,
    string Name,
    SecretKind Kind,
    string? Username,
    DateTimeOffset UpdatedAtUtc);

public interface ISecretProvider
{
    string Scheme { get; }

    bool IsUnlocked { get; }

    Task<SecretEntry?> GetSecretAsync(string key, CancellationToken ct = default);
}

public interface ISecretResolver
{
    Task<SecretEntry?> ResolveAsync(string credentialRef, CancellationToken ct = default);
}
