using System.Globalization;
using System.Text;
using Org.BouncyCastle.Crypto.Parameters;

namespace OmniXterm.Protocols.Ssh.Keys;

internal sealed record PuttyPpkDocument(
    int Version,
    string Algorithm,
    string Encryption,
    string Comment,
    byte[] PublicBlob,
    byte[] PrivateBlob,
    PuttyArgon2Params? Argon2,
    byte[] PrivateMac);

internal static class PuttyPpkDocumentSerializer
{
    public const string HeaderV2 = "PuTTY-User-Key-File-2:";
    public const string HeaderV3 = "PuTTY-User-Key-File-3:";

    public static string Format(
        int version,
        string algorithm,
        string encryption,
        string comment,
        byte[] publicBlob,
        byte[] privateBlob,
        PuttyArgon2Params? argon2,
        byte[] mac)
    {
        List<string> pubLines = WrapBase64(publicBlob, 64);
        List<string> privLines = WrapBase64(privateBlob, 64);
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"PuTTY-User-Key-File-{version}: {algorithm}\n");
        sb.Append(CultureInfo.InvariantCulture, $"Encryption: {encryption}\n");
        sb.Append(CultureInfo.InvariantCulture, $"Comment: {comment}\n");
        sb.Append(CultureInfo.InvariantCulture, $"Public-Lines: {pubLines.Count}\n");
        foreach (string line in pubLines)
        {
            sb.Append(line).Append('\n');
        }

        if (version == 3 && argon2 is not null)
        {
            sb.Append("Key-Derivation: Argon2id\n");
            sb.Append(CultureInfo.InvariantCulture, $"Argon2-Memory: {argon2.MemoryKiB}\n");
            sb.Append(CultureInfo.InvariantCulture, $"Argon2-Passes: {argon2.Passes}\n");
            sb.Append(CultureInfo.InvariantCulture, $"Argon2-Parallelism: {argon2.Parallelism}\n");
            sb.Append(CultureInfo.InvariantCulture, $"Argon2-Salt: {Convert.ToHexStringLower(argon2.Salt)}\n");
        }

        sb.Append(CultureInfo.InvariantCulture, $"Private-Lines: {privLines.Count}\n");
        foreach (string line in privLines)
        {
            sb.Append(line).Append('\n');
        }

        sb.Append(CultureInfo.InvariantCulture, $"Private-MAC: {Convert.ToHexStringLower(mac)}\n");
        return sb.ToString();
    }

    public static PuttyPpkDocument Parse(string text)
    {
        SshKeyLimits.ValidatePrivateKeySize(Encoding.UTF8.GetByteCount(text));
        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (lines.Length > SshKeyLimits.MaxPpkLines)
        {
            throw new FormatException($"PuTTY PPK line count {lines.Length} exceeds maximum allowed limit {SshKeyLimits.MaxPpkLines}.");
        }
        int index = 0;
        while (index < lines.Length && string.IsNullOrWhiteSpace(lines[index]))
        {
            index++;
        }

        if (index >= lines.Length)
        {
            throw new FormatException("Empty PuTTY PPK input.");
        }

        string firstLine = lines[index++];
        int version = firstLine.StartsWith(HeaderV3, StringComparison.Ordinal) ? 3
            : firstLine.StartsWith(HeaderV2, StringComparison.Ordinal) ? 2
            : throw new FormatException("Unrecognized PuTTY PPK header.");

        string algorithm = ReadHeaderValue(firstLine);
        string encryption = ReadRequiredHeader(lines, ref index, "Encryption:");
        string comment = ReadRequiredHeader(lines, ref index, "Comment:");
        int pubLineCount = int.Parse(ReadRequiredHeader(lines, ref index, "Public-Lines:"), CultureInfo.InvariantCulture);
        byte[] publicBlob = ReadBase64Block(lines, ref index, pubLineCount);

        PuttyArgon2Params? argon2 = null;
        if (version == 3 && !string.Equals(encryption, "none", StringComparison.Ordinal))
        {
            argon2 = ReadArgon2Headers(lines, ref index);
        }

        int privLineCount = int.Parse(ReadRequiredHeader(lines, ref index, "Private-Lines:"), CultureInfo.InvariantCulture);
        byte[] privateBlob = ReadBase64Block(lines, ref index, privLineCount);
        string macHex = ReadRequiredHeader(lines, ref index, "Private-MAC:");
        byte[] macBytes = Convert.FromHexString(macHex);

        return new PuttyPpkDocument(version, algorithm, encryption, comment, publicBlob, privateBlob, argon2, macBytes);
    }

    private static PuttyArgon2Params ReadArgon2Headers(string[] lines, ref int index)
    {
        string kdf = ReadRequiredHeader(lines, ref index, "Key-Derivation:");
        int type = kdf switch
        {
            "Argon2id" => Argon2Parameters.Argon2id,
            "Argon2i" => Argon2Parameters.Argon2i,
            "Argon2d" => Argon2Parameters.Argon2d,
            _ => throw new NotSupportedException($"Unsupported PPK v3 KDF '{kdf}'."),
        };

        int memory = int.Parse(ReadRequiredHeader(lines, ref index, "Argon2-Memory:"), CultureInfo.InvariantCulture);
        int passes = int.Parse(ReadRequiredHeader(lines, ref index, "Argon2-Passes:"), CultureInfo.InvariantCulture);
        int parallelism = int.Parse(ReadRequiredHeader(lines, ref index, "Argon2-Parallelism:"), CultureInfo.InvariantCulture);
        byte[] salt = Convert.FromHexString(ReadRequiredHeader(lines, ref index, "Argon2-Salt:"));
        var argon2 = new PuttyArgon2Params(type, memory, passes, parallelism, salt);
        SshKeyLimits.ValidateArgon2Parameters(argon2);
        return argon2;
    }

    private static string ReadRequiredHeader(string[] lines, ref int index, string prefix)
    {
        if (index >= lines.Length || !lines[index].StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new FormatException($"Expected PuTTY PPK header '{prefix}'.");
        }

        return ReadHeaderValue(lines[index++]);
    }

    private static string ReadHeaderValue(string line)
    {
        int colon = line.IndexOf(':');
        return colon >= 0 ? line[(colon + 1)..].Trim() : string.Empty;
    }

    private static byte[] ReadBase64Block(string[] lines, ref int index, int lineCount)
    {
        if (lineCount is < 0 or > SshKeyLimits.MaxPpkLines || index + lineCount > lines.Length)
        {
            throw new FormatException("Invalid or truncated Base64 block in PuTTY PPK file.");
        }

        var sb = new StringBuilder(lineCount * 64);
        for (int i = 0; i < lineCount; i++)
        {
            sb.Append(lines[index++].Trim());
        }

        return Convert.FromBase64String(sb.ToString());
    }

    private static List<string> WrapBase64(byte[] data, int width)
    {
        string b64 = Convert.ToBase64String(data);
        var lines = new List<string>((b64.Length + width - 1) / width);
        for (int i = 0; i < b64.Length; i += width)
        {
            lines.Add(b64.Substring(i, Math.Min(width, b64.Length - i)));
        }

        return lines;
    }
}
