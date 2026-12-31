using System.Collections;
using System.Text;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Protocols.Local.ConPty;

internal static class ConPtyProcessConfig
{
    public static string BuildCommandLine(string executablePath, string? arguments)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new ArgumentException("Executable path must not be empty.", nameof(executablePath));
        }

        if (executablePath.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("Executable path must not contain NUL characters.", nameof(executablePath));
        }

        string trimmedExe = executablePath.Trim();
        string quotedExe = IsAlreadyQuoted(trimmedExe) ? trimmedExe : QuoteExecutablePath(trimmedExe);

        if (string.IsNullOrWhiteSpace(arguments))
        {
            return quotedExe;
        }

        if (arguments.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("Arguments must not contain NUL characters.", nameof(arguments));
        }

        return $"{quotedExe} {arguments.Trim()}";
    }

    public static string QuoteArgument(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (value.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("Argument must not contain NUL characters.", nameof(value));
        }

        if (value.Length > 0 && !NeedsQuoting(value))
        {
            return value;
        }

        return EscapeQuotedArgument(value);
    }

    private static string EscapeQuotedArgument(string value)
    {
        var sb = new StringBuilder(value.Length + 4);
        sb.Append('"');
        int pendingBackslashes = 0;

        foreach (char c in value)
        {
            if (c == '\\')
            {
                pendingBackslashes++;
            }
            else if (c == '"')
            {
                sb.Append('\\', (pendingBackslashes * 2) + 1);
                sb.Append('"');
                pendingBackslashes = 0;
            }
            else
            {
                if (pendingBackslashes > 0)
                {
                    sb.Append('\\', pendingBackslashes);
                    pendingBackslashes = 0;
                }

                sb.Append(c);
            }
        }

        if (pendingBackslashes > 0)
        {
            sb.Append('\\', pendingBackslashes * 2);
        }

        sb.Append('"');
        return sb.ToString();
    }

    public static char[] BuildEnvironmentBlock(
        PtyOptions options,
        IDictionary? inheritedEnvironment = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        IDictionary source = inheritedEnvironment ?? Environment.GetEnvironmentVariables();
        foreach (DictionaryEntry entry in source)
        {
            if (entry.Key is string key && entry.Value is string value && key.Length > 0)
            {
                env[key] = value;
            }
        }

        if (!string.IsNullOrWhiteSpace(options.Term))
        {
            ValidateEnvironmentValue(options.Term, nameof(options.Term));
            env["TERM"] = options.Term;
        }

        ApplyOverrides(env, options.EnvironmentVariables);
        return SerializeEnvironmentBlock(env);
    }

    public static char[] ToNullTerminatedBuffer(string value)
    {
        var buffer = new char[value.Length + 1];
        value.CopyTo(0, buffer, 0, value.Length);
        buffer[value.Length] = '\0';
        return buffer;
    }

    private static string QuoteExecutablePath(string path)
    {
        return NeedsQuoting(path) ? QuoteArgument(path) : path;
    }

    private static bool IsAlreadyQuoted(string value)
    {
        if (value.Length < 3 || value[0] != '"' || value[^1] != '"')
        {
            return false;
        }

        ReadOnlySpan<char> inner = value.AsSpan(1, value.Length - 2);
        if (inner.IsWhiteSpace() || inner.Contains('"'))
        {
            return false;
        }

        int trailingBackslashes = 0;
        for (int i = inner.Length - 1; i >= 0 && inner[i] == '\\'; i--)
        {
            trailingBackslashes++;
        }

        return (trailingBackslashes % 2) == 0;
    }

    private static bool NeedsQuoting(string value)
    {
        foreach (char c in value)
        {
            if (char.IsWhiteSpace(c) || c == '"')
            {
                return true;
            }
        }

        return false;
    }

    private static void ApplyOverrides(
        Dictionary<string, string> env,
        IReadOnlyDictionary<string, string>? overrides)
    {
        if (overrides is null)
        {
            return;
        }

        foreach (KeyValuePair<string, string> pair in overrides)
        {
            ValidateEnvironmentKey(pair.Key);
            ValidateEnvironmentValue(pair.Value, nameof(overrides));
            env[pair.Key] = pair.Value;
        }
    }

    private static void ValidateEnvironmentKey(string key)
    {
        if (string.IsNullOrEmpty(key)
            || key.Contains('=', StringComparison.Ordinal)
            || key.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException($"Invalid environment variable name '{key}'.", nameof(key));
        }
    }

    private static void ValidateEnvironmentValue(string value, string paramName)
    {
        ArgumentNullException.ThrowIfNull(value, paramName);

        if (value.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("Environment variable value must not contain NUL characters.", paramName);
        }
    }

    private static char[] SerializeEnvironmentBlock(Dictionary<string, string> env)
    {
        var sortedKeys = new List<string>(env.Keys);
        sortedKeys.Sort(StringComparer.OrdinalIgnoreCase);

        var sb = new StringBuilder();
        foreach (string key in sortedKeys)
        {
            sb.Append(key);
            sb.Append('=');
            sb.Append(env[key]);
            sb.Append('\0');
        }

        if (sb.Length == 0)
        {
            sb.Append('\0');
        }

        sb.Append('\0');
        var result = new char[sb.Length];
        sb.CopyTo(0, result, 0, sb.Length);
        return result;
    }
}
