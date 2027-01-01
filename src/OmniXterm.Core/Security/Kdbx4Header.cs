using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace OmniXterm.Core.Security;

internal enum KdbxCipherKind
{
    Aes256Cbc = 0,
    ChaCha20 = 1,
}

internal enum KdbxCompressionKind
{
    None = 0,
    GZip = 1,
}

internal sealed class Kdbx4Header
{
    private const uint KdbxSignature1 = 0x9AA2D903;
    private const uint KdbxSignature2 = 0xB54BFB67;
    private const int MaxHeaderFieldBytes = 16 * 1024 * 1024;

    private static readonly byte[] Aes256CipherUuid =
        [0x31, 0xC1, 0xF2, 0xE6, 0xBF, 0x71, 0x43, 0x50, 0xBE, 0x58, 0x05, 0x21, 0x6A, 0xFC, 0x5A, 0xFF];

    private static readonly byte[] ChaCha20CipherUuid =
        [0xD6, 0x03, 0x8A, 0x2B, 0x8B, 0x6F, 0x4C, 0xB5, 0xA5, 0x24, 0x33, 0x9A, 0x31, 0xDB, 0xB5, 0x9A];

    private Kdbx4Header(
        KdbxCipherKind cipher,
        KdbxCompressionKind compression,
        byte[] masterSeed,
        byte[] encryptionIv,
        Dictionary<string, object> kdfParameters,
        int rawHeaderLength,
        int payloadOffset)
    {
        Cipher = cipher;
        Compression = compression;
        MasterSeed = masterSeed;
        EncryptionIv = encryptionIv;
        KdfParameters = kdfParameters;
        RawHeaderLength = rawHeaderLength;
        PayloadOffset = payloadOffset;
    }

    public KdbxCipherKind Cipher { get; }
    public KdbxCompressionKind Compression { get; }
    public byte[] MasterSeed { get; }
    public byte[] EncryptionIv { get; }
    public Dictionary<string, object> KdfParameters { get; }
    public int RawHeaderLength { get; }
    public int PayloadOffset { get; }

    public static Kdbx4Header ParseAndVerifySha256(ReadOnlySpan<byte> fileBytes)
    {
        ValidateHeaderPreamble(fileBytes);

        var rawHeaderEnd = FindOuterHeaderEnd(fileBytes, 12);
        if (64 > fileBytes.Length - rawHeaderEnd)
        {
            throw new InvalidDataException("KDBX header hashes are missing.");
        }

        Span<byte> computedSha = stackalloc byte[32];
        SHA256.HashData(fileBytes[..rawHeaderEnd], computedSha);
        if (!CryptographicOperations.FixedTimeEquals(computedSha, fileBytes.Slice(rawHeaderEnd, 32)))
        {
            throw new CryptographicException("KDBX outer header SHA-256 verification failed.");
        }

        var state = new OuterHeaderParseState();
        ParseOuterFields(fileBytes, 12, ref state);
        return state.Build(rawHeaderEnd, rawHeaderEnd + 64);
    }

    private static void ValidateHeaderPreamble(ReadOnlySpan<byte> fileBytes)
    {
        if (fileBytes.Length < 12)
        {
            throw new InvalidDataException("KDBX file is truncated.");
        }

        var sig1 = BinaryPrimitives.ReadUInt32LittleEndian(fileBytes[..4]);
        var sig2 = BinaryPrimitives.ReadUInt32LittleEndian(fileBytes.Slice(4, 4));
        var version = BinaryPrimitives.ReadUInt32LittleEndian(fileBytes.Slice(8, 4));
        if (sig1 != KdbxSignature1 || sig2 != KdbxSignature2)
        {
            throw new InvalidDataException("Invalid KDBX signature.");
        }

        var majorVersion = version >> 16;
        var minorVersion = version & 0xFFFF;
        if (majorVersion == 3)
        {
            throw new NotSupportedException(
                $"KDBX {majorVersion}.{minorVersion} databases (KDBX 3.x) are not supported. Please upgrade the database to KDBX 4 format in KeePassXC.");
        }

        if (majorVersion != 4)
        {
            throw new NotSupportedException(
                $"Unsupported KDBX version {majorVersion}.{minorVersion}. Only KDBX 4.x databases are supported.");
        }

        if (fileBytes.Length < 12 + 64)
        {
            throw new InvalidDataException("KDBX file is truncated.");
        }
    }

    private static int FindOuterHeaderEnd(ReadOnlySpan<byte> fileBytes, int offset)
    {
        while (true)
        {
            if (5 > fileBytes.Length - offset)
            {
                throw new InvalidDataException("Truncated KDBX outer header field.");
            }

            var fieldId = fileBytes[offset];
            var length = BinaryPrimitives.ReadInt32LittleEndian(fileBytes.Slice(offset + 1, 4));
            offset += 5;
            if (length < 0 || length > MaxHeaderFieldBytes || length > fileBytes.Length - offset)
            {
                throw new InvalidDataException("Invalid KDBX outer header field length.");
            }

            offset += length;
            if (fieldId == 0)
            {
                return offset;
            }
        }
    }

    private static int ParseOuterFields(ReadOnlySpan<byte> fileBytes, int offset, ref OuterHeaderParseState state)
    {
        while (true)
        {
            if (5 > fileBytes.Length - offset)
            {
                throw new InvalidDataException("Truncated KDBX outer header field.");
            }

            var fieldId = fileBytes[offset];
            var length = BinaryPrimitives.ReadInt32LittleEndian(fileBytes.Slice(offset + 1, 4));
            offset += 5;
            if (length < 0 || length > MaxHeaderFieldBytes || length > fileBytes.Length - offset)
            {
                throw new InvalidDataException("Invalid KDBX outer header field length.");
            }

            var data = fileBytes.Slice(offset, length);
            offset += length;

            if (fieldId == 0)
            {
                return offset;
            }

            state.ApplyField(fieldId, data);
        }
    }

    internal static Dictionary<string, object> ParseVariantDictionary(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
        {
            throw new InvalidDataException("Truncated VariantDictionary.");
        }

        var version = BinaryPrimitives.ReadUInt16LittleEndian(data[..2]);
        if ((version >> 8) != 1)
        {
            throw new NotSupportedException("Unsupported VariantDictionary version.");
        }

        var dict = new Dictionary<string, object>(StringComparer.Ordinal);
        var offset = 2;
        while (offset < data.Length)
        {
            var type = data[offset++];
            if (type == 0)
            {
                break;
            }

            var name = ReadLengthPrefixedString(data, ref offset);
            var valueLen = ReadLength(data, ref offset, MaxHeaderFieldBytes);
            var valueBytes = data.Slice(offset, valueLen);
            offset += valueLen;
            dict[name] = DecodeVariantValue(type, valueBytes);
        }

        return dict;
    }

    private static string ReadLengthPrefixedString(ReadOnlySpan<byte> data, ref int offset)
    {
        var len = ReadLength(data, ref offset, 4096);
        var result = Encoding.UTF8.GetString(data.Slice(offset, len));
        offset += len;
        return result;
    }

    private static int ReadLength(ReadOnlySpan<byte> data, ref int offset, int maxLen)
    {
        if (4 > data.Length - offset)
        {
            throw new InvalidDataException("Truncated VariantDictionary length.");
        }

        var len = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset, 4));
        offset += 4;
        if (len < 0 || len > maxLen || len > data.Length - offset)
        {
            throw new InvalidDataException("Invalid VariantDictionary length.");
        }

        return len;
    }

    private static object DecodeVariantValue(byte type, ReadOnlySpan<byte> bytes) => type switch
    {
        0x04 when bytes.Length == 4 => BinaryPrimitives.ReadUInt32LittleEndian(bytes),
        0x05 when bytes.Length == 8 => BinaryPrimitives.ReadUInt64LittleEndian(bytes),
        0x08 when bytes.Length == 1 => bytes[0] != 0,
        0x0C when bytes.Length == 4 => BinaryPrimitives.ReadInt32LittleEndian(bytes),
        0x0D when bytes.Length == 8 => BinaryPrimitives.ReadInt64LittleEndian(bytes),
        0x18 => Encoding.UTF8.GetString(bytes),
        0x42 => bytes.ToArray(),
        _ => throw new InvalidDataException($"Unsupported VariantDictionary entry type 0x{type:X2}."),
    };

    private struct OuterHeaderParseState
    {
        private KdbxCipherKind? _cipher;
        private KdbxCompressionKind? _compression;
        private byte[]? _masterSeed;
        private byte[]? _encryptionIv;
        private Dictionary<string, object>? _kdfParameters;

        public void ApplyField(byte fieldId, ReadOnlySpan<byte> data)
        {
            switch (fieldId)
            {
                case 2:
                    _cipher = ParseCipher(data);
                    break;
                case 3:
                    if (data.Length != 4)
                    {
                        throw new InvalidDataException("Invalid KDBX compression flags.");
                    }

                    var comp = BinaryPrimitives.ReadUInt32LittleEndian(data);
                    _compression = comp switch
                    {
                        0 => KdbxCompressionKind.None,
                        1 => KdbxCompressionKind.GZip,
                        _ => throw new NotSupportedException($"Unsupported KDBX compression mode: {comp}."),
                    };
                    break;
                case 4:
                    _masterSeed = data.ToArray();
                    break;
                case 7:
                    _encryptionIv = data.ToArray();
                    break;
                case 11:
                    _kdfParameters = ParseVariantDictionary(data);
                    break;
                case 12:
                    if (!data.IsEmpty && Kdbx4DpapiDetector.IndicatesWindowsUserAccount(ParseVariantDictionary(data)))
                    {
                        throw Kdbx4DpapiDetector.CreateWindowsUserAccountException();
                    }

                    break;
                default:
                    break;
            }
        }

        public readonly Kdbx4Header Build(int rawHeaderLength, int payloadOffset)
        {
            if (_cipher is null || _compression is null || _masterSeed is null || _encryptionIv is null || _kdfParameters is null)
            {
                throw new InvalidDataException("Incomplete KDBX outer header.");
            }

            if (_masterSeed.Length != 32)
            {
                throw new InvalidDataException("Invalid KDBX MasterSeed length.");
            }

            var expectedIvLen = _cipher == KdbxCipherKind.Aes256Cbc ? 16 : 12;
            if (_encryptionIv.Length != expectedIvLen)
            {
                throw new InvalidDataException("Invalid KDBX EncryptionIV length.");
            }

            return new Kdbx4Header(_cipher.Value, _compression.Value, _masterSeed, _encryptionIv, _kdfParameters, rawHeaderLength, payloadOffset);
        }

        private static KdbxCipherKind ParseCipher(ReadOnlySpan<byte> uuid)
        {
            if (uuid.SequenceEqual(Aes256CipherUuid))
            {
                return KdbxCipherKind.Aes256Cbc;
            }

            if (uuid.SequenceEqual(ChaCha20CipherUuid))
            {
                return KdbxCipherKind.ChaCha20;
            }

            throw new NotSupportedException("Unsupported KDBX cipher UUID.");
        }
    }
}
