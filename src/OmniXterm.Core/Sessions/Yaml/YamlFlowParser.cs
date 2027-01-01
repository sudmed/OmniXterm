namespace OmniXterm.Core.Sessions.Yaml;

internal static class YamlFlowParser
{
    public static List<string> ParseFlowSequence(ReadOnlySpan<char> raw, StringPool? pool = null)
    {
        ReadOnlySpan<char> trimmed = raw.Trim();
        if (trimmed.Length < 2 || trimmed[0] != '[' || trimmed[^1] != ']')
        {
            throw new InvalidDataException("Invalid YAML flow sequence.");
        }

        ReadOnlySpan<char> inner = trimmed[1..^1].Trim();
        var items = new List<string>();
        if (inner.IsEmpty)
        {
            return items;
        }

        int pos = 0;
        while (pos < inner.Length)
        {
            int next = FindNextTopLevelSeparator(inner, pos, ',');
            ReadOnlySpan<char> token = (next < 0 ? inner[pos..] : inner[pos..next]).Trim();
            if (!token.IsEmpty)
            {
                items.Add(YamlScalarCodec.ParseString(token, pool));
            }

            if (next < 0)
            {
                break;
            }

            pos = next + 1;
        }

        return items;
    }

    public static Dictionary<string, string> ParseFlowMap(ReadOnlySpan<char> raw, StringPool? pool = null)
    {
        ReadOnlySpan<char> trimmed = raw.Trim();
        if (trimmed.Length < 2 || trimmed[0] != '{' || trimmed[^1] != '}')
        {
            throw new InvalidDataException("Invalid YAML flow mapping.");
        }

        ReadOnlySpan<char> inner = trimmed[1..^1].Trim();
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (inner.IsEmpty)
        {
            return map;
        }

        int pos = 0;
        while (pos < inner.Length)
        {
            int next = FindNextTopLevelSeparator(inner, pos, ',');
            ReadOnlySpan<char> entry = (next < 0 ? inner[pos..] : inner[pos..next]).Trim();
            if (!entry.IsEmpty && YamlScalarCodec.TrySplitKeyValue(entry, out ReadOnlySpan<char> k, out ReadOnlySpan<char> v))
            {
                string key = YamlScalarCodec.ParseString(k, pool);
                string val = YamlScalarCodec.ParseNullableString(v) ?? string.Empty;
                map[key] = val;
            }

            if (next < 0)
            {
                break;
            }

            pos = next + 1;
        }

        return map;
    }

    private static int FindNextTopLevelSeparator(ReadOnlySpan<char> span, int start, char separator)
    {
        bool inSingle = false;
        bool inDouble = false;
        bool escaped = false;

        for (int i = start; i < span.Length; i++)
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
            if (ch == separator) { return i; }
        }

        return -1;
    }
}
