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
        SessionPasswords.Clear();
        SelectedSecret = null;
        SelectedSessionPassword = null;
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
        SessionPasswords.Clear();
        SelectedSecret = null;
        SelectedSessionPassword = null;
        SyncVaultFlags();
        NotifyCollectionStateChanged();
        StatusMessage = "Vault locked and keys zeroed in memory.";
    }

    public async Task<bool> SaveCredentialAsync(
        string? existingId,
        string name,
        SecretKind kind,
        string? username,
        string secretValue,
        CancellationToken ct = default)
    {
        ClearMessages();
        string trimmedName = name?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmedName))
        {
            ErrorMessage = "Credential name is required.";
            return false;
        }

        if (string.IsNullOrEmpty(secretValue))
        {
            ErrorMessage = "Password or passphrase is required.";
            return false;
        }

        string resolvedId = string.IsNullOrWhiteSpace(existingId)
            ? $"cred-{Guid.NewGuid():N}"[..15]
            : existingId.Trim();

        byte[] secretBytes = Encoding.UTF8.GetBytes(secretValue);
        IsBusy = true;
        try
        {
            await _vaultService.SetSecretAsync(
                resolvedId,
                trimmedName,
                kind,
                string.IsNullOrWhiteSpace(username) ? null : username.Trim(),
                secretBytes,
                ct).ConfigureAwait(true);

            await RefreshSecretsAsync(ct).ConfigureAwait(true);
            SelectedSecret = Secrets.FirstOrDefault(s => string.Equals(s.Id, resolvedId, StringComparison.Ordinal));
            SelectedSessionPassword = SessionPasswords.FirstOrDefault(s => string.Equals(s.Id, resolvedId, StringComparison.Ordinal));
            StatusMessage = $"Saved credential '{trimmedName}'.";
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to save credential: {ex.Message}";
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secretBytes);
            IsBusy = false;
        }
    }

    public async Task<bool> DeleteSelectedSessionPasswordAsync(CancellationToken ct = default)
    {
        if (SelectedSessionPassword is null)
        {
            return false;
        }

        ClearMessages();
        string id = SelectedSessionPassword.Id;
        string name = SelectedSessionPassword.Name;
        IsBusy = true;
        try
        {
            await _vaultService.DeleteSecretAsync(id, ct).ConfigureAwait(true);
            SelectedSessionPassword = null;
            await RefreshSecretsAsync(ct).ConfigureAwait(true);
            StatusMessage = $"Deleted session password '{name}'.";
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to delete session password: {ex.Message}";
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> ClearAllSessionPasswordsAsync(CancellationToken ct = default)
    {
        if (SessionPasswords.Count == 0)
        {
            return false;
        }

        ClearMessages();
        string[] ids = SessionPasswords.Select(static s => s.Id).ToArray();
        IsBusy = true;
        try
        {
            foreach (string id in ids)
            {
                await _vaultService.DeleteSecretAsync(id, ct).ConfigureAwait(true);
            }

            SelectedSessionPassword = null;
            await RefreshSecretsAsync(ct).ConfigureAwait(true);
            StatusMessage = $"Cleared {ids.Length} session password(s).";
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to clear session passwords: {ex.Message}";
            return false;
        }
        finally
        {
            IsBusy = false;
        }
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
            ErrorMessage = "Select a KeePass (.kdbx) v4 database file.";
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
        SessionPasswords.Clear();
        if (!_vaultService.IsUnlocked)
        {
            NotifyCollectionStateChanged();
            return;
        }

        IReadOnlyList<SecretMetadata> items = await _vaultService.ListSecretsAsync(ct).ConfigureAwait(true);
        foreach (SecretMetadata meta in items)
        {
            VaultSecretItemViewModel vmItem = VaultSecretItemViewModel.FromMetadata(meta);
            Secrets.Add(vmItem);
            if (meta.Kind == SecretKind.Password)
            {
                SessionPasswords.Add(vmItem);
            }
        }

        NotifyCollectionStateChanged();
    }

    private void NotifyCollectionStateChanged()
    {
        OnPropertyChanged(nameof(HasSecrets));
        OnPropertyChanged(nameof(HasNoSecrets));
        OnPropertyChanged(nameof(HasSessionPasswords));
        OnPropertyChanged(nameof(HasNoSessionPasswords));
    }
}
