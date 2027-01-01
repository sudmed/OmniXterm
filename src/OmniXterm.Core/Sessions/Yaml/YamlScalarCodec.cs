using System.Globalization;
using System.Text;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Sessions.Yaml;

internal static class YamlScalarCodec
{
    public static int CountLeadingSpaces(ReadOnlySpan<char> line)
    {
        int count = 0;
        while (count < line.Length)
        {
            char ch = line[count];
            if (ch == ' ')
            {
                count++;
                continue;
            }

            if (ch == '\t')
            {
                throw new InvalidDataException("YAML indentation must use spaces, not tabs.");
            }

            break;
        }

        return count;
    }

    public static ReadOnlySpan<char> StripComment(ReadOnlySpan<char> span)
    {
        bool inSingle = false;
        bool inDouble = false;
        bool escaped = false;

        for (int i = 0; i < span.Length; i++)
        {
            char ch = span[i];
            if (inDouble)
            {
                if (escaped) { escaped = false; }
                else if (ch == '\\') { escaped = true; }
                else if (ch == '"') { inDouble = false; }
                continue;
            }

            if (inSingle)
            {
                if (ch == '\'')
                {
                    if (i + 1 < span.Length && span[i + 1] == '\'') { i++; }
                    else { inSingle = false; }
                }
                continue;
            }

            if (ch == '"') { inDouble = true; continue; }
            if (ch == '\'') { inSingle = true; continue; }

            if (ch == '#' && (i == 0 || char.IsWhiteSpace(span[i - 1])))
            {
                return span[..i].TrimEnd();
            }
        }

        return span.TrimEnd();
    }

    public static bool TrySplitKeyValue(
        ReadOnlySpan<char> content,
        out ReadOnlySpan<char> key,
        out ReadOnlySpan<char> value)
    {
        bool inSingle = false;
        bool inDouble = false;
        bool escaped = false;

        for (int i = 0; i < content.Length; i++)
        {
            char ch = content[i];
            if (inDouble)
            {
                if (escaped) { escaped = false; }
                else if (ch == '\\') { escaped = true; }
                else if (ch == '"') { inDouble = false; }
                continue;
            }

            if (inSingle)
            {
                if (ch == '\'')
                {
                    if (i + 1 < content.Length && content[i + 1] == '\'') { i++; }
                    else { inSingle = false; }
                }
                continue;
            }

            if (ch == '"') { inDouble = true; continue; }
            if (ch == '\'') { inSingle = true; continue; }

            if (ch == ':' && (i + 1 == content.Length || char.IsWhiteSpace(content[i + 1])))
            {
                key = content[..i].Trim();
                value = i + 1 < content.Length ? content[(i + 1)..].Trim() : ReadOnlySpan<char>.Empty;
                return !key.IsEmpty;
            }
        }

        key = default;
        value = default;
        return false;
    }

    public static string? ParseNullableString(ReadOnlySpan<char> raw, StringPool? pool = null)
    {
        ReadOnlySpan<char> trimmed = raw.Trim();
        if (trimmed.IsEmpty || IsNullLiteral(trimmed))
        {
            return null;
        }

        return ParseString(trimmed, pool);
    }

    public static string ParseString(ReadOnlySpan<char> raw, StringPool? pool = null)
    {
        ReadOnlySpan<char> trimmed = raw.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            string unescaped = UnescapeDoubleQuoted(trimmed[1..^1]);
            return pool is not null ? pool.Intern(unescaped) : unescaped;
        }

        if (trimmed.Length >= 2 && trimmed[0] == '\'' && trimmed[^1] == '\'')
        {
            string unescaped = UnescapeSingleQuoted(trimmed[1..^1]);
            return pool is not null ? pool.Intern(unescaped) : unescaped;
        }

        return pool is not null ? pool.Intern(trimmed) : trimmed.ToString();
    }

    public static bool ParseBool(ReadOnlySpan<char> raw)
    {
        ReadOnlySpan<char> span = TryUnwrapUnescapedSpan(raw, out string? unescaped);
        if (unescaped is not null)
        {
            if (bool.TryParse(unescaped, out bool parsedUnescaped))
            {
                return parsedUnescaped;
            }

            throw new InvalidDataException($"Invalid YAML boolean value '{unescaped}'.");
        }

        if (bool.TryParse(span, out bool parsed))
        {
            return parsed;
        }

        throw new InvalidDataException($"Invalid YAML boolean value '{span.ToString()}'.");
    }

    public static int ParseInt(ReadOnlySpan<char> raw)
    {
        ReadOnlySpan<char> span = TryUnwrapUnescapedSpan(raw, out string? unescaped);
        if (unescaped is not null)
        {
            if (int.TryParse(unescaped, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedUnescaped))
            {
                return parsedUnescaped;
            }

            throw new InvalidDataException($"Invalid YAML integer value '{unescaped}'.");
        }

        if (int.TryParse(span, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            return parsed;
        }

        throw new InvalidDataException($"Invalid YAML integer value '{span.ToString()}'.");
    }

    public static double ParseDouble(ReadOnlySpan<char> raw)
    {
        ReadOnlySpan<char> span = TryUnwrapUnescapedSpan(raw, out string? unescaped);
        if (unescaped is not null)
        {
            if (double.TryParse(unescaped, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedUnescaped) &&
                double.IsFinite(parsedUnescaped))
            {
                return parsedUnescaped;
            }

            throw new InvalidDataException($"Invalid YAML floating-point value '{unescaped}'.");
        }

        if (double.TryParse(span, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) &&
            double.IsFinite(parsed))
        {
            return parsed;
        }

        throw new InvalidDataException($"Invalid YAML floating-point value '{span.ToString()}'.");
    }

    private static ReadOnlySpan<char> TryUnwrapUnescapedSpan(ReadOnlySpan<char> raw, out string? unescaped)
    {
        ReadOnlySpan<char> trimmed = raw.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            ReadOnlySpan<char> inner = trimmed[1..^1];
            if (!inner.Contains('\\'))
            {
                unescaped = null;
                return inner;
            }

            unescaped = UnescapeDoubleQuoted(inner);
            return ReadOnlySpan<char>.Empty;
        }

        if (trimmed.Length >= 2 && trimmed[0] == '\'' && trimmed[^1] == '\'')
        {
            ReadOnlySpan<char> inner = trimmed[1..^1];
            if (!inner.Contains('\''))
            {
                unescaped = null;
                return inner;
            }

            unescaped = UnescapeSingleQuoted(inner);
            return ReadOnlySpan<char>.Empty;
        }

        unescaped = null;
        return trimmed;
    }

    public static ProtocolType ParseProtocol(ReadOnlySpan<char> raw)
    {
        ReadOnlySpan<char> inner = UnwrapSimpleQuotes(raw.Trim());
        if (Enum.TryParse(inner, ignoreCase: true, out ProtocolType protocol))
        {
            return protocol;
        }

        throw new InvalidDataException($"Unsupported protocol value '{inner.ToString()}'.");
    }

    public static List<string> ParseFlowSequence(ReadOnlySpan<char> raw, StringPool? pool = null) =>
        YamlFlowParser.ParseFlowSequence(raw, pool);

    public static Dictionary<string, string> ParseFlowMap(ReadOnlySpan<char> raw, StringPool? pool = null) =>
        YamlFlowParser.ParseFlowMap(raw, pool);

    private static bool IsNullLiteral(ReadOnlySpan<char> span) =>
        span.Equals("null", StringComparison.OrdinalIgnoreCase) ||
        span.Equals("~", StringComparison.Ordinal);

    private static ReadOnlySpan<char> UnwrapSimpleQuotes(ReadOnlySpan<char> span)
    {
        if (span.Length >= 2 &&
            ((span[0] == '"' && span[^1] == '"') || (span[0] == '\'' && span[^1] == '\'')))
        {
            return span[1..^1];
        }

        return span;
    }

    private static string UnescapeSingleQuoted(ReadOnlySpan<char> span)
    {
        if (!span.Contains('\''))
        {
            return span.ToString();
        }

        var sb = new StringBuilder(span.Length);
        for (int i = 0; i < span.Length; i++)
        {
            char ch = span[i];
            if (ch == '\'' && i + 1 < span.Length && span[i + 1] == '\'')
            {
                sb.Append('\'');
                i++;
            }
            else
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }

    private static string UnescapeDoubleQuoted(ReadOnlySpan<char> span)
    {
        if (!span.Contains('\\'))
        {
            return span.ToString();
        }

        var sb = new StringBuilder(span.Length);
        for (int i = 0; i < span.Length; i++)
        {
            char ch = span[i];
            if (ch != '\\' || i + 1 >= span.Length)
            {
                sb.Append(ch);
                continue;
            }

            char next = span[++i];
            switch (next)
            {
                case '\\': sb.Append('\\'); break;
                case '"': sb.Append('"'); break;
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case '0': sb.Append('\0'); break;
                case 'u' when i + 4 < span.Length:
                    if (int.TryParse(span.Slice(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                    {
                        sb.Append((char)code);
                        i += 4;
                    }
                    else
                    {
                        sb.Append('u');
                    }
                    break;
                default:
                    sb.Append(next);
                    break;
            }
        }

        return sb.ToString();
    }
}
