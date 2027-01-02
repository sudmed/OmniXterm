using System.Text;

namespace OmniXterm.Protocols.Ssh.Sftp;

public static class Osc7PathDecoder
{
    private const int MaxPayloadLength = 4096;

    public static bool TryDecodePosixPath(string? rawPayload, out string posixPath)
    {
        posixPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPayload) || rawPayload.Length > MaxPayloadLength)
        {
            return false;
        }

        string trimmed = rawPayload.Trim();
        if (trimmed.IndexOf('\0') >= 0)
        {
            return false;
        }

        if (trimmed.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            return TryDecodeFileUri(trimmed, out posixPath);
        }

        if (trimmed.StartsWith('/'))
        {
            return TryNormalizePosixPath(trimmed, out posixPath);
        }

        return false;
    }

    public static bool TryExtractPassivePromptPath(
        string? terminalLine,
        string? homeDirectory,
        out string posixPath)
    {
        posixPath = string.Empty;
        if (string.IsNullOrWhiteSpace(terminalLine) || terminalLine.Length > 512)
        {
            return false;
        }

        string trimmed = terminalLine.TrimEnd();
        int promptEnd = FindPromptMarkerIndex(trimmed);
        if (promptEnd <= 0)
        {
            return false;
        }

        string beforePrompt = trimmed[..promptEnd].TrimEnd();
        int colonIndex = beforePrompt.LastIndexOf(':');
        if (colonIndex < 0 || colonIndex + 1 >= beforePrompt.Length)
        {
            return false;
        }

        string candidate = beforePrompt[(colonIndex + 1)..].Trim();
        return TryResolvePromptCandidate(candidate, homeDirectory, out posixPath);
    }

    private static bool TryDecodeFileUri(string uriText, out string posixPath)
    {
        posixPath = string.Empty;
        string afterScheme = uriText["file://".Length..];
        int slashIndex = afterScheme.IndexOf('/');
        if (slashIndex < 0)
        {
            return false;
        }

        string rawPath = StripQueryAndFragment(afterScheme[slashIndex..]);
        if (!TryPercentDecodeUtf8(rawPath, out string decoded))
        {
            return false;
        }

        if (IsWindowsDrivePath(decoded))
        {
            return false;
        }

        return TryNormalizePosixPath(decoded, out posixPath);
    }

    private static string StripQueryAndFragment(string path)
    {
        int queryIdx = path.IndexOf('?');
        int hashIdx = path.IndexOf('#');
        int cut = queryIdx >= 0 && hashIdx >= 0
            ? Math.Min(queryIdx, hashIdx)
            : Math.Max(queryIdx, hashIdx);
        return cut >= 0 ? path[..cut] : path;
    }

    private static bool TryPercentDecodeUtf8(string input, out string decoded)
    {
        decoded = string.Empty;
        if (input.IndexOf('%') < 0)
        {
            decoded = input;
            return true;
        }

        var bytes = new List<byte>(input.Length);
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (c == '%')
            {
                if (i + 2 >= input.Length
                    || !TryHexValue(input[i + 1], out int hi)
                    || !TryHexValue(input[i + 2], out int lo))
                {
                    return false;
                }

                byte value = (byte)((hi << 4) | lo);
                if (value == 0)
                {
                    return false;
                }

                bytes.Add(value);
                i += 2;
            }
            else if (c <= 0x7F)
            {
                bytes.Add((byte)c);
            }
            else
            {
                bytes.AddRange(Encoding.UTF8.GetBytes([c]));
            }
        }

        decoded = Encoding.UTF8.GetString(bytes.ToArray());
        return true;
    }

    private static bool TryHexValue(char c, out int value)
    {
        if (c is >= '0' and <= '9') { value = c - '0'; return true; }
        if (c is >= 'a' and <= 'f') { value = c - 'a' + 10; return true; }
        if (c is >= 'A' and <= 'F') { value = c - 'A' + 10; return true; }
        value = 0;
        return false;
    }

    private static bool IsWindowsDrivePath(string path) =>
        path.Length >= 3
        && path[0] == '/'
        && char.IsAsciiLetter(path[1])
        && path[2] == ':';

    private static bool TryNormalizePosixPath(string path, out string posixPath)
    {
        posixPath = string.Empty;
        if (string.IsNullOrWhiteSpace(path) || !path.StartsWith('/'))
        {
            return false;
        }

        foreach (char c in path)
        {
            if (c < 0x20 || c == 0x7F)
            {
                return false;
            }
        }

        posixPath = RemotePathHelper.NormalizeRemotePath(path);
        return posixPath.StartsWith('/');
    }

    private static int FindPromptMarkerIndex(string trimmed)
    {
        if (trimmed.Length == 0)
        {
            return -1;
        }

        char last = trimmed[^1];
        return last is '$' or '#' or '%' ? trimmed.Length - 1 : -1;
    }

    private static bool TryResolvePromptCandidate(
        string candidate,
        string? homeDirectory,
        out string posixPath)
    {
        posixPath = string.Empty;
        if (string.IsNullOrWhiteSpace(candidate) || candidate.Contains(' ', StringComparison.Ordinal))
        {
            return false;
        }

        if (candidate == "~" || candidate.StartsWith("~/", StringComparison.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(homeDirectory) || !homeDirectory.StartsWith('/'))
            {
                return false;
            }

            string expanded = candidate == "~"
                ? homeDirectory
                : RemotePathHelper.CombineRemotePath(homeDirectory, candidate[2..]);
            return TryNormalizePosixPath(expanded, out posixPath);
        }

        return TryNormalizePosixPath(candidate, out posixPath);
    }
}
