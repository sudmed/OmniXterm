using System.Globalization;
using System.Text;

namespace OmniXterm.Protocols.Local.Shells;

public static class WslDistributionParser
{
    public static IReadOnlyList<WslDistribution> Parse(ReadOnlySpan<byte> rawOutput)
    {
        if (rawOutput.IsEmpty)
        {
            return Array.Empty<WslDistribution>();
        }

        string text = DecodeOutput(rawOutput);
        return ParseText(text);
    }

    public static IReadOnlyList<WslDistribution> ParseText(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return Array.Empty<WslDistribution>();
        }

        var results = new List<WslDistribution>();
        string cleaned = output.Replace("\0", string.Empty, StringComparison.Ordinal);
        string[] lines = cleaned.Split('\n');

        foreach (string rawLine in lines)
        {
            if (TryParseLine(rawLine, out WslDistribution? distribution) && distribution is not null)
            {
                results.Add(distribution);
            }
        }

        return results;
    }

    internal static string DecodeOutput(ReadOnlySpan<byte> rawOutput)
    {
        string decoded;
        if (rawOutput.Length >= 2 && rawOutput[0] == 0xFF && rawOutput[1] == 0xFE)
        {
            decoded = Encoding.Unicode.GetString(rawOutput[2..]);
        }
        else if (rawOutput.Length >= 2 && rawOutput[0] == 0xFE && rawOutput[1] == 0xFF)
        {
            decoded = Encoding.BigEndianUnicode.GetString(rawOutput[2..]);
        }
        else if (rawOutput.Length >= 3 && rawOutput[0] == 0xEF && rawOutput[1] == 0xBB && rawOutput[2] == 0xBF)
        {
            decoded = Encoding.UTF8.GetString(rawOutput[3..]);
        }
        else if (LooksLikeUtf16Le(rawOutput))
        {
            decoded = Encoding.Unicode.GetString(rawOutput);
        }
        else
        {
            decoded = Encoding.UTF8.GetString(rawOutput);
        }

        return decoded.Replace("\0", string.Empty, StringComparison.Ordinal);
    }

    private static bool LooksLikeUtf16Le(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 2 || (bytes.Length & 1) != 0)
        {
            return false;
        }

        int sampleLimit = Math.Min(bytes.Length, 128);
        int oddZeros = 0;
        int evenNonZeros = 0;

        for (int i = 0; i + 1 < sampleLimit; i += 2)
        {
            if (bytes[i] != 0)
            {
                evenNonZeros++;
            }

            if (bytes[i + 1] == 0)
            {
                oddZeros++;
            }
        }

        return evenNonZeros > 0 && oddZeros > 0;
    }

    private static bool TryParseLine(string rawLine, out WslDistribution? distribution)
    {
        distribution = null;
        ReadOnlySpan<char> line = rawLine.AsSpan().Trim().Trim('\uFEFF').Trim();
        if (line.IsEmpty)
        {
            return false;
        }

        bool isDefault = false;
        if (line[0] == '*')
        {
            isDefault = true;
            line = line[1..].TrimStart();
        }

        if (!TrySplitLastToken(line, out ReadOnlySpan<char> beforeVersion, out ReadOnlySpan<char> versionToken))
        {
            return false;
        }

        if (!int.TryParse(versionToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out int version)
            || version <= 0)
        {
            return false;
        }

        if (!TrySplitLastToken(beforeVersion, out ReadOnlySpan<char> nameSpan, out ReadOnlySpan<char> stateSpan))
        {
            return false;
        }

        if (nameSpan.IsEmpty || stateSpan.IsEmpty)
        {
            return false;
        }

        distribution = new WslDistribution(
            nameSpan.ToString(),
            stateSpan.ToString(),
            version,
            isDefault);
        return true;
    }

    private static bool TrySplitLastToken(
        ReadOnlySpan<char> input,
        out ReadOnlySpan<char> prefix,
        out ReadOnlySpan<char> lastToken)
    {
        ReadOnlySpan<char> trimmed = input.TrimEnd();
        int idx = trimmed.Length - 1;
        while (idx >= 0 && !char.IsWhiteSpace(trimmed[idx]))
        {
            idx--;
        }

        if (idx < 0 || idx == trimmed.Length - 1)
        {
            prefix = ReadOnlySpan<char>.Empty;
            lastToken = ReadOnlySpan<char>.Empty;
            return false;
        }

        lastToken = trimmed[(idx + 1)..];
        prefix = trimmed[..idx].TrimEnd();
        return !prefix.IsEmpty && !lastToken.IsEmpty;
    }
}
