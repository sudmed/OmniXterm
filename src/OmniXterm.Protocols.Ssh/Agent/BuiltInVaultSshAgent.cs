using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;
using OmniXterm.Protocols.Ssh.Keys;

namespace OmniXterm.Protocols.Ssh.Agent;

public sealed class BuiltInVaultSshAgent : ISshAgent
{
    private const string PassphraseSuffix = ".passphrase";

    private readonly IVaultService _vaultService;
    private readonly ConcurrentDictionary<string, byte[]> _sessionPassphrases = new(StringComparer.Ordinal);
    private int _disposed;

    public BuiltInVaultSshAgent(IVaultService vaultService)
    {
        ArgumentNullException.ThrowIfNull(vaultService);
        _vaultService = vaultService;
        _vaultService.LockStateChanged += OnVaultLockStateChanged;
    }

    public SshAgentKind Kind => SshAgentKind.BuiltInVault;

    public bool IsAvailable => Volatile.Read(ref _disposed) == 0 && _vaultService.IsUnlocked;

    public bool RequireForwardingConfirmation { get; set; } = true;

    public Func<SshAgentSignRequest, Task<bool>>? DefaultConfirmationCallback { get; set; }

    public void CachePassphraseForSession(string vaultKeyId, string passphrase)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(vaultKeyId);
        if (!_vaultService.IsUnlocked)
        {
            throw new InvalidOperationException("Cannot cache SSH key passphrase while Vault is locked.");
        }

        byte[] encoded = Encoding.UTF8.GetBytes(passphrase);
        _sessionPassphrases.AddOrUpdate(
            vaultKeyId,
            encoded,
            (_, previous) =>
            {
                CryptographicOperations.ZeroMemory(previous);
                return encoded;
            });
    }

    public async Task AddPrivateKeyAsync(
        string id,
        string name,
        ReadOnlyMemory<byte> privateKeyBytes,
        string? passphrase = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        EnsureVaultUnlocked();

        // Validate key can be parsed before saving into Vault.
        _ = SshKeyService.ParsePrivateKey(privateKeyBytes.Span, passphrase);

        await _vaultService.SetSecretAsync(
            id,
            name,
            SecretKind.PrivateKey,
            username: null,
            privateKeyBytes,
            ct).ConfigureAwait(false);

        if (!string.IsNullOrEmpty(passphrase))
        {
            byte[] passBytes = Encoding.UTF8.GetBytes(passphrase);
            try
            {
                await _vaultService.SetSecretAsync(
                    id + PassphraseSuffix,
                    $"{name} (Passphrase)",
                    SecretKind.Passphrase,
                    username: null,
                    passBytes,
                    ct).ConfigureAwait(false);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(passBytes);
            }
        }
    }

    public async Task RemovePrivateKeyAsync(string id, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        EnsureVaultUnlocked();

        await _vaultService.DeleteSecretAsync(id, ct).ConfigureAwait(false);
        try
        {
            await _vaultService.DeleteSecretAsync(id + PassphraseSuffix, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException)
        {
            Debug.WriteLine($"No companion passphrase secret found for '{id}': {ex.Message}");
        }

        if (_sessionPassphrases.TryRemove(id, out byte[]? cached))
        {
            CryptographicOperations.ZeroMemory(cached);
        }
    }

    public async Task<IReadOnlyList<SshAgentIdentity>> ListIdentitiesAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (!_vaultService.IsUnlocked)
        {
            return Array.Empty<SshAgentIdentity>();
        }

        IReadOnlyList<SecretMetadata> secrets = await _vaultService.ListSecretsAsync(ct).ConfigureAwait(false);
        var identities = new List<SshAgentIdentity>();

        foreach (SecretMetadata meta in secrets)
        {
            if (meta.Kind != SecretKind.PrivateKey)
            {
                continue;
            }

            SshAgentIdentity? identity = await TryLoadIdentityAsync(meta, ct).ConfigureAwait(false);
            if (identity is not null)
            {
                identities.Add(identity);
            }
        }

        return identities;
    }

    public async Task<byte[]> SignAsync(
        SshAgentSignRequest request,
        Func<SshAgentSignRequest, Task<bool>>? confirmationCallback = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(request);
        EnsureVaultUnlocked();

        if (request.IsForwardedRequest && RequireForwardingConfirmation)
        {
            Func<SshAgentSignRequest, Task<bool>>? callback = confirmationCallback ?? DefaultConfirmationCallback;
            if (callback is null)
            {
                throw new UnauthorizedAccessException(
                    "Forwarded SSH agent signing requires an explicit confirmation callback.");
            }

            bool approved = await callback(request).ConfigureAwait(false);
            if (!approved)
            {
                throw new UnauthorizedAccessException("Forwarded SSH agent signing request was rejected by user.");
            }
        }

        IReadOnlyList<SecretMetadata> secrets = await _vaultService.ListSecretsAsync(ct).ConfigureAwait(false);
        foreach (SecretMetadata meta in secrets)
        {
            if (meta.Kind != SecretKind.PrivateKey)
            {
                continue;
            }

            byte[]? signature = await TrySignWithSecretAsync(meta, request, ct).ConfigureAwait(false);
            if (signature is not null)
            {
                return signature;
            }
        }

        throw new KeyNotFoundException("Requested SSH public key was not found in the unlocked Built-in Vault Agent.");
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return ValueTask.CompletedTask;
        }

        _vaultService.LockStateChanged -= OnVaultLockStateChanged;
        ClearSessionPassphrases();
        return ValueTask.CompletedTask;
    }

    private async Task<SshAgentIdentity?> TryLoadIdentityAsync(SecretMetadata meta, CancellationToken ct)
    {
        using SecretEntry? entry = await _vaultService.GetSecretAsync(meta.Id, ct).ConfigureAwait(false);
        if (entry is null || entry.SecretBytes.Length == 0)
        {
            return null;
        }

        string? passphrase = await TryResolvePassphraseAsync(meta.Id, ct).ConfigureAwait(false);
        try
        {
            ParsedSshPrivateKey parsed = SshKeyService.ParsePrivateKey(entry.SecretBytes, passphrase);
            SshPublicKeyInfo info = SshPublicKeyCodec.BuildPublicKeyInfo(parsed.PublicKey, parsed.Comment ?? meta.Name);
            string comment = !string.IsNullOrWhiteSpace(parsed.Comment) ? parsed.Comment : meta.Name;
            return new SshAgentIdentity(info.Algorithm, info.PublicKeyBlob, info.Sha256Fingerprint, comment, Kind);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or NotSupportedException)
        {
            Debug.WriteLine($"Skipping Vault private key '{meta.Id}' in built-in SSH agent: {ex.Message}");
            return null;
        }
    }

    private async Task<byte[]?> TrySignWithSecretAsync(
        SecretMetadata meta,
        SshAgentSignRequest request,
        CancellationToken ct)
    {
        using SecretEntry? entry = await _vaultService.GetSecretAsync(meta.Id, ct).ConfigureAwait(false);
        if (entry is null || entry.SecretBytes.Length == 0)
        {
            return null;
        }

        string? passphrase = await TryResolvePassphraseAsync(meta.Id, ct).ConfigureAwait(false);
        try
        {
            ParsedSshPrivateKey parsed = SshKeyService.ParsePrivateKey(entry.SecretBytes, passphrase);
            byte[] pubBlob = SshPublicKeyCodec.EncodePublicKeyBlob(parsed.PublicKey);
            if (!pubBlob.AsSpan().SequenceEqual(request.PublicKeyBlob.Span))
            {
                return null;
            }

            return SshKeySigner.SignToSshWireBlob(parsed.PrivateKey, request.DataToSign.Span, request.Flags);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or NotSupportedException)
        {
            Debug.WriteLine($"Vault private key '{meta.Id}' could not sign: {ex.Message}");
            return null;
        }
    }

    private async Task<string?> TryResolvePassphraseAsync(string keyId, CancellationToken ct)
    {
        if (_sessionPassphrases.TryGetValue(keyId, out byte[]? cached))
        {
            return Encoding.UTF8.GetString(cached);
        }

        using SecretEntry? passEntry = await _vaultService.GetSecretAsync(keyId + PassphraseSuffix, ct).ConfigureAwait(false);
        if (passEntry is { Kind: SecretKind.Passphrase, SecretBytes.Length: > 0 })
        {
            return Encoding.UTF8.GetString(passEntry.SecretBytes);
        }

        return null;
    }

    private void OnVaultLockStateChanged(bool isUnlocked)
    {
        if (!isUnlocked)
        {
            ClearSessionPassphrases();
        }
    }

    private void ClearSessionPassphrases()
    {
        foreach (string key in _sessionPassphrases.Keys.ToArray())
        {
            if (_sessionPassphrases.TryRemove(key, out byte[]? bytes))
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
    }

    private void EnsureVaultUnlocked()
    {
        if (!_vaultService.IsUnlocked)
        {
            throw new InvalidOperationException("Built-in Vault SSH Agent is locked. Unlock the Vault first.");
        }
    }
}
