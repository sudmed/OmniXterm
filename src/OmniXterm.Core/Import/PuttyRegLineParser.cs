using System.Globalization;
using System.Text;

namespace OmniXterm.Core.Import;

internal static class PuttyRegLineParser
{
    public static string ReadContinuedLine(string initial, StringReader reader, ref int lineNumber)
    {
        if (!initial.EndsWith('\\'))
        {
            return initial;
        }

        var sb = new StringBuilder(initial[..^1]);
        string? next;
        while ((next = reader.ReadLine()) is not null)
        {
            lineNumber++;
            string trimmed = next.TrimStart();
            if (trimmed.EndsWith('\\'))
            {
                sb.Append(trimmed[..^1]);
            }
            else
            {
                sb.Append(trimmed);
                break;
            }
        }

        return sb.ToString();
    }

    public static bool TryParseRegistryValue(string line, out string key, out string value)
    {
        key = string.Empty;
        value = string.Empty;
        if (!line.StartsWith('"'))
        {
            return false;
        }

        int keyEnd = FindUnescapedQuote(line, 1);
        if (keyEnd < 0 || keyEnd + 1 >= line.Length)
        {
            return false;
        }

        int eq = line.IndexOf('=', keyEnd + 1);
        if (eq < 0)
        {
            return false;
        }

        key = UnescapeRegString(line[1..keyEnd]);
        string rawVal = line[(eq + 1)..].Trim();

        if (rawVal.StartsWith('"') && rawVal.EndsWith('"') && rawVal.Length >= 2)
        {
            value = UnescapeRegString(rawVal[1..^1]);
            return true;
        }

        if (rawVal.StartsWith("dword:", StringComparison.OrdinalIgnoreCase))
        {
            string hex = rawVal["dword:".Length..].Trim();
            if (uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint dword))
            {
                value = dword.ToString(CultureInfo.InvariantCulture);
                return true;
            }
        }

        return false;
    }

    private static int FindUnescapedQuote(string text, int startIndex)
    {
        for (int i = startIndex; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                i++;
                continue;
            }

            if (text[i] == '"')
            {
                return i;
            }
        }

        return -1;
    }

    private static string UnescapeRegString(string value) =>
        value.Replace(@"\\", @"\", StringComparison.Ordinal)
             .Replace("\\\"", "\"", StringComparison.Ordinal);
}
