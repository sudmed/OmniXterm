using System.Text;

namespace OmniXterm.Core.Sessions.Yaml;

internal static class YamlBlockScalarReader
{
    public static string Read(
        TextReader reader,
        int keyIndent,
        ReadOnlySpan<char> indicator,
        out string? pendingLine)
    {
        bool folded = indicator[0] == '>';
        var sb = new StringBuilder();
        int blockIndent = -1;
        pendingLine = null;

        while (reader.ReadLine() is string line)
        {
            ReadOnlySpan<char> span = line.AsSpan();
            if (span.IsWhiteSpace())
            {
                if (blockIndent >= 0)
                {
                    sb.Append('\n');
                }

                continue;
            }

            int indent = YamlScalarCodec.CountLeadingSpaces(span);
            if (indent <= keyIndent)
            {
                pendingLine = line;
                break;
            }

            blockIndent = blockIndent < 0 ? indent : Math.Min(blockIndent, indent);
            if (sb.Length > 0)
            {
                sb.Append(folded ? ' ' : '\n');
            }

            sb.Append(span[blockIndent..]);
        }

        return sb.ToString();
    }
}
