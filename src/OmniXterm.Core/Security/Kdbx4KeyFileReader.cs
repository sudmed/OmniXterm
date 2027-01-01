using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace OmniXterm.Core.Security;

internal static class Kdbx4KeyFileReader
{
    private const long MaxKeyFileBytes = 1024L * 1024;

    public static void ReadKeyFileHash(string keyFilePath, Span<byte> destination32)
    {
        var fileInfo = new FileInfo(keyFilePath);
        if (!fileInfo.Exists)
        {
            throw new FileNotFoundException("KeePass keyfile not found.", keyFilePath);
        }

        if (fileInfo.Length > MaxKeyFileBytes)
        {
            throw new InvalidDataException("KeePass keyfile exceeds maximum allowed size.");
        }

        var rawBytes = File.ReadAllBytes(keyFilePath);
        try
        {
            if (Kdbx4DpapiDetector.IsDpapiBlob(rawBytes))
            {
                throw Kdbx4DpapiDetector.CreateWindowsUserAccountException();
            }

            if (TryParseXmlKeyFile(rawBytes, destination32))
            {
                return;
            }

            if (rawBytes.Length == 32)
            {
                rawBytes.CopyTo(destination32);
                return;
            }

            if (TryDecodeHexKeyFile(rawBytes, destination32))
            {
                return;
            }

            SHA256.HashData(rawBytes, destination32);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(rawBytes);
        }
    }

    private static bool TryParseXmlKeyFile(byte[] rawBytes, Span<byte> destination32)
    {
        var text = Encoding.UTF8.GetString(rawBytes).TrimStart('\uFEFF').TrimStart();
        if (!text.StartsWith('<'))
        {
            return false;
        }

        using var stringReader = new StringReader(text);
        using var reader = XmlReader.Create(stringReader, CreateHardenedXmlSettings());
        var parsed = ReadXmlKeyElements(reader);
        return parsed.InKeyFile && !string.IsNullOrWhiteSpace(parsed.DataText) &&
               DecodeXmlKeyData(parsed.Version, parsed.DataText, parsed.DataHashAttr, destination32);
    }

    private static XmlReaderSettings CreateHardenedXmlSettings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = MaxKeyFileBytes,
        MaxCharactersFromEntities = 0,
    };

    private static (bool InKeyFile, string? Version, string? DataText, string? DataHashAttr) ReadXmlKeyElements(XmlReader reader)
    {
        string? version = null;
        string? dataText = null;
        string? dataHashAttr = null;
        var inKeyFile = false;
        var moveNext = true;

        while (!moveNext || reader.Read())
        {
            moveNext = true;
            if (reader.NodeType != XmlNodeType.Element)
            {
                continue;
            }

            if (reader.Name == "KeyFile")
            {
                inKeyFile = true;
            }
            else if (reader.Name is "WindowsUserAccount" or "ProtectedUserKey")
            {
                throw Kdbx4DpapiDetector.CreateWindowsUserAccountException();
            }
            else if (inKeyFile && reader.Name == "Version")
            {
                version = reader.ReadElementContentAsString().Trim();
                moveNext = false;
            }
            else if (inKeyFile && reader.Name == "Data")
            {
                dataHashAttr = reader.GetAttribute("Hash");
                dataText = reader.ReadElementContentAsString();
                moveNext = false;
            }
        }

        return (inKeyFile, version, dataText, dataHashAttr);
    }

    private static bool DecodeXmlKeyData(
        string? version,
        string dataText,
        string? hashAttr,
        Span<byte> destination32)
    {
        byte[]? decoded = null;
        try
        {
            if ((version is not null && version.StartsWith("2.", StringComparison.Ordinal)) ||
                !string.IsNullOrWhiteSpace(hashAttr))
            {
                var hex = string.Concat(dataText.Where(static c => !char.IsWhiteSpace(c)));
                decoded = Convert.FromHexString(hex);
                VerifyOptionalXmlKeyHash(decoded, hashAttr);
            }
            else
            {
                decoded = Convert.FromBase64String(dataText.Trim());
            }

            if (decoded.Length == 32)
            {
                decoded.CopyTo(destination32);
            }
            else
            {
                SHA256.HashData(decoded, destination32);
            }

            return true;
        }
        finally
        {
            if (decoded is not null)
            {
                CryptographicOperations.ZeroMemory(decoded);
            }
        }
    }

    private static void VerifyOptionalXmlKeyHash(byte[] keyBytes, string? hashAttr)
    {
        if (string.IsNullOrWhiteSpace(hashAttr))
        {
            return;
        }

        Span<byte> digest = stackalloc byte[32];
        try
        {
            SHA256.HashData(keyBytes, digest);
            var expected = Convert.FromHexString(hashAttr.Trim());
            if (expected.Length != 4 || !CryptographicOperations.FixedTimeEquals(digest[..4], expected))
            {
                throw new CryptographicException("KeePass XML keyfile hash verification failed.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(digest);
        }
    }

    private static bool TryDecodeHexKeyFile(ReadOnlySpan<byte> rawBytes, Span<byte> destination32)
    {
        if (rawBytes.Length != 64)
        {
            return false;
        }

        Span<char> chars = stackalloc char[64];
        byte[]? result = null;
        try
        {
            for (var i = 0; i < 64; i++)
            {
                var c = (char)rawBytes[i];
                if (!char.IsAsciiHexDigit(c))
                {
                    return false;
                }

                chars[i] = c;
            }

            result = Convert.FromHexString(chars);
            result.CopyTo(destination32);
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(chars));
            if (result is not null)
            {
                CryptographicOperations.ZeroMemory(result);
            }
        }
    }
}
