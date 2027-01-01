using System.Globalization;
using System.Text;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Import;

public sealed class PuttyRegImporter : ISessionImporter
{
    public const string ImporterFormatName = "PuTTY Registry (*.reg)";

    private const string SessionsKeyMarker = @"\Software\SimonTatham\PuTTY\Sessions\";
    private static readonly string[] Extensions = [".reg"];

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
        string text = ImportEncodingHelper.DecodePuttyRegText(rawBytes, out Encoding detectedEncoding);
        Encoding fallbackEncoding = DeterminePercentFallbackEncoding(text, detectedEncoding);

        var sessions = new List<SessionDefinition>();
        var warnings = new List<ImportWarning>();
        var entries = ParseRegistrySections(text, fallbackEncoding, ct);

        int counter = 1;
        foreach (PuttySection section in entries)
        {
            ct.ThrowIfCancellationRequested();
            SessionDefinition? session = BuildSession(section, counter, sourceName, warnings);
            if (session is not null)
            {
                sessions.Add(session);
                counter++;
            }
        }

        return new ImportResult(
            FormatName,
            sourceName,
            Array.Empty<SessionFolder>(),
            sessions,
            warnings);
    }

    private static Encoding DeterminePercentFallbackEncoding(string text, Encoding detectedEncoding)
    {
        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            if (trimmed.StartsWith("REGEDIT4", StringComparison.OrdinalIgnoreCase))
            {
                return ImportEncodingHelper.GetCp1251();
            }

            break;
        }

        return detectedEncoding is UTF8Encoding or UnicodeEncoding
            ? ImportEncodingHelper.GetCp1251()
            : detectedEncoding;
    }

    private static List<PuttySection> ParseRegistrySections(
        string text,
        Encoding fallbackEncoding,
        CancellationToken ct)
    {
        var sections = new List<PuttySection>();
        PuttySection? current = null;

        using var reader = new StringReader(text);
        int lineNumber = 0;
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            ct.ThrowIfCancellationRequested();
            lineNumber++;

            string line = PuttyRegLineParser.ReadContinuedLine(rawLine, reader, ref lineNumber);
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith(';'))
            {
                continue;
            }

            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                current = TryStartPuttySection(trimmed[1..^1], fallbackEncoding);
                if (current is not null)
                {
                    sections.Add(current);
                }

                continue;
            }

            if (current is not null && PuttyRegLineParser.TryParseRegistryValue(trimmed, out string key, out string val))
            {
                current.Values[key] = (val, lineNumber);
            }
        }

        return sections;
    }

    private static PuttySection? TryStartPuttySection(string keyPath, Encoding fallbackEncoding)
    {
        int idx = keyPath.IndexOf(SessionsKeyMarker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            return null;
        }

        string encodedName = keyPath[(idx + SessionsKeyMarker.Length)..].Trim();
        if (string.IsNullOrEmpty(encodedName) || encodedName.Contains('\\', StringComparison.Ordinal))
        {
            return null;
        }

        string decodedName = ImportEncodingHelper.DecodePuttyPercentName(encodedName, fallbackEncoding);
        return new PuttySection(decodedName);
    }

    private static SessionDefinition? BuildSession(
        PuttySection section,
        int index,
        string sourceName,
        List<ImportWarning> warnings)
    {
        WarnAndStripSensitive(section, sourceName, warnings);
        if (!TryExtractHostAndUser(section, sourceName, warnings, out ProtocolType protocol, out string host, out string? username))
        {
            return null;
        }

        int port = ImportEncodingHelper.TryParsePort(section.GetString("PortNumber"), out int parsedPort)
            ? parsedPort
            : ImportEncodingHelper.GetDefaultPort(protocol);

        Dictionary<string, string>? options = BuildProtocolOptions(section);
        SessionOverrides? overrides = BuildOverrides(section, username);

        return new SessionDefinition(
            Id: $"putty-s-{index}",
            FolderId: null,
            Name: section.Name,
            Protocol: protocol,
            Host: host,
            Port: port,
            Overrides: overrides,
            ProtocolOptions: options);
    }

    private static bool TryExtractHostAndUser(
        PuttySection section,
        string sourceName,
        List<ImportWarning> warnings,
        out ProtocolType protocol,
        out string host,
        out string? username)
    {
        protocol = MapProtocol(section.GetString("Protocol"));
        username = section.GetString("UserName");
        string rawHost = section.GetString("HostName") ?? string.Empty;
        host = rawHost.Trim();

        if (string.IsNullOrWhiteSpace(host) &&
            string.Equals(section.Name, "Default Settings", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int atIdx = host.LastIndexOf('@');
        if (atIdx > 0)
        {
            username ??= host[..atIdx].Trim();
            host = host[(atIdx + 1)..].Trim();
        }

        if (string.IsNullOrWhiteSpace(host) && protocol != ProtocolType.Serial)
        {
            warnings.Add(new ImportWarning(sourceName, null, $"PuTTY session '{section.Name}' has no HostName; skipped."));
            return false;
        }

        return true;
    }

    private static Dictionary<string, string>? BuildProtocolOptions(PuttySection section)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        string? pubKey = section.GetString("PublicKeyFile");
        if (!string.IsNullOrWhiteSpace(pubKey))
        {
            options[ProtocolOptionKeys.IdentityFile] = pubKey;
        }

        if (section.GetInt("AgentFwd") == 1)
        {
            options[ProtocolOptionKeys.ForwardAgent] = "true";
        }

        return options.Count > 0 ? options : null;
    }

    private static SessionOverrides? BuildOverrides(PuttySection section, string? username)
    {
        bool? x11 = section.GetInt("X11Forward") is int x11Val ? x11Val != 0 : null;
        int? keepAlive = section.GetInt("PingIntervalSecs") is int ka && ka > 0 ? ka : null;
        ProxyConfig? proxy = ParseProxy(section);
        string? cleanUser = string.IsNullOrWhiteSpace(username) ? null : username;

        if (cleanUser is null && proxy is null && !x11.HasValue && !keepAlive.HasValue)
        {
            return null;
        }

        return new SessionOverrides(
            Username: cleanUser,
            Proxy: proxy,
            X11Forwarding: x11,
            KeepAliveSeconds: keepAlive);
    }

    private static void WarnAndStripSensitive(PuttySection section, string sourceName, List<ImportWarning> warnings)
    {
        foreach (KeyValuePair<string, (string Value, int LineNumber)> pair in section.Values)
        {
            if (string.IsNullOrWhiteSpace(pair.Value.Value))
            {
                continue;
            }

            string key = pair.Key;
            if (string.Equals(key, "RemoteCommand", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(key, "ProxyTelnetCommand", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(key, "LocalProxyCommand", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add(new ImportWarning(
                    sourceName,
                    pair.Value.LineNumber,
                    $"Stripped '{key}' from PuTTY session '{section.Name}' by default."));
            }
            else if (ImportEncodingHelper.IsSecretFieldName(key))
            {
                warnings.Add(new ImportWarning(
                    sourceName,
                    pair.Value.LineNumber,
                    $"Stripped sensitive field '{key}' from PuTTY session '{section.Name}' by default."));
            }
        }
    }

    private static ProxyConfig? ParseProxy(PuttySection section)
    {
        int method = section.GetInt("ProxyMethod") ?? 0;
        string? proxyType = method switch
        {
            1 => ProxyConfig.TypeSocks4,
            2 => ProxyConfig.TypeSocks5,
            3 => ProxyConfig.TypeHttpConnect,
            _ => null,
        };

        string? proxyHost = section.GetString("ProxyHost");
        if (proxyType is null || string.IsNullOrWhiteSpace(proxyHost))
        {
            return null;
        }

        int proxyPort = ImportEncodingHelper.TryParsePort(section.GetString("ProxyPort"), out int p) ? p : 1080;
        return new ProxyConfig(proxyType, proxyHost.Trim(), proxyPort);
    }

    private static ProtocolType MapProtocol(string? raw) => (raw ?? "ssh").Trim().ToLowerInvariant() switch
    {
        "ssh" => ProtocolType.Ssh,
        "telnet" or "raw" => ProtocolType.Telnet,
        "rlogin" => ProtocolType.Rsh,
        "serial" => ProtocolType.Serial,
        _ => ProtocolType.Ssh,
    };

    private sealed class PuttySection(string name)
    {
        public string Name { get; } = name;
        public Dictionary<string, (string Value, int LineNumber)> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string? GetString(string key) =>
            Values.TryGetValue(key, out (string Value, int LineNumber) entry) ? entry.Value : null;

        public int? GetInt(string key) =>
            Values.TryGetValue(key, out (string Value, int LineNumber) entry) &&
            int.TryParse(entry.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)
                ? v
                : null;
    }
}
