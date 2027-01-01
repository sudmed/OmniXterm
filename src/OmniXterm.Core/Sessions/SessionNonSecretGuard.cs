using System.Collections.ObjectModel;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Sessions;

internal static class SessionNonSecretGuard
{
    private static readonly HashSet<string> AllowedCredentialSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "vault",
        "wincred",
        "keepass",
        "cli",
    };

    private static readonly string[] ForbiddenKeyFragments =
    [
        "password",
        "private_key",
        "private-key",
        "privatekey",
        "passphrase",
        "secret",
        "api_token",
        "apitoken",
        "access_token",
        "auth_token",
    ];

    public static void ValidateSnapshot(SessionTreeSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (snapshot.SchemaVersion != SessionTreeSnapshot.CurrentSchemaVersion)
        {
            throw new ArgumentException(
                $"Unsupported schema version {snapshot.SchemaVersion}. Expected {SessionTreeSnapshot.CurrentSchemaVersion}.",
                nameof(snapshot));
        }

        foreach (SessionFolder folder in snapshot.Folders)
        {
            ValidateFolder(folder);
        }

        foreach (SessionDefinition session in snapshot.Sessions)
        {
            ValidateSession(session);
        }
    }

    public static void ValidateFolder(SessionFolder folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder.Id, nameof(folder));
        ArgumentException.ThrowIfNullOrWhiteSpace(folder.Name, nameof(folder));

        if (folder.Overrides is not null)
        {
            ValidateOverrides(folder.Overrides, $"folder '{folder.Id}'");
        }
    }

    public static void ValidateSession(SessionDefinition session)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(session.Id, nameof(session));
        ArgumentException.ThrowIfNullOrWhiteSpace(session.Name, nameof(session));

        if (session.Overrides is not null)
        {
            ValidateOverrides(session.Overrides, $"session '{session.Id}'");
        }

        if (session.ProtocolOptions is not null)
        {
            ValidateDictionaryKeys(session.ProtocolOptions, $"session '{session.Id}' protocol_options");
        }
    }

    public static void ValidateOverrides(SessionOverrides overrides, string ownerLabel)
    {
        ValidateCredentialRef(overrides.CredentialRef, $"{ownerLabel}.credential_ref");

        if (overrides.Proxy is not null)
        {
            ValidateCredentialRef(overrides.Proxy.CredentialRef, $"{ownerLabel}.proxy.credential_ref");
        }

        if (overrides.EnvironmentVariables is not null)
        {
            ValidateDictionaryKeys(overrides.EnvironmentVariables, $"{ownerLabel}.environment_variables");
        }
    }

    public static void ValidateCredentialRef(string? credentialRef, string context)
    {
        if (string.IsNullOrWhiteSpace(credentialRef))
        {
            return;
        }

        if (!CredentialReference.TryParse(credentialRef, out CredentialReference parsed) ||
            !AllowedCredentialSchemes.Contains(parsed.Scheme))
        {
            throw new InvalidOperationException(
                $"Invalid credential_ref in {context}. Only opaque references (vault:, wincred:, keepass:, cli:) are permitted in sessions.yaml.");
        }
    }

    public static void ValidateDictionaryKeys(IReadOnlyDictionary<string, string> dictionary, string context)
    {
        foreach (string key in dictionary.Keys)
        {
            if (IsForbiddenSecretKey(key))
            {
                throw new InvalidOperationException(
                    $"Forbidden secret key '{key}' detected in {context}. Raw secrets must never be persisted to sessions.yaml.");
            }
        }
    }

    public static bool IsForbiddenSecretKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        foreach (string fragment in ForbiddenKeyFragments)
        {
            if (key.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static IReadOnlyDictionary<string, string> CloneReadOnlyDictionary(IReadOnlyDictionary<string, string>? source)
    {
        if (source is null || source.Count == 0)
        {
            return ReadOnlyDictionary<string, string>.Empty;
        }

        var copy = new Dictionary<string, string>(source.Count, StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> pair in source)
        {
            copy[pair.Key] = pair.Value;
        }

        return new ReadOnlyDictionary<string, string>(copy);
    }
}
