using System.Text;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Import;

internal static class ImportEncodingHelper
{
    public const long MaxImportBytes = 32L * 1024 * 1024;

    public static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    public static readonly UnicodeEncoding StrictUtf16Le = new(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true);
    public static readonly UnicodeEncoding StrictUtf16Be = new(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true);

    static ImportEncodingHelper()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static Encoding GetCp1251() => Encoding.GetEncoding(1251);

    public static async Task<byte[]> ReadAllBytesBoundedAsync(
        Stream input,
        long maxBytes = MaxImportBytes,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);

        if (input.CanSeek && input.Length > maxBytes)
        {
            throw new InvalidDataException($"Import input exceeds maximum allowed size of {maxBytes} bytes.");
        }

        using var ms = new MemoryStream();
        byte[] buffer = new byte[16_384];
        long total = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                throw new InvalidDataException($"Import input exceeds maximum allowed size of {maxBytes} bytes.");
            }

            ms.Write(buffer, 0, read);
        }

        return ms.ToArray();
    }

    public static string DecodePuttyRegText(byte[] bytes, out Encoding detectedEncoding)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            detectedEncoding = StrictUtf16Le;
            return StrictUtf16Le.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            detectedEncoding = StrictUtf16Be;
            return StrictUtf16Be.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            detectedEncoding = StrictUtf8;
            return DecodeStrictUtf8OrThrow(bytes.AsSpan(3));
        }

        if (StartsWithAsciiHeader(bytes, "REGEDIT4"u8))
        {
            try
            {
                detectedEncoding = StrictUtf8;
                return StrictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                Encoding cp1251 = GetCp1251();
                detectedEncoding = cp1251;
                return cp1251.GetString(bytes);
            }
        }

        detectedEncoding = StrictUtf8;
        return DecodeStrictUtf8OrThrow(bytes);
    }

    public static string DecodeTextAuto(byte[] bytes, out Encoding detectedEncoding)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            detectedEncoding = StrictUtf16Le;
            return StrictUtf16Le.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            detectedEncoding = StrictUtf16Be;
            return StrictUtf16Be.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            detectedEncoding = StrictUtf8;
            return StrictUtf8.GetString(bytes, 3, bytes.Length - 3);
        }

        try
        {
            detectedEncoding = StrictUtf8;
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            Encoding cp1251 = GetCp1251();
            detectedEncoding = cp1251;
            return cp1251.GetString(bytes);
        }
    }

    public static string DecodePuttyPercentName(string encoded, Encoding fallbackEncoding)
    {
        ArgumentNullException.ThrowIfNull(encoded);
        ArgumentNullException.ThrowIfNull(fallbackEncoding);

        if (!encoded.Contains('%', StringComparison.Ordinal))
        {
            return encoded;
        }

        var result = new StringBuilder(encoded.Length);
        var pendingBytes = new List<byte>(encoded.Length);

        int i = 0;
        while (i < encoded.Length)
        {
            char c = encoded[i];
            if (c == '%' &&
                i + 2 < encoded.Length &&
                TryParseHexByte(encoded[i + 1], encoded[i + 2], out byte decodedByte))
            {
                pendingBytes.Add(decodedByte);
                i += 3;
                continue;
            }

            if (c < 0x80)
            {
                pendingBytes.Add((byte)c);
                i++;
                continue;
            }

            FlushPendingBytes(pendingBytes, fallbackEncoding, result);
            result.Append(c);
            i++;
        }

        FlushPendingBytes(pendingBytes, fallbackEncoding, result);
        return result.ToString();
    }

    public static int GetDefaultPort(ProtocolType protocol) => ImportFieldHelpers.GetDefaultPort(protocol);

    public static bool TryParsePort(string? raw, out int port) => ImportFieldHelpers.TryParsePort(raw, out port);

    public static bool TryParseProtocol(string? raw, out ProtocolType protocol) =>
        ImportFieldHelpers.TryParseProtocol(raw, out protocol);

    public static bool IsSecretFieldName(string name) => ImportFieldHelpers.IsSecretFieldName(name);

    public static bool IsAutoCommandFieldName(string name) => ImportFieldHelpers.IsAutoCommandFieldName(name);

    public static (string Host, int? Port) SplitHostPort(string rawAddress) =>
        ImportFieldHelpers.SplitHostPort(rawAddress);

    private static string DecodeStrictUtf8OrThrow(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException("Invalid UTF-8 byte sequence in PuTTY .reg input.", ex);
        }
    }

    private static bool StartsWithAsciiHeader(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> asciiHeader)
    {
        int i = 0;
        while (i < bytes.Length && bytes[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        {
            i++;
        }

        if (bytes.Length - i < asciiHeader.Length)
        {
            return false;
        }

        for (int j = 0; j < asciiHeader.Length; j++)
        {
            byte actual = bytes[i + j];
            byte expected = asciiHeader[j];
            if (actual != expected &&
                !(actual is >= (byte)'a' and <= (byte)'z' && actual - 32 == expected))
            {
                return false;
            }
        }

        return true;
    }

    private static void FlushPendingBytes(List<byte> pending, Encoding fallbackEncoding, StringBuilder target)
    {
        if (pending.Count == 0)
        {
            return;
        }

        byte[] buffer = pending.ToArray();
        pending.Clear();

        try
        {
            target.Append(StrictUtf8.GetString(buffer));
        }
        catch (DecoderFallbackException)
        {
            target.Append(fallbackEncoding.GetString(buffer));
        }
    }

    private static bool TryParseHexByte(char hi, char lo, out byte value)
    {
        int h = HexValue(hi);
        int l = HexValue(lo);
        if (h < 0 || l < 0)
        {
            value = 0;
            return false;
        }

        value = (byte)((h << 4) | l);
        return true;
    }

    private static int HexValue(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => -1,
    };
}
