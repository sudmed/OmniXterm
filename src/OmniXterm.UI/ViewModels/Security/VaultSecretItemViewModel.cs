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

    public string Subtitle => string.IsNullOrWhiteSpace(Username)
        ? $"{Kind} · {ReferenceText}"
        : $"{Kind} · {Username} · {ReferenceText}";

    public static VaultSecretItemViewModel FromMetadata(SecretMetadata metadata) =>
        new(metadata.Id, metadata.Name, metadata.Kind, metadata.Username, metadata.UpdatedAtUtc);
}
