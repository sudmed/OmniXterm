using System.Globalization;
using System.Text;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Logging;

public static class SessionLogPathResolver
{
    public const string DefaultTemplate = "{session}_{host}_{date}_{time}.log";
    private const int MaxFileNameLength = 160;
    private const int MaxTokenLength = 64;

    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static string ResolveOutputDirectory(SessionLogOptions options, EnterprisePolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        string? forcedDirectory = policy?.ForceSessionLoggingDirectory;
        string rawDirectory = !string.IsNullOrWhiteSpace(forcedDirectory)
            ? forcedDirectory
            : options.OutputDirectory;

        if (string.IsNullOrWhiteSpace(rawDirectory))
        {
            throw new ArgumentException("Session log output directory must be specified.", nameof(options));
        }

        return Path.GetFullPath(rawDirectory);
    }

    public static string ResolveFilePath(
        SessionLogOptions options,
        SessionLogContext context,
        EnterprisePolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(context);

        string outputDirectory = ResolveOutputDirectory(options, policy);
        string template = string.IsNullOrWhiteSpace(options.FileNameTemplate)
            ? DefaultTemplate
            : options.FileNameTemplate;

        string rendered = RenderTemplate(template, context);
        string safeFileName = SanitizeFileName(rendered, options.Format);
        string combined = Path.GetFullPath(Path.Combine(outputDirectory, safeFileName));

        EnsurePathWithinDirectory(outputDirectory, combined);
        return combined;
    }

    private static string RenderTemplate(string template, SessionLogContext context)
    {
        DateTimeOffset utc = context.StartedAtUtc.ToUniversalTime();
        string date = utc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string time = utc.ToString("HH-mm-ss", CultureInfo.InvariantCulture);
        string timestamp = utc.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string session = SanitizeToken(context.SessionName, "session");
        string host = SanitizeToken(context.Host, "local");
        string user = SanitizeToken(context.Username, "user");
        string protocol = SanitizeToken(context.Protocol, "local");

        var sb = new StringBuilder(template.Length + 32);
        int i = 0;
        while (i < template.Length)
        {
            if (template[i] == '{')
            {
                int close = template.IndexOf('}', i + 1);
                if (close > i + 1 && close - i <= 24)
                {
                    string key = template.Substring(i + 1, close - i - 1);
                    if (TryResolvePlaceholder(key, date, time, timestamp, session, host, user, protocol, out string value))
                    {
                        sb.Append(value);
                        i = close + 1;
                        continue;
                    }
                }
            }

            sb.Append(template[i]);
            i++;
        }

        return sb.ToString();
    }

    private static bool TryResolvePlaceholder(
        string key,
        string date,
        string time,
        string timestamp,
        string session,
        string host,
        string user,
        string protocol,
        out string value)
    {
        if (key.Equals("date", StringComparison.OrdinalIgnoreCase))
        {
            value = date;
            return true;
        }

        if (key.Equals("time", StringComparison.OrdinalIgnoreCase))
        {
            value = time;
            return true;
        }

        if (key.Equals("timestamp", StringComparison.OrdinalIgnoreCase))
        {
            value = timestamp;
            return true;
        }

        if (key.Equals("session", StringComparison.OrdinalIgnoreCase))
        {
            value = session;
            return true;
        }

        if (key.Equals("host", StringComparison.OrdinalIgnoreCase))
        {
            value = host;
            return true;
        }

        if (key.Equals("user", StringComparison.OrdinalIgnoreCase))
        {
            value = user;
            return true;
        }

        if (key.Equals("protocol", StringComparison.OrdinalIgnoreCase))
        {
            value = protocol;
            return true;
        }

        value = string.Empty;
        return false;
    }

    private static string SanitizeToken(string? rawValue, string fallback)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return fallback;
        }

        string cleaned = ReplaceInvalidChars(rawValue.Trim(), allowDots: false);
        cleaned = cleaned.Trim('_', ' ');
        if (cleaned.Length > MaxTokenLength)
        {
            cleaned = cleaned[..MaxTokenLength];
        }

        return string.IsNullOrEmpty(cleaned) ? fallback : cleaned;
    }

    private static string SanitizeFileName(string rawFileName, SessionLogFormat format)
    {
        string replaced = ReplaceInvalidChars(rawFileName, allowDots: true);
        while (replaced.Contains("..", StringComparison.Ordinal))
        {
            replaced = replaced.Replace("..", "_", StringComparison.Ordinal);
        }

        replaced = replaced.Trim(' ', '.');
        if (string.IsNullOrEmpty(replaced))
        {
            replaced = format == SessionLogFormat.Html ? "session.html" : "session.log";
        }

        int firstDot = replaced.IndexOf('.');
        string firstSegment = firstDot >= 0 ? replaced[..firstDot] : replaced;
        if (ReservedWindowsNames.Contains(firstSegment))
        {
            replaced = "_" + replaced;
        }

        if (replaced.Length > MaxFileNameLength)
        {
            replaced = TruncateFileName(replaced);
        }

        return replaced;
    }

    private static string TruncateFileName(string fileName)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        string truncated = !string.IsNullOrEmpty(ext) && ext.Length < MaxFileNameLength
            ? stem[..Math.Min(stem.Length, MaxFileNameLength - ext.Length)] + ext
            : fileName[..MaxFileNameLength];

        truncated = truncated.TrimEnd(' ', '.');
        return string.IsNullOrEmpty(truncated) ? "session.log" : truncated;
    }

    private static string ReplaceInvalidChars(string input, bool allowDots)
    {
        var sb = new StringBuilder(input.Length);
        foreach (char ch in input)
        {
            bool isInvalid =
                ch < 0x20 ||
                ch == 0x7F ||
                ch is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' ||
                (!allowDots && ch == '.');

            sb.Append(isInvalid ? '_' : ch);
        }

        return sb.ToString();
    }

    private static void EnsurePathWithinDirectory(string outputDirectory, string fullFilePath)
    {
        string normalizedDir = outputDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!fullFilePath.StartsWith(normalizedDir, comparison))
        {
            throw new InvalidOperationException("Resolved session log path escaped the configured output directory.");
        }
    }
}
