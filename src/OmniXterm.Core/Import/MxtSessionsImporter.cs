using System.Globalization;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Import;

public sealed class MxtSessionsImporter : ISessionImporter
{
    public const string ImporterFormatName = "MXT Sessions (*.mxtsessions)";

    private static readonly string[] Extensions = [".mxtsessions"];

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

        var state = new MxtParseState(sourceName);
        ParseLines(text, state, ct);
        return new ImportResult(FormatName, sourceName, state.Folders.Folders, state.Sessions, state.Warnings);
    }

    private static void ParseLines(string text, MxtParseState state, CancellationToken ct)
    {
        using var reader = new StringReader(text);
        int lineNumber = 0;
        string? line;

        while ((line = reader.ReadLine()) is not null)
        {
            ct.ThrowIfCancellationRequested();
            lineNumber++;

            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith(';') || trimmed.StartsWith('#'))
            {
                continue;
            }

            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                state.CurrentSection = trimmed[1..^1].Trim();
                state.CurrentFolderId = null;
                continue;
            }

            ProcessKeyValueLine(trimmed, lineNumber, state);
        }
    }

    private static void ProcessKeyValueLine(string trimmed, int lineNumber, MxtParseState state)
    {
        if (state.CurrentSection is null)
        {
            return;
        }

        int eq = trimmed.IndexOf('=');
        if (eq <= 0)
        {
            return;
        }

        string key = trimmed[..eq].Trim();
        string value = trimmed[(eq + 1)..];

        if (string.Equals(state.CurrentSection, "Passwords", StringComparison.OrdinalIgnoreCase) ||
            ImportEncodingHelper.IsSecretFieldName(key))
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                state.Warnings.Add(new ImportWarning(
                    state.SourceName, lineNumber, $"Stripped plaintext/stored password entry '{key}' by default."));
            }

            return;
        }

        if (!state.CurrentSection.StartsWith("Bookmarks", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(key, "ImgNum", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (string.Equals(key, "SubRep", StringComparison.OrdinalIgnoreCase))
        {
            state.CurrentFolderId = state.Folders.EnsureFolderPath(value);
            return;
        }

        SessionDefinition? parsed = ParseBookmarkEntry(key, value, lineNumber, state);
        if (parsed is not null)
        {
            state.Sessions.Add(parsed);
            state.SessionCounter++;
        }
    }

    private static SessionDefinition? ParseBookmarkEntry(
        string name,
        string rawValue,
        int lineNumber,
        MxtParseState state)
    {
        if (!TrySplitBookmarkFields(name, rawValue, lineNumber, state, out string[] hashParts, out string[] protoFields))
        {
            return null;
        }

        ProtocolType protocol = MapProtocolCode(protoFields[0]);
        string host = protoFields[1].Trim();
        if (string.IsNullOrEmpty(host) && protocol is not (ProtocolType.LocalShell or ProtocolType.Wsl or ProtocolType.Serial))
        {
            state.Warnings.Add(new ImportWarning(state.SourceName, lineNumber, $"MXT bookmark '{name}' has no host; skipped."));
            return null;
        }

        int port = protoFields.Length > 2 && ImportEncodingHelper.TryParsePort(protoFields[2], out int parsedPort)
            ? parsedPort
            : ImportEncodingHelper.GetDefaultPort(protocol);

        string? username = protoFields.Length > 3 && !string.IsNullOrWhiteSpace(protoFields[3])
            ? protoFields[3].Trim()
            : null;

        WarnStrippedBookmarkFields(name, protocol, hashParts, protoFields, lineNumber, state);
        (string? fontFamily, double? fontSize) = ParseTerminalSettings(hashParts.Length > 3 ? hashParts[3] : null);
        SessionOverrides? overrides = (username is not null || fontFamily is not null || fontSize.HasValue)
            ? new SessionOverrides(Username: username, FontFamily: fontFamily, FontSize: fontSize)
            : null;

        return new SessionDefinition(
            Id: $"mxt-s-{state.SessionCounter}",
            FolderId: state.CurrentFolderId,
            Name: name,
            Protocol: protocol,
            Host: host,
            Port: port,
            Overrides: overrides);
    }

    private static bool TrySplitBookmarkFields(
        string name,
        string rawValue,
        int lineNumber,
        MxtParseState state,
        out string[] hashParts,
        out string[] protoFields)
    {
        hashParts = Array.Empty<string>();
        protoFields = Array.Empty<string>();
        if (!rawValue.StartsWith('#'))
        {
            return false;
        }

        hashParts = rawValue.Split('#');
        if (hashParts.Length < 3)
        {
            state.Warnings.Add(new ImportWarning(state.SourceName, lineNumber, $"Malformed MXT bookmark entry '{name}'; skipped."));
            return false;
        }

        protoFields = hashParts[2].Split('%');
        if (protoFields.Length < 2)
        {
            state.Warnings.Add(new ImportWarning(state.SourceName, lineNumber, $"Incomplete MXT bookmark '{name}'; skipped."));
            return false;
        }

        return true;
    }

    private static void WarnStrippedBookmarkFields(
        string name,
        ProtocolType protocol,
        string[] hashParts,
        string[] protoFields,
        int lineNumber,
        MxtParseState state)
    {
        if (hashParts.Length > 5 && !string.IsNullOrWhiteSpace(hashParts[5]))
        {
            state.Warnings.Add(new ImportWarning(
                state.SourceName, lineNumber, $"Stripped startup/execute command from session '{name}' by default."));
        }

        if (protocol is ProtocolType.Ftp or ProtocolType.Ftps or ProtocolType.Vnc &&
            protoFields.Length > 4 &&
            !string.IsNullOrWhiteSpace(protoFields[4]))
        {
            state.Warnings.Add(new ImportWarning(
                state.SourceName, lineNumber, $"Stripped embedded password from session '{name}' by default."));
        }
    }

    private static (string? FontFamily, double? FontSize) ParseTerminalSettings(string? settingsPart)
    {
        if (string.IsNullOrWhiteSpace(settingsPart))
        {
            return (null, null);
        }

        string[] parts = settingsPart.Split('%');
        string? fontFamily = parts.Length > 0 && !string.IsNullOrWhiteSpace(parts[0]) ? parts[0].Trim() : null;
        double? fontSize = null;
        if (parts.Length > 1 &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double size) &&
            size is >= 6.0 and <= 72.0)
        {
            fontSize = size;
        }

        return (fontFamily, fontSize);
    }

    private static ProtocolType MapProtocolCode(string code) => code.Trim() switch
    {
        "0" => ProtocolType.Ssh,
        "1" => ProtocolType.Telnet,
        "2" => ProtocolType.Rsh,
        "3" => ProtocolType.Xdmcp,
        "4" => ProtocolType.Rdp,
        "5" => ProtocolType.Vnc,
        "6" => ProtocolType.Ftp,
        "7" => ProtocolType.Sftp,
        "8" => ProtocolType.Serial,
        "9" => ProtocolType.LocalShell,
        "10" => ProtocolType.Wsl,
        "13" => ProtocolType.Mosh,
        _ => ProtocolType.Ssh,
    };

    private sealed class MxtParseState(string sourceName)
    {
        public string SourceName { get; } = sourceName;
        public ImportFolderBuilder Folders { get; } = new();
        public List<SessionDefinition> Sessions { get; } = [];
        public List<ImportWarning> Warnings { get; } = [];
        public string? CurrentSection { get; set; }
        public string? CurrentFolderId { get; set; }
        public int SessionCounter { get; set; } = 1;
    }
}
