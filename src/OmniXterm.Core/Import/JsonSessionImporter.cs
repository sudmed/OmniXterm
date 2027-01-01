using System.Text.Json;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Import;

public sealed class JsonSessionImporter : ISessionImporter
{
    public const string ImporterFormatName = "JSON Sessions (*.json)";

    private static readonly string[] Extensions = [".json"];
    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
        MaxDepth = 64,
    };

    public string FormatName => ImporterFormatName;

    public IReadOnlyList<string> SupportedExtensions => Extensions;

    public async Task<ImportResult> ImportAsync(
        Stream input,
        string sourceName,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);

        byte[] rawBytes = await ImportEncodingHelper.ReadAllBytesBoundedAsync(input, ct: ct).ConfigureAwait(false);
        string text = ImportEncodingHelper.DecodeTextAuto(rawBytes, out _);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text, DocumentOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Invalid JSON session import '{sourceName}': {ex.Message}", ex);
        }

        using (document)
        {
            return ImportRootElement(document.RootElement, sourceName, ct);
        }
    }

    private ImportResult ImportRootElement(JsonElement root, string sourceName, CancellationToken ct)
    {
        var folders = new ImportFolderBuilder();
        var explicitFolders = new List<SessionFolder>();
        var sessions = new List<SessionDefinition>();
        var warnings = new List<ImportWarning>();

        if (root.ValueKind == JsonValueKind.Array)
        {
            ParseSessionsArray(root, folders, sessions, warnings, sourceName, ct);
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            if (JsonImportFieldReader.TryGetPropertyIgnoreCase(root, "folders", out JsonElement foldersEl) &&
                foldersEl.ValueKind == JsonValueKind.Array)
            {
                ParseExplicitFolders(foldersEl, explicitFolders, ct);
            }

            if (JsonImportFieldReader.TryGetPropertyIgnoreCase(root, "sessions", out JsonElement sessionsEl) &&
                sessionsEl.ValueKind == JsonValueKind.Array)
            {
                ParseSessionsArray(sessionsEl, folders, sessions, warnings, sourceName, ct);
            }
        }
        else
        {
            throw new InvalidDataException($"Expected JSON array or object in '{sourceName}'.");
        }

        List<SessionFolder> allFolders = [.. explicitFolders, .. folders.Folders];
        return new ImportResult(FormatName, sourceName, allFolders, sessions, warnings);
    }

    private static void ParseExplicitFolders(
        JsonElement foldersArray,
        List<SessionFolder> target,
        CancellationToken ct)
    {
        int index = 1;
        foreach (JsonElement element in foldersArray.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            if (element.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string id = JsonImportFieldReader.GetString(element, "id") ?? $"json-f-{index}";
            string? parentId = JsonImportFieldReader.GetString(element, "parent_id", "parentId");
            string? name = JsonImportFieldReader.GetString(element, "name");
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            string? color = JsonImportFieldReader.GetString(element, "color_hex", "colorHex");
            target.Add(new SessionFolder(id, parentId, name, color));
            index++;
        }
    }

    private static void ParseSessionsArray(
        JsonElement sessionsArray,
        ImportFolderBuilder folders,
        List<SessionDefinition> sessions,
        List<ImportWarning> warnings,
        string sourceName,
        CancellationToken ct)
    {
        int index = 1;
        foreach (JsonElement element in sessionsArray.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            if (element.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            SessionDefinition? session = ParseSessionObject(element, folders, index, sourceName, warnings);
            if (session is not null)
            {
                sessions.Add(session);
                index++;
            }
        }
    }

    private static SessionDefinition? ParseSessionObject(
        JsonElement obj,
        ImportFolderBuilder folders,
        int index,
        string sourceName,
        List<ImportWarning> warnings)
    {
        StripSensitiveProperties(obj, sourceName, warnings);
        if (!TryExtractAddress(obj, index, sourceName, warnings, out string name, out ProtocolType protocol, out string host, out int port))
        {
            return null;
        }

        string? username = JsonImportFieldReader.GetString(obj, "username", "user");
        string? folderId = JsonImportFieldReader.GetString(obj, "folder_id", "folderId")
            ?? folders.EnsureFolderPath(JsonImportFieldReader.GetString(obj, "folder", "group", "path"));
        IReadOnlyList<string>? tags = JsonImportFieldReader.ParseTags(obj);
        string? notes = JsonImportFieldReader.GetString(obj, "notes", "description");
        bool isFavorite = JsonImportFieldReader.GetBool(obj, "is_favorite", "isFavorite", "favorite");

        string? identityFile = JsonImportFieldReader.GetString(obj, "identity_file", "identityFile", "key_file");
        Dictionary<string, string>? options = !string.IsNullOrWhiteSpace(identityFile)
            ? new Dictionary<string, string>(StringComparer.Ordinal) { [ProtocolOptionKeys.IdentityFile] = identityFile }
            : null;

        SessionOverrides? overrides = (username is not null || tags is not null)
            ? new SessionOverrides(Username: username, Tags: tags)
            : null;

        return new SessionDefinition(
            Id: JsonImportFieldReader.GetString(obj, "id") ?? $"json-s-{index}",
            FolderId: folderId,
            Name: name,
            Protocol: protocol,
            Host: host,
            Port: port,
            Overrides: overrides,
            IsFavorite: isFavorite,
            Notes: notes,
            ProtocolOptions: options);
    }

    private static bool TryExtractAddress(
        JsonElement obj,
        int index,
        string sourceName,
        List<ImportWarning> warnings,
        out string name,
        out ProtocolType protocol,
        out string host,
        out int port)
    {
        string rawHost = JsonImportFieldReader.GetString(obj, "host", "hostname", "address") ?? string.Empty;
        name = JsonImportFieldReader.GetString(obj, "name", "title") ?? string.Empty;
        protocol = ProtocolType.Ssh;
        host = string.Empty;
        port = 0;

        if (string.IsNullOrWhiteSpace(rawHost) && string.IsNullOrWhiteSpace(name))
        {
            warnings.Add(new ImportWarning(sourceName, null, $"Skipped JSON session #{index} missing both host and name."));
            return false;
        }

        string? protoRaw = JsonImportFieldReader.GetString(obj, "protocol", "type");
        protocol = ImportEncodingHelper.TryParseProtocol(protoRaw, out ProtocolType parsedProto)
            ? parsedProto
            : ProtocolType.Ssh;

        (string parsedHost, int? inlinePort) = ImportEncodingHelper.SplitHostPort(rawHost);
        host = string.IsNullOrWhiteSpace(parsedHost) ? name : parsedHost;
        if (string.IsNullOrWhiteSpace(name))
        {
            name = host;
        }

        port = JsonImportFieldReader.GetInt(obj, "port") is int jsonPort && jsonPort is >= 1 and <= 65535
            ? jsonPort
            : inlinePort ?? ImportEncodingHelper.GetDefaultPort(protocol);
        return true;
    }

    private static void StripSensitiveProperties(
        JsonElement obj,
        string sourceName,
        List<ImportWarning> warnings)
    {
        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            if (prop.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                continue;
            }

            if (prop.Value.ValueKind == JsonValueKind.String &&
                string.IsNullOrWhiteSpace(prop.Value.GetString()))
            {
                continue;
            }

            if (ImportEncodingHelper.IsSecretFieldName(prop.Name))
            {
                warnings.Add(new ImportWarning(
                    sourceName,
                    null,
                    $"Stripped sensitive JSON property '{prop.Name}' by default."));
            }
            else if (ImportEncodingHelper.IsAutoCommandFieldName(prop.Name))
            {
                warnings.Add(new ImportWarning(
                    sourceName,
                    null,
                    $"Stripped startup/auto-command JSON property '{prop.Name}' by default."));
            }
        }
    }
}
