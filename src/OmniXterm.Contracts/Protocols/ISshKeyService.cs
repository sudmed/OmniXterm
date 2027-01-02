using System.Security.Cryptography;

namespace OmniXterm.Contracts.Protocols;

public enum SshKeyAlgorithm
{
    Ed25519 = 0,
    EcdsaP256 = 1,
    EcdsaP384 = 2,
    Rsa2048 = 3,
    Rsa4096 = 4,
    EcdsaP521 = 5,
}

public enum SshKeyFormat
{
    OpenSsh = 0,
    Pkcs8Pem = 1,
    Sec1Pem = 2,
    PuttyPpkV3 = 3,
    PuttyPpkV2 = 4,
}

public sealed record SshPublicKeyInfo(
    string Algorithm,
    int KeyBits,
    byte[] PublicKeyBlob,
    string AuthorizedKeyLine,
    string Sha256Fingerprint,
    string? Comment);

public sealed class GeneratedKeyPair : IDisposable
{
    private readonly byte[] _privateKeyBytes;
    private bool _disposed;

    public GeneratedKeyPair(
        SshKeyAlgorithm algorithm,
        byte[] privateKeyBytes,
        string publicKeyAuthorizedLine,
        string sha256Fingerprint,
        string? comment = null)
    {
        ArgumentNullException.ThrowIfNull(privateKeyBytes);
        ArgumentException.ThrowIfNullOrWhiteSpace(publicKeyAuthorizedLine);
        ArgumentException.ThrowIfNullOrWhiteSpace(sha256Fingerprint);

        Algorithm = algorithm;
        _privateKeyBytes = privateKeyBytes;
        PublicKeyAuthorizedLine = publicKeyAuthorizedLine;
        Sha256Fingerprint = sha256Fingerprint;
        Comment = comment;
    }

    public SshKeyAlgorithm Algorithm { get; }

    public ReadOnlySpan<byte> PrivateKeyBytes
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _privateKeyBytes;
        }
    }

    public string PublicKeyAuthorizedLine { get; }

    public string Sha256Fingerprint { get; }

    public string? Comment { get; }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CryptographicOperations.ZeroMemory(_privateKeyBytes);
    }
}

public interface ISshKeyService
{
    GeneratedKeyPair Generate(SshKeyAlgorithm algorithm, string? comment, string? passphrase);

    string ConvertPrivateKey(
        ReadOnlySpan<byte> inputKey,
        string? inputPassphrase,
        SshKeyFormat targetFormat,
        string? outputPassphrase);

    string ComputeSha256Fingerprint(ReadOnlySpan<byte> publicKeyBytes);

    SshPublicKeyInfo InspectPrivateKey(ReadOnlySpan<byte> inputKey, string? inputPassphrase);
}
