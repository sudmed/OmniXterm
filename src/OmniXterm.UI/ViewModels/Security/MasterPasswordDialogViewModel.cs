using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using OmniXterm.UI.Icons;

namespace OmniXterm.UI.ViewModels.Security;

public sealed partial class MasterPasswordDialogViewModel : ObservableObject
{
    private readonly VaultModalViewModel _vaultViewModel;

    [ObservableProperty]
    private string _currentPassword = string.Empty;

    [ObservableProperty]
    private string _newPassword = string.Empty;

    [ObservableProperty]
    private string _confirmPassword = string.Empty;

    [ObservableProperty]
    private bool _isPasswordRevealed;

    [ObservableProperty]
    private string _validationError = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    public MasterPasswordDialogViewModel(VaultModalViewModel vaultViewModel, bool isChangeMode)
    {
        ArgumentNullException.ThrowIfNull(vaultViewModel);
        _vaultViewModel = vaultViewModel;
        IsChangeMode = isChangeMode;
    }

    public bool IsChangeMode { get; }

    public string DialogTitle => IsChangeMode ? "Change Master Password" : "Set Master Password";

    public string DescriptionText => IsChangeMode
        ? "Re-encrypt vault.oxv with a new master password and purge prior .bak* backups."
        : "Encrypt saved credentials with Argon2id + AES-256-GCM. Keys are wiped from memory when locked.";

    public string NewPasswordLabel => IsChangeMode ? "New master password *" : "Master password *";

    public string ConfirmPasswordLabel => IsChangeMode ? "Confirm new master password *" : "Confirm master password *";

    public string SubmitButtonText => IsChangeMode ? "Change Password" : "Set Password";

    public char PasswordMaskChar => IsPasswordRevealed ? '\0' : '●';

    public StreamGeometry RevealIconGeometry => IsPasswordRevealed ? VectorIcons.EyeClosed : VectorIcons.EyeOpen;

    public string RevealTooltip => IsPasswordRevealed ? "Hide password" : "Reveal password";

    public bool HasValidationError => !string.IsNullOrWhiteSpace(ValidationError);

    public void ToggleRevealPassword() => IsPasswordRevealed = !IsPasswordRevealed;

    public async Task<bool> SubmitAsync(CancellationToken ct = default)
    {
        ValidationError = string.Empty;

        if (IsChangeMode && string.IsNullOrEmpty(CurrentPassword))
        {
            ValidationError = "Current master password is required.";
            return false;
        }

        if (string.IsNullOrEmpty(NewPassword))
        {
            ValidationError = IsChangeMode
                ? "New master password is required."
                : "Master password is required.";
            return false;
        }

        if (!string.Equals(NewPassword, ConfirmPassword, StringComparison.Ordinal))
        {
            ValidationError = "Master password confirmation does not match.";
            return false;
        }

        IsBusy = true;
        try
        {
            bool succeeded;
            if (IsChangeMode)
            {
                _vaultViewModel.CurrentPasswordForRotate = CurrentPassword;
                _vaultViewModel.NewPasswordForRotate = NewPassword;
                _vaultViewModel.ConfirmNewPasswordForRotate = ConfirmPassword;
                ClearSensitiveInputs();
                succeeded = await _vaultViewModel.RotateMasterPasswordAsync(ct).ConfigureAwait(true);
            }
            else
            {
                _vaultViewModel.MasterPassword = NewPassword;
                _vaultViewModel.ConfirmMasterPassword = ConfirmPassword;
                ClearSensitiveInputs();
                succeeded = await _vaultViewModel.CreateVaultAsync(ct).ConfigureAwait(true);
            }

            if (!succeeded)
            {
                ValidationError = string.IsNullOrWhiteSpace(_vaultViewModel.ErrorMessage)
                    ? "Master password operation failed."
                    : _vaultViewModel.ErrorMessage;
            }

            return succeeded;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void ClearSensitiveInputs()
    {
        CurrentPassword = string.Empty;
        NewPassword = string.Empty;
        ConfirmPassword = string.Empty;
    }

    partial void OnIsPasswordRevealedChanged(bool value)
    {
        OnPropertyChanged(nameof(PasswordMaskChar));
        OnPropertyChanged(nameof(RevealIconGeometry));
        OnPropertyChanged(nameof(RevealTooltip));
    }

    partial void OnValidationErrorChanged(string value) => OnPropertyChanged(nameof(HasValidationError));
}
