using System.Text;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Terminal.Core.Parsing;

public static class OscPayloadSanitizer
{
    public const int MaxTitleLength = 256;
    public const int MaxHyperlinkUriLength = 2048;
    public const int MaxHyperlinkIdLength = 128;

    public static string SanitizeTitle(string? rawTitle)
    {
        if (string.IsNullOrEmpty(rawTitle))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(Math.Min(rawTitle.Length, MaxTitleLength));
        foreach (Rune rune in rawTitle.EnumerateRunes())
        {
            if (IsDisallowedDisplayRune(rune.Value))
            {
                continue;
            }

            if (sb.Length + rune.Utf16SequenceLength > MaxTitleLength)
            {
                break;
            }

            sb.Append(rune.ToString());
        }

        return sb.ToString().Trim();
    }

    public static bool TrySanitizeHyperlinkUri(string? rawUri, out string sanitizedUri)
    {
        sanitizedUri = string.Empty;
        if (string.IsNullOrWhiteSpace(rawUri) || rawUri.Length > MaxHyperlinkUriLength)
        {
            return false;
        }

        if (rawUri.StartsWith(@"\\", StringComparison.Ordinal) || ContainsDisallowedUriChar(rawUri))
        {
            return false;
        }

        if (!Uri.TryCreate(rawUri, UriKind.Absolute, out Uri? parsed))
        {
            return false;
        }

        string scheme = parsed.Scheme;
        if (scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
            scheme.Equals("http", StringComparison.OrdinalIgnoreCase))
        {
            if (parsed.IsFile || parsed.IsUnc || string.IsNullOrWhiteSpace(parsed.Host))
            {
                return false;
            }

            sanitizedUri = rawUri;
            return true;
        }

        if (scheme.Equals("mailto", StringComparison.OrdinalIgnoreCase))
        {
            if (rawUri.Length <= "mailto:".Length ||
                string.IsNullOrWhiteSpace(rawUri["mailto:".Length..]))
            {
                return false;
            }

            sanitizedUri = rawUri;
            return true;
        }

        return false;
    }

    public static string? SanitizeHyperlinkId(string? rawId)
    {
        if (string.IsNullOrWhiteSpace(rawId))
        {
            return null;
        }

        var sb = new StringBuilder(Math.Min(rawId.Length, MaxHyperlinkIdLength));
        foreach (Rune rune in rawId.EnumerateRunes())
        {
            if (IsDisallowedDisplayRune(rune.Value))
            {
                continue;
            }

            if (sb.Length + rune.Utf16SequenceLength > MaxHyperlinkIdLength)
            {
                break;
            }

            sb.Append(rune.ToString());
        }

        return sb.Length == 0 ? null : sb.ToString();
    }

    public static bool TryParseSemanticMarker(
        int oscCommand,
        ReadOnlySpan<byte> data,
        out SemanticPromptMarker marker)
    {
        marker = default;
        if (oscCommand is not (133 or 633) || data.IsEmpty)
        {
            return false;
        }

        byte code = data[0];
        if (data.Length > 1 && data[1] != (byte)';')
        {
            return false;
        }

        switch (code)
        {
            case (byte)'A':
                marker = new SemanticPromptMarker(SemanticPromptMarkerKind.PromptStart);
                return true;
            case (byte)'B':
                marker = new SemanticPromptMarker(SemanticPromptMarkerKind.CommandStart);
                return true;
            case (byte)'C':
                marker = new SemanticPromptMarker(SemanticPromptMarkerKind.CommandOutputStart);
                return true;
            case (byte)'D':
                int? exitCode = data.Length > 2 ? TryParseExitCode(data[2..]) : null;
                marker = new SemanticPromptMarker(SemanticPromptMarkerKind.CommandFinished, exitCode);
                return true;
            default:
                return false;
        }
    }

    private static int? TryParseExitCode(ReadOnlySpan<byte> remainder)
    {
        int semi = remainder.IndexOf((byte)';');
        ReadOnlySpan<byte> firstToken = semi >= 0 ? remainder[..semi] : remainder;
        if (firstToken.IsEmpty)
        {
            return null;
        }

        if (firstToken.StartsWith("err="u8))
        {
            firstToken = firstToken[4..];
        }

        return TryParseSignedInt(firstToken, out int value) ? value : null;
    }

    private static bool TryParseSignedInt(ReadOnlySpan<byte> span, out int value)
    {
        value = 0;
        if (span.IsEmpty || span.Length > 11)
        {
            return false;
        }

        int i = 0;
        bool negative = false;
        if (span[0] == (byte)'-')
        {
            negative = true;
            i = 1;
            if (span.Length == 1)
            {
                return false;
            }
        }

        long acc = 0;
        for (; i < span.Length; i++)
        {
            uint digit = (uint)(span[i] - '0');
            if (digit > 9)
            {
                return false;
            }

            acc = (acc * 10) + digit;
            if (acc > int.MaxValue)
            {
                return false;
            }
        }

        value = negative ? (int)-acc : (int)acc;
        return true;
    }

    private static bool ContainsDisallowedUriChar(string rawUri)
    {
        foreach (Rune rune in rawUri.EnumerateRunes())
        {
            if (IsDisallowedDisplayRune(rune.Value) || Rune.IsWhiteSpace(rune))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDisallowedDisplayRune(int value)
    {
        if (value <= 0x1F || value == 0x7F || (value >= 0x80 && value <= 0x9F))
        {
            return true;
        }

        return value is 0x061C
            or 0x200E
            or 0x200F
            or (>= 0x202A and <= 0x202E)
            or (>= 0x2066 and <= 0x2069)
            or 0xFEFF;
    }
}
