using System.Globalization;

namespace OmniXterm.Core.Sessions.Yaml;

internal static class YamlScalarWriter
{
    public static void WriteNullableStringProp(TextWriter writer, string prefix, string? value)
    {
        writer.Write(prefix);
        if (value is null)
        {
            writer.WriteLine("null");
        }
        else
        {
            WriteDoubleQuoted(writer, value);
            writer.WriteLine();
        }
    }

    public static void WriteOptionalString(TextWriter writer, string indent, string key, string? value)
    {
        if (value is null)
        {
            return;
        }

        writer.Write(indent);
        writer.Write(key);
        writer.Write(": ");
        WriteDoubleQuoted(writer, value);
        writer.WriteLine();
    }

    public static void WriteOptionalBool(TextWriter writer, string indent, string key, bool? value)
    {
        if (value is null)
        {
            return;
        }

        writer.Write(indent);
        writer.Write(key);
        writer.Write(": ");
        writer.WriteLine(value.Value ? "true" : "false");
    }

    public static void WriteStringSequence(
        TextWriter writer,
        string indent,
        string key,
        IReadOnlyList<string> items)
    {
        writer.Write(indent);
        writer.Write(key);
        writer.Write(": [");
        for (int i = 0; i < items.Count; i++)
        {
            if (i > 0)
            {
                writer.Write(", ");
            }

            WriteDoubleQuoted(writer, items[i]);
        }

        writer.WriteLine("]");
    }

    public static void WriteStringMap(
        TextWriter writer,
        IReadOnlyDictionary<string, string> map,
        string indent)
    {
        foreach (KeyValuePair<string, string> pair in map)
        {
            writer.Write(indent);
            WriteMapKey(writer, pair.Key);
            writer.Write(": ");
            WriteDoubleQuoted(writer, pair.Value);
            writer.WriteLine();
        }
    }

    public static void WriteMapKey(TextWriter writer, string key)
    {
        if (IsSafePlainKey(key))
        {
            writer.Write(key);
        }
        else
        {
            WriteDoubleQuoted(writer, key);
        }
    }

    public static void WriteDoubleQuoted(TextWriter writer, string value)
    {
        writer.Write('"');
        for (int i = 0; i < value.Length; i++)
        {
            char ch = value[i];
            switch (ch)
            {
                case '\\': writer.Write(@"\\"); break;
                case '"': writer.Write("\\\""); break;
                case '\n': writer.Write(@"\n"); break;
                case '\r': writer.Write(@"\r"); break;
                case '\t': writer.Write(@"\t"); break;
                case '\0': writer.Write(@"\0"); break;
                default:
                    if (ch < ' ')
                    {
                        writer.Write(@"\u");
                        writer.Write(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        writer.Write(ch);
                    }
                    break;
            }
        }

        writer.Write('"');
    }

    private static bool IsSafePlainKey(string key)
    {
        if (key.Length == 0)
        {
            return false;
        }

        for (int i = 0; i < key.Length; i++)
        {
            char ch = key[i];
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '.'))
            {
                return false;
            }
        }

        return true;
    }
}
