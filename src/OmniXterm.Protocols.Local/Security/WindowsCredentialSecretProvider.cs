using OmniXterm.Contracts.Security;

namespace OmniXterm.Protocols.Local.Security;

public sealed class WindowsCredentialSecretProvider : ISecretProvider
{
    private readonly IWindowsCredentialStore _store;

    public WindowsCredentialSecretProvider(IWindowsCredentialStore? store = null)
    {
        _store = store ?? new WindowsCredentialStore();
    }

    public string Scheme => CredentialSchemes.WinCred;

    public bool IsUnlocked => _store.IsSupported;

    public Task<SecretEntry?> GetSecretAsync(string key, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        if (!_store.IsSupported)
        {
            throw new PlatformNotSupportedException("Windows Credential Manager is only supported on Windows.");
        }

        var normalizedKey = key.StartsWith("//", StringComparison.Ordinal) ? key[2..] : key;
        if (string.IsNullOrWhiteSpace(normalizedKey))
        {
            throw new ArgumentException("Credential target name cannot be empty.", nameof(key));
        }

        using var record = _store.ReadGeneric(normalizedKey);
        if (record is null)
        {
            return Task.FromResult<SecretEntry?>(null);
        }

        var secretCopy = record.SecretBytes.Length == 0
            ? Array.Empty<byte>()
            : record.SecretBytes.ToArray();

        return Task.FromResult<SecretEntry?>(new SecretEntry(
            record.TargetName,
            record.TargetName,
            SecretKind.Password,
            record.UserName,
            secretCopy));
    }
}
