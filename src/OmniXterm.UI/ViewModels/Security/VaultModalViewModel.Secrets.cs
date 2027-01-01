using System.Security.Cryptography;
using System.Text;
using Avalonia.Threading;
using OmniXterm.Contracts.Security;

namespace OmniXterm.UI.ViewModels.Security;

public sealed partial class VaultModalViewModel
{
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _vaultService.LockStateChanged -= OnVaultLockStateChanged;
        ClearSensitiveInputs();
        Secrets.Clear();
        SelectedSecret = null;
    }

    public void ClearSensitiveInputs()
    {
        MasterPassword = string.Empty;
        ConfirmMasterPassword = string.Empty;
        CurrentPasswordForRotate = string.Empty;
        NewPasswordForRotate = string.Empty;
        ConfirmNewPasswordForRotate = string.Empty;
        SecretValue = string.Empty;
        KeePassMasterPassword = string.Empty;
    }

    private void OnVaultLockStateChanged(bool unlocked)
    {
        if (_disposed)
        {
            return;
        }

        void Apply()
        {
            if (_disposed)
            {
                return;
            }

            if (!unlocked)
            {
                ApplyLockedUiState();
            }
            else
            {
                SyncVaultFlags();
            }
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            Apply();
        }
        else
        {
            Dispatcher.UIThread.Post(Apply);
        }
    }

    private void ApplyLockedUiState()
    {
        ClearSensitiveInputs();
        Secrets.Clear();
        SelectedSecret = null;
        SyncVaultFlags();
        StatusMessage = "Vault locked and keys zeroed in memory.";
    }

    public async Task<bool> SaveSecretAsync(CancellationToken ct = default)
    {
        ClearMessages();
        string trimmedId = string.IsNullOrWhiteSpace(SecretId) ? Guid.NewGuid().ToString("N")[..12] : SecretId.Trim();
        string trimmedName = string.IsNullOrWhiteSpace(SecretName) ? trimmedId : SecretName.Trim();
        if (string.IsNullOrEmpty(SecretValue))
        {
            ErrorMessage = "Secret value is required.";
            return false;
        }

        byte[] secretBytes = Encoding.UTF8.GetBytes(SecretValue);
        SecretValue = string.Empty;
        IsBusy = true;
        try
        {
            await _vaultService.SetSecretAsync(
                trimmedId,
                trimmedName,
                SecretKind,
                string.IsNullOrWhiteSpace(SecretUsername) ? null : SecretUsername.Trim(),
                secretBytes,
                ct).ConfigureAwait(true);

            SecretId = string.Empty;
            SecretName = string.Empty;
            SecretUsername = string.Empty;
            await RefreshSecretsAsync(ct).ConfigureAwait(true);
            StatusMessage = $"Saved secret '{CredentialSchemes.Vault}:{trimmedId}'.";
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to save secret: {ex.Message}";
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secretBytes);
            IsBusy = false;
        }
    }

    public async Task<bool> DeleteSelectedSecretAsync(CancellationToken ct = default)
    {
        if (SelectedSecret is null)
        {
            return false;
        }

        ClearMessages();
        string id = SelectedSecret.Id;
        IsBusy = true;
        try
        {
            await _vaultService.DeleteSecretAsync(id, ct).ConfigureAwait(true);
            SelectedSecret = null;
            await RefreshSecretsAsync(ct).ConfigureAwait(true);
            StatusMessage = $"Deleted secret '{id}'.";
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to delete secret: {ex.Message}";
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> ImportKeePassAsync(CancellationToken ct = default)
    {
        ClearMessages();
        if (string.IsNullOrWhiteSpace(KeePassDatabasePath))
        {
            ErrorMessage = "Select a KeePassXC (.kdbx) v4 database file.";
            return false;
        }

        char[] passwordChars = KeePassMasterPassword.ToCharArray();
        KeePassMasterPassword = string.Empty;
        IsBusy = true;
        try
        {
            KeePassImportSummary summary = await VaultKeePassImportService.ImportIntoVaultAsync(
                _vaultService,
                KeePassDatabasePath.Trim(),
                passwordChars,
                string.IsNullOrWhiteSpace(KeePassKeyFilePath) ? null : KeePassKeyFilePath.Trim(),
                ct).ConfigureAwait(true);
            await RefreshSecretsAsync(ct).ConfigureAwait(true);
            StatusMessage = $"Imported {summary.ImportedCount} KeePass entry(ies) into vault ({summary.SkippedCount} skipped).";
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"KeePass import failed: {ex.Message}";
            return false;
        }
        finally
        {
            Array.Clear(passwordChars);
            IsBusy = false;
        }
    }

    public async Task RefreshSecretsAsync(CancellationToken ct = default)
    {
        Secrets.Clear();
        if (!_vaultService.IsUnlocked)
        {
            return;
        }

        IReadOnlyList<SecretMetadata> items = await _vaultService.ListSecretsAsync(ct).ConfigureAwait(true);
        foreach (SecretMetadata meta in items)
        {
            Secrets.Add(VaultSecretItemViewModel.FromMetadata(meta));
        }
    }
}
