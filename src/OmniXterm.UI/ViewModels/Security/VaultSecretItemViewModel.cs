using OmniXterm.Contracts.Security;

namespace OmniXterm.UI.ViewModels.Security;

public sealed record VaultSecretItemViewModel(
    string Id,
    string Name,
    SecretKind Kind,
    string? Username,
    DateTimeOffset UpdatedAtUtc)
{
    public string ReferenceText => $"{CredentialSchemes.Vault}:{Id}";

    public string UsernameDisplay => string.IsNullOrWhiteSpace(Username) ? "—" : Username;

    public string AuthTypeDisplay => Kind switch
    {
        SecretKind.Password => "Password",
        SecretKind.PrivateKey => "Private Key",
        SecretKind.Passphrase => "Passphrase",
        SecretKind.ApiToken => "API Token",
        _ => "Secret",
    };

    public string Subtitle => string.IsNullOrWhiteSpace(Username)
        ? $"{AuthTypeDisplay} · {ReferenceText}"
        : $"{AuthTypeDisplay} · {Username} · {ReferenceText}";

    public static VaultSecretItemViewModel FromMetadata(SecretMetadata metadata) =>
        new(metadata.Id, metadata.Name, metadata.Kind, metadata.Username, metadata.UpdatedAtUtc);
}
