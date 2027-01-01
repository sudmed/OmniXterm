using System.Security.Cryptography;
using OmniXterm.Contracts.Security;

namespace OmniXterm.Core.Security;

internal sealed class VaultState
{
    private readonly Dictionary<string, StoredVaultEntry> _entries = new(StringComparer.Ordinal);
    private byte[]? _masterKey;
    private byte[]? _currentSalt;
    private bool _isUnlocked;

    public bool IsUnlocked => Volatile.Read(ref _isUnlocked);

    public byte[] MasterKey => _masterKey ?? throw new InvalidOperationException("Vault is locked.");

    public byte[] CurrentSalt => _currentSalt ?? throw new InvalidOperationException("Vault is locked.");

    public IEnumerable<StoredVaultEntry> Entries => _entries.Values;

    public void EnsureUnlocked()
    {
        if (!_isUnlocked || _masterKey is null || _currentSalt is null)
        {
            throw new InvalidOperationException("Vault is locked.");
        }
    }

    public void ApplyUnlocked(byte[] masterKey, byte[] salt, Dictionary<string, StoredVaultEntry> loaded)
    {
        Clear();
        _masterKey = masterKey;
        _currentSalt = salt;
        foreach (var pair in loaded)
        {
            _entries[pair.Key] = pair.Value;
        }

        _isUnlocked = true;
    }

    public bool Clear()
    {
        var wasUnlocked = _isUnlocked;
        _isUnlocked = false;
        if (_masterKey is not null)
        {
            CryptographicOperations.ZeroMemory(_masterKey);
            _masterKey = null;
        }

        if (_currentSalt is not null)
        {
            CryptographicOperations.ZeroMemory(_currentSalt);
            _currentSalt = null;
        }

        foreach (var entry in _entries.Values)
        {
            CryptographicOperations.ZeroMemory(entry.SecretBytes);
        }

        _entries.Clear();
        return wasUnlocked;
    }

    public SecretEntry? GetSecretCopy(string key)
    {
        if (!_entries.TryGetValue(key, out var stored) &&
            CredentialReference.TryParse(key, out var credRef) &&
            credRef.Scheme == CredentialSchemes.Vault)
        {
            _entries.TryGetValue(credRef.Key, out stored);
        }

        return stored is null
            ? null
            : new SecretEntry(stored.Id, stored.Name, stored.Kind, stored.Username, stored.SecretBytes.ToArray());
    }

    public void SetEntry(string id, string name, SecretKind kind, string? username, byte[] ownedSecretBytes)
    {
        if (_entries.Remove(id, out var existing))
        {
            CryptographicOperations.ZeroMemory(existing.SecretBytes);
        }

        _entries[id] = new StoredVaultEntry(id, name, kind, username, ownedSecretBytes, DateTimeOffset.UtcNow);
    }

    public bool DeleteEntry(string id)
    {
        if (!_entries.Remove(id, out var existing))
        {
            return false;
        }

        CryptographicOperations.ZeroMemory(existing.SecretBytes);
        return true;
    }

    public IReadOnlyList<SecretMetadata> ListMetadata()
    {
        return _entries.Values
            .Select(e => new SecretMetadata(e.Id, e.Name, e.Kind, e.Username, e.UpdatedAtUtc))
            .ToArray();
    }
}
