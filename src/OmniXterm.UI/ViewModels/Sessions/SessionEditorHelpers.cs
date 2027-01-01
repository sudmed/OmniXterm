using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.UI.ViewModels.Sessions;

internal static class SessionEditorHelpers
{
    private static readonly HashSet<string> AllowedCredentialSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        CredentialSchemes.Vault,
        CredentialSchemes.WinCred,
        CredentialSchemes.KeePass,
        CredentialSchemes.Cli,
    };

    public static bool ValidateCredentialRef(string credentialRef, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(credentialRef))
        {
            return true;
        }

        if (!CredentialReference.TryParse(credentialRef, out CredentialReference parsed) ||
            !AllowedCredentialSchemes.Contains(parsed.Scheme))
        {
            error = "Credential reference must use vault:, wincred:, keepass:, or cli: (plaintext passwords are never stored in sessions.yaml).";
            return false;
        }

        return true;
    }

    public static string[] ParseTags(string raw) =>
        string.IsNullOrWhiteSpace(raw)
            ? Array.Empty<string>()
            : raw.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

    public static IReadOnlyList<FolderChoice> BuildFolderChoices(IReadOnlyList<SessionFolder> folders)
    {
        var choices = new List<FolderChoice>(folders.Count + 1) { new(null, "(Root)") };
        var byId = folders.ToDictionary(static f => f.Id, StringComparer.Ordinal);
        foreach (SessionFolder folder in folders)
        {
            if (folder.IsReadOnly)
            {
                continue;
            }

            choices.Add(new FolderChoice(folder.Id, BuildFolderPath(folder, byId)));
        }

        return choices;
    }

    private static string BuildFolderPath(SessionFolder folder, Dictionary<string, SessionFolder> byId)
    {
        var segments = new Stack<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        SessionFolder? current = folder;
        while (current is not null && visited.Add(current.Id))
        {
            segments.Push(current.Name);
            current = current.ParentId is not null && byId.TryGetValue(current.ParentId, out SessionFolder? parent)
                ? parent
                : null;
        }

        return string.Join(" / ", segments);
    }
}
