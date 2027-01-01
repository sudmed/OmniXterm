using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using OmniXterm.Contracts.Security;
using OmniXterm.UI.Icons;

namespace OmniXterm.UI.ViewModels.Security;

public sealed record CredentialEditorResult(
    string? ExistingId,
    string Name,
    SecretKind Kind,
    string? Username,
    string SecretValue);

public sealed partial class CredentialEditorViewModel : ObservableObject
{
    private readonly string? _existingId;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private SecretKind _kind = SecretKind.Password;

    [ObservableProperty]
    private string _username = string.Empty;

    [ObservableProperty]
    private string _secretValue = string.Empty;

    [ObservableProperty]
    private bool _isPasswordRevealed;

    [ObservableProperty]
    private string _validationError = string.Empty;

    public CredentialEditorViewModel(VaultSecretItemViewModel? existing = null)
    {
        if (existing is not null)
        {
            _existingId = existing.Id;
            Name = existing.Name;
            Kind = existing.Kind;
            Username = existing.Username ?? string.Empty;
        }
    }

    public bool IsNew => string.IsNullOrEmpty(_existingId);

    public string DialogTitle => IsNew ? "New Credential" : "Edit Credential";

    public IReadOnlyList<SecretKind> AvailableKinds { get; } = Enum.GetValues<SecretKind>();

    public char PasswordMaskChar => IsPasswordRevealed ? '\0' : '●';

    public StreamGeometry RevealIconGeometry => IsPasswordRevealed ? VectorIcons.EyeClosed : VectorIcons.EyeOpen;

    public string RevealTooltip => IsPasswordRevealed ? "Hide password" : "Reveal password";

    public bool HasValidationError => !string.IsNullOrWhiteSpace(ValidationError);

    public void ToggleRevealPassword() => IsPasswordRevealed = !IsPasswordRevealed;

    public bool TryValidateAndBuild(out CredentialEditorResult? result)
    {
        result = null;
        ValidationError = string.Empty;

        string trimmedName = Name.Trim();
        if (string.IsNullOrEmpty(trimmedName))
        {
            ValidationError = "Credential name is required.";
            return false;
        }

        if (string.IsNullOrEmpty(SecretValue))
        {
            ValidationError = "Password or passphrase is required.";
            return false;
        }

        result = new CredentialEditorResult(
            _existingId,
            trimmedName,
            Kind,
            string.IsNullOrWhiteSpace(Username) ? null : Username.Trim(),
            SecretValue);
        return true;
    }

    public void ClearSensitiveInputs()
    {
        SecretValue = string.Empty;
    }

    partial void OnIsPasswordRevealedChanged(bool value)
    {
        OnPropertyChanged(nameof(PasswordMaskChar));
        OnPropertyChanged(nameof(RevealIconGeometry));
        OnPropertyChanged(nameof(RevealTooltip));
    }

    partial void OnValidationErrorChanged(string value) => OnPropertyChanged(nameof(HasValidationError));
}
