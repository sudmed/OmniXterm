using System.Security.Cryptography;
using OmniXterm.Contracts.Security;

namespace OmniXterm.Core.Security;

internal static class VaultWorkflows
{
    public static async Task<bool> CreateLockedAsync(
        VaultOptions options,
        VaultState state,
        ReadOnlyMemory<char> masterPassword,
        CancellationToken ct)
    {
        if (File.Exists(options.VaultFilePath))
        {
            throw new InvalidOperationException("Vault file already exists.");
        }

        var passwordBytes = VaultCryptoOperations.EncodePassword(masterPassword.Span);
        byte[]? derivedKey = null;
        byte[]? salt = null;
        try
        {
            salt = RandomNumberGenerator.GetBytes(VaultEnvelope.SaltSize);
            derivedKey = await VaultCryptoOperations.DeriveKeyAsync(
                passwordBytes, salt, options.Argon2MemoryKiB, options.Argon2Iterations, options.Argon2Parallelism, ct)
                .ConfigureAwait(false);

            await VaultCryptoOperations.SaveVaultAsync(
                salt, derivedKey, options, Array.Empty<StoredVaultEntry>(), rotateBackups: false, ct)
                .ConfigureAwait(false);

            state.ApplyUnlocked(derivedKey, salt, new Dictionary<string, StoredVaultEntry>(StringComparer.Ordinal));
            derivedKey = null;
            salt = null;
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
            ZeroIfAllocated(derivedKey);
            ZeroIfAllocated(salt);
        }
    }

    public static async Task<(bool Unlocked, bool StateChanged)> UnlockLockedAsync(
        VaultOptions options,
        VaultState state,
        ReadOnlyMemory<char> masterPassword,
        CancellationToken ct)
    {
        var passwordBytes = VaultCryptoOperations.EncodePassword(masterPassword.Span);
        byte[]? derivedKey = null;
        Dictionary<string, StoredVaultEntry>? loaded = null;
        var ownershipTransferred = false;
        try
        {
            var envelope = await File.ReadAllBytesAsync(options.VaultFilePath, ct).ConfigureAwait(false);
            var header = VaultEnvelope.ParseAndVerifyIntegrity(envelope);
            derivedKey = await VaultCryptoOperations.DeriveKeyAsync(
                passwordBytes, header.Salt, header.MemoryKiB, header.Iterations, header.Parallelism, ct)
                .ConfigureAwait(false);

            loaded = VaultCryptoOperations.TryDecryptAndDeserialize(envelope, derivedKey);
            if (loaded is null)
            {
                return (false, state.Clear());
            }

            state.ApplyUnlocked(derivedKey, header.Salt, loaded);
            derivedKey = null;
            ownershipTransferred = true;
            return (true, true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
            ZeroIfAllocated(derivedKey);
            if (!ownershipTransferred)
            {
                ZeroLoadedEntries(loaded);
            }
        }
    }

    public static async Task<bool> TryQuickUnlockLockedAsync(
        VaultOptions options,
        VaultState state,
        VaultQuickUnlockStore quickUnlockStore,
        IPlatformUnlockProvider? platformUnlockProvider,
        CancellationToken ct)
    {
        if (!quickUnlockStore.TryReadBlob(out var requireVerification, out var quickHeader, out var wrappedKey))
        {
            return false;
        }

        if (requireVerification && !await VerifyPlatformUserAsync(platformUnlockProvider, ct).ConfigureAwait(false))
        {
            return false;
        }

        byte[]? unwrappedKey = null;
        Dictionary<string, StoredVaultEntry>? loaded = null;
        var ownershipTransferred = false;
        try
        {
            var envelope = await File.ReadAllBytesAsync(options.VaultFilePath, ct).ConfigureAwait(false);
            var header = VaultEnvelope.ParseAndVerifyIntegrity(envelope);
            if (!quickUnlockStore.TryUnprotectKey(quickHeader, wrappedKey, header.Salt, out unwrappedKey))
            {
                return false;
            }

            loaded = VaultCryptoOperations.TryDecryptAndDeserialize(envelope, unwrappedKey);
            if (loaded is null)
            {
                return false;
            }

            state.ApplyUnlocked(unwrappedKey, header.Salt, loaded);
            unwrappedKey = null;
            ownershipTransferred = true;
            return true;
        }
        finally
        {
            ZeroIfAllocated(unwrappedKey);
            if (!ownershipTransferred)
            {
                ZeroLoadedEntries(loaded);
            }
        }
    }

    public static async Task<bool> RotateMasterPasswordLockedAsync(
        VaultOptions options,
        VaultState state,
        VaultQuickUnlockStore quickUnlockStore,
        IDataProtector? dataProtector,
        ReadOnlyMemory<char> currentPassword,
        ReadOnlyMemory<char> newPassword,
        CancellationToken ct)
    {
        var currentBytes = VaultCryptoOperations.EncodePassword(currentPassword.Span);
        var newBytes = VaultCryptoOperations.EncodePassword(newPassword.Span);
        byte[]? newKey = null;
        Dictionary<string, StoredVaultEntry>? loaded = null;
        var ownershipTransferred = false;
        try
        {
            loaded = await DecryptExistingEntriesAsync(options, currentBytes, ct).ConfigureAwait(false);
            var newSalt = RandomNumberGenerator.GetBytes(VaultEnvelope.SaltSize);
            newKey = await VaultCryptoOperations.DeriveKeyAsync(
                newBytes, newSalt, options.Argon2MemoryKiB, options.Argon2Iterations, options.Argon2Parallelism, ct)
                .ConfigureAwait(false);

            await CommitRotatedVaultAsync(options, quickUnlockStore, dataProtector, newSalt, newKey, loaded.Values, ct)
                .ConfigureAwait(false);

            var wasLocked = !state.IsUnlocked;
            state.ApplyUnlocked(newKey, newSalt, loaded);
            newKey = null;
            ownershipTransferred = true;
            return wasLocked;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(currentBytes);
            CryptographicOperations.ZeroMemory(newBytes);
            ZeroIfAllocated(newKey);
            if (!ownershipTransferred)
            {
                ZeroLoadedEntries(loaded);
            }
        }
    }

    private static async Task<Dictionary<string, StoredVaultEntry>> DecryptExistingEntriesAsync(
        VaultOptions options,
        byte[] currentPasswordBytes,
        CancellationToken ct)
    {
        byte[]? oldKey = null;
        try
        {
            var envelope = await File.ReadAllBytesAsync(options.VaultFilePath, ct).ConfigureAwait(false);
            var header = VaultEnvelope.ParseAndVerifyIntegrity(envelope);
            oldKey = await VaultCryptoOperations.DeriveKeyAsync(
                currentPasswordBytes, header.Salt, header.MemoryKiB, header.Iterations, header.Parallelism, ct)
                .ConfigureAwait(false);

            return VaultCryptoOperations.TryDecryptAndDeserialize(envelope, oldKey)
                ?? throw new CryptographicException("Current master password is incorrect.");
        }
        finally
        {
            ZeroIfAllocated(oldKey);
        }
    }

    private static async Task CommitRotatedVaultAsync(
        VaultOptions options,
        VaultQuickUnlockStore quickUnlockStore,
        IDataProtector? dataProtector,
        byte[] newSalt,
        byte[] newKey,
        IEnumerable<StoredVaultEntry> entries,
        CancellationToken ct)
    {
        await VaultCryptoOperations.SaveVaultAsync(
            newSalt, newKey, options, entries, rotateBackups: false, ct).ConfigureAwait(false);
        VaultFileBackupStorage.PurgeAllBackups(options.VaultFilePath);

        if (quickUnlockStore.Exists && dataProtector is { IsSupported: true })
        {
            var requireVerification = quickUnlockStore.TryReadBlob(out var req, out _, out _) && req;
            await quickUnlockStore.SaveAsync(newKey, newSalt, requireVerification, ct).ConfigureAwait(false);
        }
    }

    private static async Task<bool> VerifyPlatformUserAsync(
        IPlatformUnlockProvider? platformUnlockProvider,
        CancellationToken ct)
    {
        if (platformUnlockProvider is null || !await platformUnlockProvider.IsAvailableAsync(ct).ConfigureAwait(false))
        {
            return false;
        }

        var result = await platformUnlockProvider
            .RequestVerificationAsync("Unlock OmniXterm Vault", ct)
            .ConfigureAwait(false);
        return result == PlatformUnlockResult.Verified;
    }

    private static void ZeroLoadedEntries(Dictionary<string, StoredVaultEntry>? loaded)
    {
        if (loaded is null)
        {
            return;
        }

        foreach (var entry in loaded.Values)
        {
            CryptographicOperations.ZeroMemory(entry.SecretBytes);
        }

        loaded.Clear();
    }

    private static void ZeroIfAllocated(byte[]? buffer)
    {
        if (buffer is not null)
        {
            CryptographicOperations.ZeroMemory(buffer);
        }
    }
}
