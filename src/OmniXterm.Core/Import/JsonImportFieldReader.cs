using System.Text.Json;

namespace OmniXterm.Core.Import;

internal static class JsonImportFieldReader
{
    public static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    public static string? GetString(JsonElement obj, params string[] names)
    {
        foreach (string name in names)
        {
            if (TryGetPropertyIgnoreCase(obj, name, out JsonElement val) &&
                val.ValueKind == JsonValueKind.String)
            {
                string? text = val.GetString()?.Trim();
                if (!string.IsNullOrEmpty(text))
                {
                    return text;
                }
            }
        }

        return null;
    }

    public static int? GetInt(JsonElement obj, string name)
    {
        if (!TryGetPropertyIgnoreCase(obj, name, out JsonElement val))
        {
            return null;
        }

        if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out int num))
        {
            return num;
        }

        if (val.ValueKind == JsonValueKind.String &&
            ImportEncodingHelper.TryParsePort(val.GetString(), out int parsed))
        {
            return parsed;
        }

        return null;
    }

    public static bool GetBool(JsonElement obj, params string[] names)
    {
        foreach (string name in names)
        {
            if (!TryGetPropertyIgnoreCase(obj, name, out JsonElement val))
            {
                continue;
            }

            if (val.ValueKind == JsonValueKind.True)
            {
                return true;
            }

            if (val.ValueKind == JsonValueKind.String &&
                bool.TryParse(val.GetString(), out bool parsed))
            {
                return parsed;
            }
        }

        return false;
    }

    public static IReadOnlyList<string>? ParseTags(JsonElement obj)
    {
        if (!TryGetPropertyIgnoreCase(obj, "tags", out JsonElement val))
        {
            return null;
        }

        if (val.ValueKind == JsonValueKind.Array)
        {
            var tags = new List<string>();
            foreach (JsonElement item in val.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    string? tag = item.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(tag))
                    {
                        tags.Add(tag);
                    }
                }
            }

            return tags.Count > 0 ? tags : null;
        }

        if (val.ValueKind == JsonValueKind.String)
        {
            string? raw = val.GetString();
            if (!string.IsNullOrWhiteSpace(raw))
            {
                string[] parts = raw.Split([';', '|', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                return parts.Length > 0 ? parts : null;
            }
        }

        return null;
    }
}
