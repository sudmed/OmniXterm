using System.Security.Cryptography;
using OmniXterm.Contracts.Security;
using OmniXterm.Core.Security;

namespace OmniXterm.UI.ViewModels.Security;

public sealed record KeePassImportSummary(int ImportedCount, int SkippedCount);

public static class VaultKeePassImportService
{
    public static async Task<KeePassImportSummary> ImportIntoVaultAsync(
        IVaultService vaultService,
        string databasePath,
        ReadOnlyMemory<char> masterPassword,
        string? keyFilePath = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(vaultService);
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        if (!vaultService.IsUnlocked)
        {
            throw new InvalidOperationException("Vault must be unlocked before importing KeePass entries.");
        }

        var options = new KeePassProviderOptions(
            DatabasePath: Path.GetFullPath(databasePath),
            KeyFilePath: string.IsNullOrWhiteSpace(keyFilePath) ? null : Path.GetFullPath(keyFilePath));

        using var provider = new KeePassKdbx4SecretProvider(options);
        bool unlocked = await provider.UnlockAsync(masterPassword, options.KeyFilePath, ct).ConfigureAwait(false);
        if (!unlocked)
        {
            throw new CryptographicException("Invalid KeePass database master password or keyfile.");
        }

        KeePassImportSummary summary = await CopyEntriesAsync(vaultService, provider, ct).ConfigureAwait(false);
        provider.Lock();
        return summary;
    }

    private static async Task<KeePassImportSummary> CopyEntriesAsync(
        IVaultService vaultService,
        KeePassKdbx4SecretProvider provider,
        CancellationToken ct)
    {
        IReadOnlyList<SecretMetadata> entries = await provider.ListEntriesAsync(ct).ConfigureAwait(false);
        int imported = 0;
        int skipped = 0;

        foreach (SecretMetadata meta in entries)
        {
            ct.ThrowIfCancellationRequested();
            using SecretEntry? entry = await provider.GetSecretAsync(meta.Id, ct).ConfigureAwait(false);
            if (entry is null || entry.SecretBytes.Length == 0)
            {
                skipped++;
                continue;
            }

            string targetId = $"kdbx-{meta.Id}";
            string displayName = string.IsNullOrWhiteSpace(meta.Name) ? targetId : meta.Name;
            await vaultService.SetSecretAsync(
                targetId,
                displayName,
                SecretKind.Password,
                entry.Username,
                entry.SecretBytes,
                ct).ConfigureAwait(false);
            imported++;
        }

        return new KeePassImportSummary(imported, skipped);
    }
}
