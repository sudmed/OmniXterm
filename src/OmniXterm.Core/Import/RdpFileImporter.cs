using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Import;

public sealed class RdpFileImporter : ISessionImporter
{
    public const string ImporterFormatName = "Remote Desktop (*.rdp)";

    private static readonly string[] Extensions = [".rdp"];
    private static readonly Dictionary<string, string> SafeOptionMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["gatewayhostname"] = ProtocolOptionKeys.GatewayHostname,
        ["screen mode id"] = ProtocolOptionKeys.ScreenModeId,
        ["enablecredsspsupport"] = ProtocolOptionKeys.EnableCredSspSupport,
        ["redirectclipboard"] = ProtocolOptionKeys.RedirectClipboard,
        ["redirectdrives"] = ProtocolOptionKeys.RedirectDrives,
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

        var parsed = ParseRdpProperties(text, sourceName, ct);
        if (string.IsNullOrWhiteSpace(parsed.FullAddress))
        {
            parsed.Warnings.Add(new ImportWarning(sourceName, null, "RDP file does not specify 'full address'; no session imported."));
            return new ImportResult(FormatName, sourceName, Array.Empty<SessionFolder>(), Array.Empty<SessionDefinition>(), parsed.Warnings);
        }

        SessionDefinition session = BuildRdpSession(parsed, sourceName);
        return new ImportResult(FormatName, sourceName, Array.Empty<SessionFolder>(), [session], parsed.Warnings);
    }

    private static RdpParseState ParseRdpProperties(string text, string sourceName, CancellationToken ct)
    {
        var state = new RdpParseState();
        using var reader = new StringReader(text);
        int lineNumber = 0;
        string? line;

        while ((line = reader.ReadLine()) is not null)
        {
            ct.ThrowIfCancellationRequested();
            lineNumber++;

            if (TryParseRdpLine(line, out string key, out string value))
            {
                ApplyRdpProperty(key, value, sourceName, lineNumber, state);
            }
        }

        return state;
    }

    private static SessionDefinition BuildRdpSession(RdpParseState state, string sourceName)
    {
        (string host, int? parsedPort) = ImportEncodingHelper.SplitHostPort(state.FullAddress!);
        int port = parsedPort ?? ImportEncodingHelper.GetDefaultPort(ProtocolType.Rdp);
        string? effectiveUser = CombineDomainAndUser(state.Domain, state.Username);
        string sessionName = Path.GetFileNameWithoutExtension(sourceName);
        if (string.IsNullOrWhiteSpace(sessionName))
        {
            sessionName = host;
        }

        return new SessionDefinition(
            Id: "rdp-s-1",
            FolderId: null,
            Name: sessionName,
            Protocol: ProtocolType.Rdp,
            Host: host,
            Port: port,
            Overrides: effectiveUser is not null ? new SessionOverrides(Username: effectiveUser) : null,
            ProtocolOptions: state.Options.Count > 0 ? state.Options : null);
    }

    private static void ApplyRdpProperty(
        string key,
        string value,
        string sourceName,
        int lineNumber,
        RdpParseState state)
    {
        string lower = key.ToLowerInvariant();
        if (lower == "full address")
        {
            state.FullAddress = value.Trim();
            return;
        }

        if (lower == "username")
        {
            state.Username = value.Trim();
            return;
        }

        if (lower == "domain")
        {
            state.Domain = value.Trim();
            return;
        }

        if (SafeOptionMap.TryGetValue(lower, out string? optionKey))
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                state.Options[optionKey] = value.Trim();
            }

            return;
        }

        WarnIfSensitiveOrAutoExec(key, lower, value, sourceName, lineNumber, state.Warnings);
    }

    private static void WarnIfSensitiveOrAutoExec(
        string key,
        string lower,
        string value,
        string sourceName,
        int lineNumber,
        List<ImportWarning> warnings)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        if (lower is "alternate shell" or "remoteapplicationprogram" or "remoteapplicationcmdline")
        {
            warnings.Add(new ImportWarning(
                sourceName, lineNumber, $"Stripped RDP startup/auto-execute directive '{key}' by default (requires explicit consent)."));
        }
        else if (ImportEncodingHelper.IsSecretFieldName(lower))
        {
            warnings.Add(new ImportWarning(
                sourceName, lineNumber, $"Stripped sensitive RDP credential directive '{key}' by default."));
        }
    }

    private static bool TryParseRdpLine(string line, out string key, out string value)
    {
        key = string.Empty;
        value = string.Empty;
        string trimmed = line.Trim();
        if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith(';'))
        {
            return false;
        }

        int firstColon = trimmed.IndexOf(':');
        if (firstColon <= 0)
        {
            return false;
        }

        int secondColon = trimmed.IndexOf(':', firstColon + 1);
        if (secondColon < 0)
        {
            return false;
        }

        key = trimmed[..firstColon].Trim();
        value = trimmed[(secondColon + 1)..];
        return key.Length > 0;
    }

    private static string? CombineDomainAndUser(string? domain, string? username)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(domain) &&
            !username.Contains('\\', StringComparison.Ordinal) &&
            !username.Contains('@', StringComparison.Ordinal))
        {
            return $"{domain}\\{username}";
        }

        return username;
    }

    private sealed class RdpParseState
    {
        public string? FullAddress { get; set; }
        public string? Username { get; set; }
        public string? Domain { get; set; }
        public Dictionary<string, string> Options { get; } = new(StringComparer.Ordinal);
        public List<ImportWarning> Warnings { get; } = [];
    }
}
