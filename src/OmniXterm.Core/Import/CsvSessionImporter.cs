using System.Text;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Import;

public sealed class CsvSessionImporter : ISessionImporter
{
    public const string ImporterFormatName = "CSV Sessions (*.csv)";

    private static readonly string[] Extensions = [".csv"];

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

        List<(int LineNumber, List<string> Fields)> rows = ParseCsvRows(text, ct);
        if (rows.Count < 2)
        {
            return new ImportResult(
                FormatName, sourceName, Array.Empty<SessionFolder>(), Array.Empty<SessionDefinition>(), Array.Empty<ImportWarning>());
        }

        return ImportRows(rows, sourceName, ct);
    }

    private ImportResult ImportRows(
        List<(int LineNumber, List<string> Fields)> rows,
        string sourceName,
        CancellationToken ct)
    {
        List<string> headers = rows[0].Fields;
        Dictionary<string, int> columnMap = BuildColumnMap(headers);
        var folders = new ImportFolderBuilder();
        var sessions = new List<SessionDefinition>();
        var warnings = new List<ImportWarning>();

        int sessionIndex = 1;
        for (int r = 1; r < rows.Count; r++)
        {
            ct.ThrowIfCancellationRequested();
            (int lineNumber, List<string> fields) = rows[r];
            if (fields.All(string.IsNullOrWhiteSpace))
            {
                continue;
            }

            SessionDefinition? session = BuildSessionFromRow(
                headers, columnMap, fields, folders, sessionIndex, sourceName, lineNumber, warnings);
            if (session is not null)
            {
                sessions.Add(session);
                sessionIndex++;
            }
        }

        return new ImportResult(FormatName, sourceName, folders.Folders, sessions, warnings);
    }

    private static SessionDefinition? BuildSessionFromRow(
        List<string> headers,
        Dictionary<string, int> columnMap,
        List<string> fields,
        ImportFolderBuilder folders,
        int index,
        string sourceName,
        int lineNumber,
        List<ImportWarning> warnings)
    {
        StripSensitiveColumns(headers, fields, sourceName, lineNumber, warnings);
        if (!TryExtractAddress(columnMap, fields, sourceName, lineNumber, warnings, out string name, out ProtocolType protocol, out string host, out int port))
        {
            return null;
        }

        string? username = GetField(columnMap, fields, "username", "user");
        string? folderId = folders.EnsureFolderPath(GetField(columnMap, fields, "folder", "group", "path"));
        IReadOnlyList<string>? tags = ParseTags(GetField(columnMap, fields, "tags", "tag"));
        string? notes = GetField(columnMap, fields, "notes", "description", "comment");
        bool isFavorite = ParseBool(GetField(columnMap, fields, "is_favorite", "favorite"));

        Dictionary<string, string>? options = BuildProtocolOptions(columnMap, fields);
        SessionOverrides? overrides = (username is not null || tags is not null)
            ? new SessionOverrides(Username: username, Tags: tags)
            : null;

        return new SessionDefinition(
            Id: $"csv-s-{index}",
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
        Dictionary<string, int> columnMap,
        List<string> fields,
        string sourceName,
        int lineNumber,
        List<ImportWarning> warnings,
        out string name,
        out ProtocolType protocol,
        out string host,
        out int port)
    {
        string rawHost = GetField(columnMap, fields, "host", "hostname", "address") ?? string.Empty;
        name = GetField(columnMap, fields, "name", "title", "session") ?? string.Empty;
        protocol = ProtocolType.Ssh;
        host = string.Empty;
        port = 0;

        if (string.IsNullOrWhiteSpace(rawHost) && string.IsNullOrWhiteSpace(name))
        {
            warnings.Add(new ImportWarning(sourceName, lineNumber, "Skipped CSV row missing both host and name."));
            return false;
        }

        string? protoRaw = GetField(columnMap, fields, "protocol", "type");
        protocol = ImportEncodingHelper.TryParseProtocol(protoRaw, out ProtocolType parsedProto)
            ? parsedProto
            : ProtocolType.Ssh;

        (string parsedHost, int? inlinePort) = ImportEncodingHelper.SplitHostPort(rawHost);
        host = string.IsNullOrWhiteSpace(parsedHost) ? name : parsedHost;
        if (string.IsNullOrWhiteSpace(name))
        {
            name = host;
        }

        port = ImportEncodingHelper.TryParsePort(GetField(columnMap, fields, "port"), out int colPort)
            ? colPort
            : inlinePort ?? ImportEncodingHelper.GetDefaultPort(protocol);
        return true;
    }

    private static Dictionary<string, string>? BuildProtocolOptions(Dictionary<string, int> columnMap, List<string> fields)
    {
        string? identityFile = GetField(columnMap, fields, "identity_file", "key_file", "ssh_key");
        if (string.IsNullOrWhiteSpace(identityFile))
        {
            return null;
        }

        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ProtocolOptionKeys.IdentityFile] = identityFile,
        };
    }

    private static void StripSensitiveColumns(
        List<string> headers,
        List<string> fields,
        string sourceName,
        int lineNumber,
        List<ImportWarning> warnings)
    {
        int count = Math.Min(headers.Count, fields.Count);
        for (int i = 0; i < count; i++)
        {
            string header = headers[i].Trim();
            if (string.IsNullOrWhiteSpace(header) || string.IsNullOrWhiteSpace(fields[i]))
            {
                continue;
            }

            if (ImportEncodingHelper.IsSecretFieldName(header))
            {
                warnings.Add(new ImportWarning(sourceName, lineNumber, $"Stripped sensitive CSV column '{header}' by default."));
            }
            else if (ImportEncodingHelper.IsAutoCommandFieldName(header))
            {
                warnings.Add(new ImportWarning(sourceName, lineNumber, $"Stripped startup/auto-command CSV column '{header}' by default."));
            }
        }
    }

    private static Dictionary<string, int> BuildColumnMap(List<string> headers)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < headers.Count; i++)
        {
            string name = headers[i].Trim();
            if (!string.IsNullOrEmpty(name))
            {
                map.TryAdd(name, i);
            }
        }

        return map;
    }

    private static string? GetField(Dictionary<string, int> map, List<string> fields, params string[] names)
    {
        foreach (string name in names)
        {
            if (map.TryGetValue(name, out int idx) && idx < fields.Count)
            {
                string val = fields[idx].Trim();
                if (!string.IsNullOrEmpty(val))
                {
                    return val;
                }
            }
        }

        return null;
    }

    private static IReadOnlyList<string>? ParseTags(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string[] parts = raw.Split([';', '|', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length > 0 ? parts : null;
    }

    private static bool ParseBool(string? raw) =>
        string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(raw, "1", StringComparison.Ordinal) ||
        string.Equals(raw, "yes", StringComparison.OrdinalIgnoreCase);

    private static List<(int LineNumber, List<string> Fields)> ParseCsvRows(string text, CancellationToken ct)
    {
        var state = new CsvScannerState();
        for (int i = 0; i < text.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (state.InQuotes)
            {
                ConsumeQuotedChar(text, ref i, state);
            }
            else
            {
                ConsumeUnquotedChar(text, ref i, state);
            }
        }

        if (state.Field.Length > 0 || state.CurrentRow.Count > 0)
        {
            state.CurrentRow.Add(state.Field.ToString());
            state.Rows.Add((state.RowStartLine, state.CurrentRow));
        }

        return state.Rows;
    }

    private static void ConsumeQuotedChar(string text, ref int index, CsvScannerState state)
    {
        char c = text[index];
        if (c == '"')
        {
            if (index + 1 < text.Length && text[index + 1] == '"')
            {
                state.Field.Append('"');
                index++;
            }
            else
            {
                state.InQuotes = false;
            }

            return;
        }

        if (c == '\n')
        {
            state.LineNumber++;
        }

        state.Field.Append(c);
    }

    private static void ConsumeUnquotedChar(string text, ref int index, CsvScannerState state)
    {
        char c = text[index];
        if (c == '"' && state.Field.Length == 0)
        {
            state.InQuotes = true;
            return;
        }

        if (c == ',')
        {
            state.CurrentRow.Add(state.Field.ToString());
            state.Field.Clear();
            return;
        }

        if (c is '\r' or '\n')
        {
            if (c == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
            {
                index++;
            }

            state.CurrentRow.Add(state.Field.ToString());
            state.Field.Clear();
            if (state.CurrentRow.Count > 1 || state.CurrentRow[0].Length > 0)
            {
                state.Rows.Add((state.RowStartLine, state.CurrentRow));
            }

            state.CurrentRow = [];
            state.LineNumber++;
            state.RowStartLine = state.LineNumber;
            return;
        }

        state.Field.Append(c);
    }

    private sealed class CsvScannerState
    {
        public List<(int LineNumber, List<string> Fields)> Rows { get; } = [];
        public List<string> CurrentRow { get; set; } = [];
        public StringBuilder Field { get; } = new();
        public bool InQuotes { get; set; }
        public int LineNumber { get; set; } = 1;
        public int RowStartLine { get; set; } = 1;
    }
}
