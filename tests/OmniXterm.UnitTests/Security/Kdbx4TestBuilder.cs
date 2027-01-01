using System.Buffers.Binary;
using System.IO.Compression;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using OmniXterm.Core.Security;

namespace OmniXterm.UnitTests.Security;

internal enum TestKdfKind { Argon2id = 0, Argon2d = 1, AesKdf = 2 }

internal sealed record TestKdbxEntry(
    string GroupName,
    string UuidBase64,
    string Title,
    string Username,
    string Password,
    string? HistoryPassword = null);

internal static class Kdbx4TestBuilder
{
    private static readonly byte[] AesCipherUuid =
        [0x31, 0xC1, 0xF2, 0xE6, 0xBF, 0x71, 0x43, 0x50, 0xBE, 0x58, 0x05, 0x21, 0x6A, 0xFC, 0x5A, 0xFF];

    private static readonly byte[] ChaChaCipherUuid =
        [0xD6, 0x03, 0x8A, 0x2B, 0x8B, 0x6F, 0x4C, 0xB5, 0xA5, 0x24, 0x33, 0x9A, 0x31, 0xDB, 0xB5, 0x9A];

    private static readonly byte[] Argon2dUuid =
        [0xEF, 0x63, 0x6D, 0xDF, 0x8C, 0x29, 0x44, 0x4B, 0x91, 0xF7, 0xA9, 0xA4, 0x03, 0xE3, 0x0A, 0x0C];

    private static readonly byte[] Argon2idUuid =
        [0x9E, 0x29, 0x8B, 0x19, 0x56, 0xDB, 0x47, 0x73, 0xB2, 0x3D, 0xFC, 0x3E, 0xC6, 0xF0, 0xA1, 0xE6];

    private static readonly byte[] AesKdfUuid =
        [0xC9, 0xD9, 0xF3, 0x9A, 0x62, 0x8A, 0x44, 0x60, 0xBF, 0x74, 0x0D, 0x08, 0xC1, 0x8A, 0x4F, 0xEA];

    public static byte[] BuildDatabase(
        string? password,
        string? keyFilePath,
        IReadOnlyList<TestKdbxEntry> entries,
        TestKdfKind kdfKind = TestKdfKind.Argon2id,
        KdbxCipherKind cipherKind = KdbxCipherKind.Aes256Cbc,
        KdbxCompressionKind compressionKind = KdbxCompressionKind.GZip,
        KdbxInnerStreamKind innerStreamKind = KdbxInnerStreamKind.ChaCha20,
        ulong kdfMemoryBytes = 32 * 1024,
        ulong kdfIterations = 1,
        uint kdfParallelism = 1,
        ulong aesRounds = 10,
        string? customXmlOverride = null,
        bool skipKdfComputation = false,
        IReadOnlyDictionary<string, string>? publicCustomData = null)
    {
        var masterSeed = RandomNumberGenerator.GetBytes(32);
        var encryptionIv = RandomNumberGenerator.GetBytes(cipherKind == KdbxCipherKind.Aes256Cbc ? 16 : 12);
        var kdfSalt = RandomNumberGenerator.GetBytes(32);
        var innerKey = RandomNumberGenerator.GetBytes(64);

        var kdfBytes = BuildKdfVariantDict(kdfKind, kdfSalt, kdfMemoryBytes, kdfIterations, kdfParallelism, aesRounds);
        var customBytes = publicCustomData is null ? null : BuildStringVariantDict(publicCustomData);
        var outerHeader = BuildOuterHeader(cipherKind, compressionKind, masterSeed, encryptionIv, kdfBytes, customBytes);

        Span<byte> masterKey = stackalloc byte[32];
        Span<byte> hmacKey64 = stackalloc byte[64];
        DeriveKeys(password, keyFilePath, kdfKind, kdfSalt, kdfMemoryBytes, kdfIterations, kdfParallelism, aesRounds, skipKdfComputation, masterSeed, masterKey, hmacKey64);

        var headerSha = SHA256.HashData(outerHeader);
        var headerHmac = ComputeHeaderHmac(outerHeader, hmacKey64);

        var xmlBytes = customXmlOverride is not null
            ? Encoding.UTF8.GetBytes(customXmlOverride)
            : BuildXml(entries, innerStreamKind, innerKey);
        var innerStream = BuildInnerStream(innerStreamKind, innerKey, xmlBytes);
        var payloadBytes = compressionKind == KdbxCompressionKind.GZip ? CompressGZip(innerStream) : innerStream;
        var encrypted = EncryptPayload(cipherKind, masterKey, encryptionIv, payloadBytes);
        var hmacBlocks = BuildHmacBlocks(encrypted, hmacKey64);

        using var ms = new MemoryStream();
        ms.Write(outerHeader);
        ms.Write(headerSha);
        ms.Write(headerHmac);
        ms.Write(hmacBlocks);
        return ms.ToArray();
    }

    private static byte[] BuildOuterHeader(
        KdbxCipherKind cipher,
        KdbxCompressionKind compression,
        byte[] masterSeed,
        byte[] iv,
        byte[] kdfBytes,
        byte[]? publicCustomData)
    {
        using var ms = new MemoryStream();
        WriteUInt32(ms, 0x9AA2D903);
        WriteUInt32(ms, 0xB54BFB67);
        WriteUInt32(ms, 0x00040000);

        WriteTlv(ms, 2, cipher == KdbxCipherKind.Aes256Cbc ? AesCipherUuid : ChaChaCipherUuid);
        Span<byte> compBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(compBytes, (uint)compression);
        WriteTlv(ms, 3, compBytes);
        WriteTlv(ms, 4, masterSeed);
        WriteTlv(ms, 7, iv);
        WriteTlv(ms, 11, kdfBytes);
        if (publicCustomData is not null)
        {
            WriteTlv(ms, 12, publicCustomData);
        }

        WriteTlv(ms, 0, []);
        return ms.ToArray();
    }

    private static byte[] BuildStringVariantDict(IReadOnlyDictionary<string, string> values)
    {
        using var ms = new MemoryStream();
        Span<byte> ver = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(ver, 0x0100);
        ms.Write(ver);
        foreach (var (k, v) in values)
        {
            WriteVariant(ms, 0x18, k, Encoding.UTF8.GetBytes(v));
        }

        ms.WriteByte(0);
        return ms.ToArray();
    }

    private static byte[] BuildKdfVariantDict(
        TestKdfKind kdfKind,
        byte[] salt,
        ulong memBytes,
        ulong iterations,
        uint parallelism,
        ulong aesRounds)
    {
        using var ms = new MemoryStream();
        Span<byte> ver = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(ver, 0x0100);
        ms.Write(ver);

        if (kdfKind == TestKdfKind.AesKdf)
        {
            WriteVariant(ms, 0x42, "$UUID", AesKdfUuid);
            WriteVariant(ms, 0x42, "S", salt);
            WriteVariantUInt64(ms, "R", aesRounds);
        }
        else
        {
            WriteVariant(ms, 0x42, "$UUID", kdfKind == TestKdfKind.Argon2id ? Argon2idUuid : Argon2dUuid);
            WriteVariantUInt32(ms, "V", 0x13);
            WriteVariantUInt32(ms, "P", parallelism);
            WriteVariantUInt64(ms, "M", memBytes);
            WriteVariantUInt64(ms, "I", iterations);
            WriteVariant(ms, 0x42, "S", salt);
        }

        ms.WriteByte(0);
        return ms.ToArray();
    }

    private static void DeriveKeys(
        string? password,
        string? keyFilePath,
        TestKdfKind kdfKind,
        byte[] salt,
        ulong memBytes,
        ulong iterations,
        uint parallelism,
        ulong aesRounds,
        bool skipKdfComputation,
        byte[] masterSeed,
        Span<byte> masterKey,
        Span<byte> hmacKey64)
    {
        using var compHasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (password is not null)
        {
            compHasher.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(password)));
        }

        if (!string.IsNullOrWhiteSpace(keyFilePath))
        {
            Span<byte> kf = stackalloc byte[32];
            Kdbx4KeyFileReader.ReadKeyFileHash(keyFilePath, kf);
            compHasher.AppendData(kf);
        }

        var composite = compHasher.GetHashAndReset();
        var transformed = new byte[32];
        if (skipKdfComputation)
        {
            RandomNumberGenerator.Fill(transformed);
        }
        else if (kdfKind == TestKdfKind.AesKdf)
        {
            var left = composite[..16];
            var right = composite[16..32];
            using var aes = Aes.Create();
            aes.KeySize = 256;
            aes.Mode = CipherMode.ECB;
            aes.Padding = PaddingMode.None;
            aes.Key = salt;
            using var enc = aes.CreateEncryptor();
            for (ulong r = 0; r < aesRounds; r++)
            {
                enc.TransformBlock(left, 0, 16, left, 0);
                enc.TransformBlock(right, 0, 16, right, 0);
            }

            transformed = SHA256.HashData([.. left, .. right]);
        }
        else if (memBytes == 0 || memBytes % 1024 != 0 || memBytes > (ulong)Argon2Kdf.MaxMemoryKiB * 1024UL ||
                 iterations == 0 || parallelism == 0)
        {
            RandomNumberGenerator.Fill(transformed);
        }
        else
        {
            var kind = kdfKind == TestKdfKind.Argon2id ? Argon2Kind.Argon2id : Argon2Kind.Argon2d;
            Argon2Kdf.DeriveKey(kind, composite, salt, (int)(memBytes / 1024), (int)iterations, (int)parallelism, transformed);
        }

        SHA256.HashData([.. masterSeed, .. transformed], masterKey);
        SHA512.HashData([.. masterSeed, .. transformed, 0x01], hmacKey64);
    }

    private static byte[] BuildXml(IReadOnlyList<TestKdbxEntry> entries, KdbxInnerStreamKind innerKind, byte[] innerKey)
    {
        using var cipher = Kdbx4InnerStreamFactory.Create(innerKind, innerKey);
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?><KeePassFile><Root><Group><Name>Root</Name>");
        foreach (var group in entries.GroupBy(e => e.GroupName))
        {
            sb.Append($"<Group><Name>{SecurityElement.Escape(group.Key)}</Name>");
            foreach (var entry in group)
            {
                sb.Append("<Entry>");
                sb.Append($"<UUID>{entry.UuidBase64}</UUID>");
                AppendString(sb, "Title", entry.Title, isProtected: false, cipher);
                AppendString(sb, "UserName", entry.Username, isProtected: false, cipher);
                AppendString(sb, "Password", entry.Password, isProtected: true, cipher);
                if (entry.HistoryPassword is not null)
                {
                    sb.Append("<History><Entry>");
                    AppendString(sb, "Password", entry.HistoryPassword, isProtected: true, cipher);
                    sb.Append("</Entry></History>");
                }

                sb.Append("</Entry>");
            }

            sb.Append("</Group>");
        }

        sb.Append("</Group></Root></KeePassFile>");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static void AppendString(StringBuilder sb, string key, string value, bool isProtected, IKeystreamCipher? cipher)
    {
        if (!isProtected)
        {
            sb.Append($"<String><Key>{key}</Key><Value>{SecurityElement.Escape(value)}</Value></String>");
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(value);
        cipher?.XorKeystream(bytes);
        sb.Append($"<String><Key>{key}</Key><Value Protected=\"True\">{Convert.ToBase64String(bytes)}</Value></String>");
    }

    private static byte[] BuildInnerStream(KdbxInnerStreamKind kind, byte[] innerKey, byte[] xmlBytes)
    {
        using var ms = new MemoryStream();
        Span<byte> idBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(idBuf, (uint)kind);
        WriteTlv(ms, 1, idBuf);
        WriteTlv(ms, 2, innerKey);
        WriteTlv(ms, 0, []);
        ms.Write(xmlBytes);
        return ms.ToArray();
    }

    private static byte[] CompressGZip(byte[] input)
    {
        using var ms = new MemoryStream();
        using (var gzip = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true)) gzip.Write(input);
        return ms.ToArray();
    }

    private static byte[] EncryptPayload(KdbxCipherKind cipher, ReadOnlySpan<byte> key, byte[] iv, byte[] plaintext)
    {
        if (cipher == KdbxCipherKind.ChaCha20)
        {
            var output = new byte[plaintext.Length];
            ChaCha20StreamCipher.Transform(key, iv, plaintext, output);
            return output;
        }

        using var aes = Aes.Create();
        aes.Key = key.ToArray();
        return aes.EncryptCbc(plaintext, iv, PaddingMode.PKCS7);
    }

    private static byte[] ComputeHeaderHmac(byte[] outerHeader, ReadOnlySpan<byte> hmacKey64)
    {
        Span<byte> key = stackalloc byte[64];
        Kdbx4KeyDerivator.ComputeBlockHmacKey(hmacKey64, ulong.MaxValue, key);
        return HMACSHA256.HashData(key, outerHeader);
    }

    private static byte[] BuildHmacBlocks(byte[] encrypted, ReadOnlySpan<byte> hmacKey64)
    {
        using var ms = new MemoryStream();
        WriteHmacBlock(ms, 0, encrypted, hmacKey64);
        WriteHmacBlock(ms, 1, [], hmacKey64);
        return ms.ToArray();
    }

    private static void WriteHmacBlock(MemoryStream ms, ulong index, byte[] data, ReadOnlySpan<byte> hmacKey64)
    {
        Span<byte> blockKey = stackalloc byte[64];
        Kdbx4KeyDerivator.ComputeBlockHmacKey(hmacKey64, index, blockKey);
        var macInput = new byte[12 + data.Length];
        BinaryPrimitives.WriteUInt64LittleEndian(macInput.AsSpan(0, 8), index);
        BinaryPrimitives.WriteInt32LittleEndian(macInput.AsSpan(8, 4), data.Length);
        data.CopyTo(macInput.AsSpan(12));
        ms.Write(HMACSHA256.HashData(blockKey, macInput));
        ms.Write(macInput, 8, 4);
        ms.Write(data);
    }

    private static void WriteTlv(MemoryStream ms, byte id, ReadOnlySpan<byte> data) { ms.WriteByte(id); WriteInt32(ms, data.Length); ms.Write(data); }
    private static void WriteVariant(MemoryStream ms, byte type, string name, ReadOnlySpan<byte> value) { ms.WriteByte(type); var n = Encoding.UTF8.GetBytes(name); WriteInt32(ms, n.Length); ms.Write(n); WriteInt32(ms, value.Length); ms.Write(value); }
    private static void WriteVariantUInt32(MemoryStream ms, string name, uint val) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, val); WriteVariant(ms, 0x04, name, b); }
    private static void WriteVariantUInt64(MemoryStream ms, string name, ulong val) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteUInt64LittleEndian(b, val); WriteVariant(ms, 0x05, name, b); }
    private static void WriteUInt32(MemoryStream ms, uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); ms.Write(b); }
    private static void WriteInt32(MemoryStream ms, int v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32LittleEndian(b, v); ms.Write(b); }
}
