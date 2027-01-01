using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using OmniXterm.Contracts.Security;
using OmniXterm.UI.Icons;

namespace OmniXterm.UI.ViewModels.Security;

public sealed partial class VaultModalViewModel : ObservableObject, IDisposable
{
    private static readonly ISolidColorBrush UnconfiguredStatusBrush = new SolidColorBrush(Color.Parse("#8B949E"));
    private static readonly ISolidColorBrush LockedStatusBrush = new SolidColorBrush(Color.Parse("#D29922"));
    private static readonly ISolidColorBrush UnlockedStatusBrush = new SolidColorBrush(Color.Parse("#3FB950"));

    private readonly IVaultService _vaultService;
    private readonly IDataProtector? _dataProtector;
    private bool _disposed;

    [ObservableProperty]
    private bool _vaultExists;

    [ObservableProperty]
    private bool _isUnlocked;

    [ObservableProperty]
    private bool _isQuickUnlockEnabled;

    [ObservableProperty]
    private bool _requireWindowsHello;

    [ObservableProperty]
    private string _masterPassword = string.Empty;

    [ObservableProperty]
    private string _confirmMasterPassword = string.Empty;

    [ObservableProperty]
    private string _currentPasswordForRotate = string.Empty;

    [ObservableProperty]
    private string _newPasswordForRotate = string.Empty;

    [ObservableProperty]
    private string _confirmNewPasswordForRotate = string.Empty;

    [ObservableProperty]
    private string _secretId = string.Empty;

    [ObservableProperty]
    private string _secretName = string.Empty;

    [ObservableProperty]
    private SecretKind _secretKind = SecretKind.Password;

    [ObservableProperty]
    private string _secretUsername = string.Empty;

    [ObservableProperty]
    private string _secretValue = string.Empty;

    [ObservableProperty]
    private VaultSecretItemViewModel? _selectedSecret;

    [ObservableProperty]
    private VaultSecretItemViewModel? _selectedSessionPassword;

    [ObservableProperty]
    private string _keePassDatabasePath = string.Empty;

    [ObservableProperty]
    private string _keePassKeyFilePath = string.Empty;

    [ObservableProperty]
    private string _keePassMasterPassword = string.Empty;

    [ObservableProperty]
    private bool _isKeePassPasswordRevealed;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    public VaultModalViewModel(IVaultService vaultService, IDataProtector? dataProtector = null)
    {
        ArgumentNullException.ThrowIfNull(vaultService);
        _vaultService = vaultService;
        _dataProtector = dataProtector;
        _vaultService.LockStateChanged += OnVaultLockStateChanged;
        SyncVaultFlags();
    }

    public ObservableCollection<VaultSecretItemViewModel> Secrets { get; } = [];

    public ObservableCollection<VaultSecretItemViewModel> SessionPasswords { get; } = [];

    public IReadOnlyList<SecretKind> AvailableSecretKinds { get; } = Enum.GetValues<SecretKind>();

    public bool IsCreateMode => !VaultExists;

    public bool IsLockedMode => VaultExists && !IsUnlocked;

    public string VaultStateText => !VaultExists ? "Not created" : IsUnlocked ? "Unlocked" : "Locked";

    public string VaultStatusTitle => !VaultExists
        ? "Master password not configured"
        : IsUnlocked
            ? "Vault unlocked"
            : "Vault locked";

    public StreamGeometry VaultStatusIconGeometry => !VaultExists
        ? VectorIcons.ShieldOutline
        : IsUnlocked
            ? VectorIcons.ShieldCheck
            : VectorIcons.VaultLock;

    public ISolidColorBrush VaultStatusBrush => !VaultExists
        ? UnconfiguredStatusBrush
        : IsUnlocked
            ? UnlockedStatusBrush
            : LockedStatusBrush;

    public bool HasSelectedSecret => SelectedSecret is not null;

    public bool HasSelectedSessionPassword => SelectedSessionPassword is not null;

    public bool HasSecrets => Secrets.Count > 0;

    public bool HasNoSecrets => Secrets.Count == 0;

    public bool HasSessionPasswords => SessionPasswords.Count > 0;

    public bool HasNoSessionPasswords => SessionPasswords.Count == 0;

    public string SessionPasswordsEmptyHint => !VaultExists
        ? "Master password is not configured.\nClick 'Set Master Password...' above or 'New...' to configure the vault."
        : !IsUnlocked
            ? "Vault is locked.\nEnter your master password above to view saved session passwords."
            : "No saved session passwords.\nClick 'New...' to save a session password.";

    public string CredentialsEmptyHint => !VaultExists
        ? "Master password is not configured.\nClick 'Set Master Password...' above or 'New...' to configure the vault."
        : !IsUnlocked
            ? "Vault is locked.\nEnter your master password above to view saved credentials."
            : "No saved credentials.\nClick 'New...' to add a credential or 'Import .kdbx...' to import from KeePass.";

    public char KeePassPasswordMaskChar => IsKeePassPasswordRevealed ? '\0' : '●';

    public StreamGeometry KeePassRevealIconGeometry => IsKeePassPasswordRevealed ? VectorIcons.EyeClosed : VectorIcons.EyeOpen;

    public void ToggleKeePassPasswordReveal() => IsKeePassPasswordRevealed = !IsKeePassPasswordRevealed;

    public bool IsQuickUnlockSupported => _dataProtector?.IsSupported ?? false;

    public bool CanToggleQuickUnlock => IsUnlocked && IsQuickUnlockSupported && !IsBusy;

    public bool CanTryQuickUnlock => IsLockedMode && IsQuickUnlockEnabled && IsQuickUnlockSupported;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        SyncVaultFlags();
        if (IsUnlocked)
        {
            await RefreshSecretsAsync(ct).ConfigureAwait(true);
        }
    }

    public async Task<bool> CreateVaultAsync(CancellationToken ct = default)
    {
        ClearMessages();
        if (string.IsNullOrEmpty(MasterPassword))
        {
            ErrorMessage = "Master password is required.";
            return false;
        }

        if (!string.Equals(MasterPassword, ConfirmMasterPassword, StringComparison.Ordinal))
        {
            ErrorMessage = "Master password confirmation does not match.";
            return false;
        }

        char[] passwordChars = MasterPassword.ToCharArray();
        MasterPassword = string.Empty;
        ConfirmMasterPassword = string.Empty;
        IsBusy = true;
        try
        {
            await _vaultService.CreateAsync(passwordChars, ct).ConfigureAwait(true);
            SyncVaultFlags();
            await RefreshSecretsAsync(ct).ConfigureAwait(true);
            StatusMessage = "Encrypted vault created and unlocked.";
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to create vault: {ex.Message}";
            return false;
        }
        finally
        {
            Array.Clear(passwordChars);
            IsBusy = false;
        }
    }

    public async Task<bool> UnlockVaultAsync(CancellationToken ct = default)
    {
        ClearMessages();
        if (string.IsNullOrEmpty(MasterPassword))
        {
            ErrorMessage = "Enter your master password to unlock the vault.";
            return false;
        }

        char[] passwordChars = MasterPassword.ToCharArray();
        MasterPassword = string.Empty;
        IsBusy = true;
        try
        {
            bool unlocked = await _vaultService.UnlockAsync(passwordChars, ct).ConfigureAwait(true);
            SyncVaultFlags();
            if (!unlocked)
            {
                ErrorMessage = "Invalid master password.";
                return false;
            }

            await RefreshSecretsAsync(ct).ConfigureAwait(true);
            StatusMessage = "Vault unlocked.";
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to unlock vault: {ex.Message}";
            return false;
        }
        finally
        {
            Array.Clear(passwordChars);
            IsBusy = false;
        }
    }

    public async Task<bool> TryQuickUnlockAsync(CancellationToken ct = default)
    {
        ClearMessages();
        IsBusy = true;
        try
        {
            bool unlocked = await _vaultService.TryQuickUnlockAsync(ct).ConfigureAwait(true);
            SyncVaultFlags();
            if (!unlocked)
            {
                ErrorMessage = "Quick unlock was not verified or is unavailable.";
                return false;
            }

            await RefreshSecretsAsync(ct).ConfigureAwait(true);
            StatusMessage = "Vault unlocked via Windows quick unlock.";
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Quick unlock failed: {ex.Message}";
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void LockVault()
    {
        ClearMessages();
        ClearSensitiveInputs();
        _vaultService.Lock();
        ApplyLockedUiState();
    }

    public async Task<bool> SetQuickUnlockAsync(bool enable, CancellationToken ct = default)
    {
        ClearMessages();
        IsBusy = true;
        try
        {
            if (enable)
            {
                await _vaultService.EnableQuickUnlockAsync(RequireWindowsHello, ct).ConfigureAwait(true);
                StatusMessage = "Windows DPAPI quick unlock enabled.";
            }
            else
            {
                await _vaultService.DisableQuickUnlockAsync(ct).ConfigureAwait(true);
                StatusMessage = "Quick unlock disabled.";
            }

            SyncVaultFlags();
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to update quick unlock: {ex.Message}";
            SyncVaultFlags();
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> RotateMasterPasswordAsync(CancellationToken ct = default)
    {
        ClearMessages();
        if (string.IsNullOrEmpty(CurrentPasswordForRotate) || string.IsNullOrEmpty(NewPasswordForRotate))
        {
            ErrorMessage = "Current and new master passwords are required.";
            return false;
        }

        if (!string.Equals(NewPasswordForRotate, ConfirmNewPasswordForRotate, StringComparison.Ordinal))
        {
            ErrorMessage = "New master password confirmation does not match.";
            return false;
        }

        char[] currentChars = CurrentPasswordForRotate.ToCharArray();
        char[] newChars = NewPasswordForRotate.ToCharArray();
        CurrentPasswordForRotate = string.Empty;
        NewPasswordForRotate = string.Empty;
        ConfirmNewPasswordForRotate = string.Empty;
        IsBusy = true;
        try
        {
            await _vaultService.RotateMasterPasswordAsync(currentChars, newChars, ct).ConfigureAwait(true);
            SyncVaultFlags();
            await RefreshSecretsAsync(ct).ConfigureAwait(true);
            StatusMessage = "Master password rotated and prior vault backups purged.";
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Master password rotation failed: {ex.Message}";
            return false;
        }
        finally
        {
            Array.Clear(currentChars);
            Array.Clear(newChars);
            IsBusy = false;
        }
    }

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));

    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));

    partial void OnSelectedSecretChanged(VaultSecretItemViewModel? value) => OnPropertyChanged(nameof(HasSelectedSecret));

    partial void OnSelectedSessionPasswordChanged(VaultSecretItemViewModel? value) => OnPropertyChanged(nameof(HasSelectedSessionPassword));

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanToggleQuickUnlock));

    partial void OnIsKeePassPasswordRevealedChanged(bool value)
    {
        OnPropertyChanged(nameof(KeePassPasswordMaskChar));
        OnPropertyChanged(nameof(KeePassRevealIconGeometry));
    }

    private void ClearMessages()
    {
        ErrorMessage = string.Empty;
        StatusMessage = string.Empty;
    }

    private void SyncVaultFlags()
    {
        VaultExists = _vaultService.Exists;
        IsUnlocked = _vaultService.IsUnlocked;
        IsQuickUnlockEnabled = _vaultService.IsQuickUnlockEnabled;
        OnPropertyChanged(nameof(IsCreateMode));
        OnPropertyChanged(nameof(IsLockedMode));
        OnPropertyChanged(nameof(VaultStateText));
        OnPropertyChanged(nameof(VaultStatusTitle));
        OnPropertyChanged(nameof(VaultStatusIconGeometry));
        OnPropertyChanged(nameof(VaultStatusBrush));
        OnPropertyChanged(nameof(CanToggleQuickUnlock));
        OnPropertyChanged(nameof(CanTryQuickUnlock));
        OnPropertyChanged(nameof(SessionPasswordsEmptyHint));
        OnPropertyChanged(nameof(CredentialsEmptyHint));
    }
}
