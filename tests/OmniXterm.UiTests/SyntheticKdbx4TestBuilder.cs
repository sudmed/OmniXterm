using System.Buffers.Binary;
using System.IO.Compression;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace OmniXterm.UiTests;

internal sealed record SyntheticKdbxEntry(
    Guid Id,
    string Title,
    string Username,
    string Password);

internal static class SyntheticKdbx4TestBuilder
{
    private static readonly byte[] Aes256CbcCipherUuid =
    [
        0x31, 0xC1, 0xF2, 0xE6, 0xBF, 0x71, 0x43, 0x50,
        0xBE, 0x58, 0x05, 0x21, 0x6A, 0xFC, 0x5A, 0xFF,
    ];

    private static readonly byte[] AesKdfUuid =
    [
        0xC9, 0xD9, 0xF3, 0x9A, 0x62, 0x8A, 0x44, 0x60,
        0xBF, 0x74, 0x0D, 0x08, 0xC1, 0x8A, 0x4F, 0xEA,
    ];

    public static void WriteDatabase(
        string outputPath,
        string masterPassword,
        IReadOnlyList<SyntheticKdbxEntry> entries,
        ulong kdfRounds = 1_000)
    {
        byte[] masterSeed = RandomNumberGenerator.GetBytes(32);
        byte[] encryptionIv = RandomNumberGenerator.GetBytes(16);
        byte[] kdfSeed = RandomNumberGenerator.GetBytes(32);
        byte[] innerStreamKey = RandomNumberGenerator.GetBytes(32);

        byte[] headerBytes = BuildOuterHeader(masterSeed, encryptionIv, kdfSeed, kdfRounds);
        (byte[] masterKey, byte[] hmacKeyBase) = DeriveKeys(masterPassword, masterSeed, kdfSeed, kdfRounds);

        byte[] headerSha256 = SHA256.HashData(headerBytes);
        byte[] headerHmacKey = ComputeBlockKey(ulong.MaxValue, hmacKeyBase);
        byte[] headerHmac = HMACSHA256.HashData(headerHmacKey, headerBytes);

        byte[] plainPayload = BuildInnerPayload(innerStreamKey, entries);
        byte[] compressedPayload = GZipCompress(plainPayload);
        byte[] encryptedPayload = EncryptAes256Cbc(compressedPayload, masterKey, encryptionIv);

        using var output = new MemoryStream();
        output.Write(headerBytes);
        output.Write(headerSha256);
        output.Write(headerHmac);
        WriteHmacBlock(output, blockIndex: 0, encryptedPayload, hmacKeyBase);
        WriteHmacBlock(output, blockIndex: 1, Array.Empty<byte>(), hmacKeyBase);

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        File.WriteAllBytes(outputPath, output.ToArray());
    }

    private static byte[] BuildOuterHeader(byte[] masterSeed, byte[] encryptionIv, byte[] kdfSeed, ulong kdfRounds)
    {
        using var ms = new MemoryStream();
        WriteUInt32(ms, 0x9AA2D903);
        WriteUInt32(ms, 0xB54BFB67);
        WriteUInt16(ms, 0);
        WriteUInt16(ms, 4);

        WriteHeaderField(ms, 2, Aes256CbcCipherUuid);
        WriteHeaderField(ms, 3, BitConverter.GetBytes(1)); // GZip
        WriteHeaderField(ms, 4, masterSeed);
        WriteHeaderField(ms, 7, encryptionIv);
        WriteHeaderField(ms, 11, BuildKdfVariantDictionary(kdfSeed, kdfRounds));
        WriteHeaderField(ms, 0, [0x0D, 0x0A, 0x0D, 0x0A]);
        return ms.ToArray();
    }

    private static byte[] BuildKdfVariantDictionary(byte[] kdfSeed, ulong kdfRounds)
    {
        using var ms = new MemoryStream();
        WriteUInt16(ms, 0x0100);
        WriteVariantEntry(ms, 0x42, "$UUID", AesKdfUuid);
        WriteVariantEntry(ms, 0x42, "S", kdfSeed);
        byte[] roundsBytes = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(roundsBytes, kdfRounds);
        WriteVariantEntry(ms, 0x05, "R", roundsBytes);
        ms.WriteByte(0x00);
        return ms.ToArray();
    }

    private static byte[] BuildInnerPayload(byte[] innerStreamKey, IReadOnlyList<SyntheticKdbxEntry> entries)
    {
        using var ms = new MemoryStream();
        WriteHeaderField(ms, 1, BitConverter.GetBytes(3)); // ChaCha20
        WriteHeaderField(ms, 2, innerStreamKey);
        WriteHeaderField(ms, 0, Array.Empty<byte>());

        var xml = new StringBuilder();
        xml.Append("<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>");
        xml.Append("<KeePassFile><Root><Group><Name>Root</Name>");
        foreach (SyntheticKdbxEntry entry in entries)
        {
            string uuidB64 = Convert.ToBase64String(entry.Id.ToByteArray());
            xml.Append("<Entry>");
            xml.Append("<UUID>").Append(uuidB64).Append("</UUID>");
            xml.Append("<String><Key>Title</Key><Value>").Append(SecurityElement.Escape(entry.Title)).Append("</Value></String>");
            xml.Append("<String><Key>UserName</Key><Value>").Append(SecurityElement.Escape(entry.Username)).Append("</Value></String>");
            xml.Append("<String><Key>Password</Key><Value>").Append(SecurityElement.Escape(entry.Password)).Append("</Value></String>");
            xml.Append("</Entry>");
        }

        xml.Append("</Group></Root></KeePassFile>");
        byte[] xmlBytes = Encoding.UTF8.GetBytes(xml.ToString());
        ms.Write(xmlBytes);
        return ms.ToArray();
    }

    private static (byte[] MasterKey, byte[] HmacKeyBase) DeriveKeys(
        string password,
        byte[] masterSeed,
        byte[] kdfSeed,
        ulong rounds)
    {
        byte[] pwHash = SHA256.HashData(Encoding.UTF8.GetBytes(password));
        byte[] compositeKey = SHA256.HashData(pwHash);
        byte[] transformed = TransformAesKdf(compositeKey, kdfSeed, rounds);

        byte[] masterInput = new byte[masterSeed.Length + transformed.Length];
        masterSeed.CopyTo(masterInput, 0);
        transformed.CopyTo(masterInput, masterSeed.Length);
        byte[] masterKey = SHA256.HashData(masterInput);

        byte[] hmacInput = new byte[masterInput.Length + 1];
        masterInput.CopyTo(hmacInput, 0);
        hmacInput[^1] = 0x01;
        byte[] hmacKeyBase = SHA512.HashData(hmacInput);
        return (masterKey, hmacKeyBase);
    }

    private static byte[] TransformAesKdf(byte[] compositeKey, byte[] seed, ulong rounds)
    {
        byte[] buffer = (byte[])compositeKey.Clone();
        using var aes = Aes.Create();
        aes.Key = seed;
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        using ICryptoTransform encryptor = aes.CreateEncryptor();
        for (ulong i = 0; i < rounds; i++)
        {
            encryptor.TransformBlock(buffer, 0, 16, buffer, 0);
            encryptor.TransformBlock(buffer, 16, 16, buffer, 16);
        }

        return SHA256.HashData(buffer);
    }

    private static byte[] GZipCompress(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
        {
            gz.Write(data);
        }

        return ms.ToArray();
    }

    private static byte[] EncryptAes256Cbc(byte[] plaintext, byte[] key, byte[] iv)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        using ICryptoTransform encryptor = aes.CreateEncryptor();
        return encryptor.TransformFinalBlock(plaintext, 0, plaintext.Length);
    }

    private static byte[] ComputeBlockKey(ulong blockIndex, byte[] hmacKeyBase)
    {
        byte[] input = new byte[8 + hmacKeyBase.Length];
        BinaryPrimitives.WriteUInt64LittleEndian(input, blockIndex);
        hmacKeyBase.CopyTo(input, 8);
        return SHA512.HashData(input);
    }

    private static void WriteHmacBlock(Stream output, ulong blockIndex, byte[] data, byte[] hmacKeyBase)
    {
        byte[] blockKey = ComputeBlockKey(blockIndex, hmacKeyBase);
        byte[] hmacInput = new byte[12 + data.Length];
        BinaryPrimitives.WriteUInt64LittleEndian(hmacInput, blockIndex);
        BinaryPrimitives.WriteInt32LittleEndian(hmacInput.AsSpan(8, 4), data.Length);
        data.CopyTo(hmacInput, 12);

        byte[] hmac = HMACSHA256.HashData(blockKey, hmacInput);
        output.Write(hmac);
        WriteInt32(output, data.Length);
        output.Write(data);
    }

    private static void WriteHeaderField(Stream ms, byte id, byte[] data)
    {
        ms.WriteByte(id);
        WriteInt32(ms, data.Length);
        ms.Write(data);
    }

    private static void WriteVariantEntry(Stream ms, byte valueType, string key, byte[] value)
    {
        byte[] keyBytes = Encoding.UTF8.GetBytes(key);
        ms.WriteByte(valueType);
        WriteInt32(ms, keyBytes.Length);
        ms.Write(keyBytes);
        WriteInt32(ms, value.Length);
        ms.Write(value);
    }

    private static void WriteUInt16(Stream ms, ushort value)
    {
        Span<byte> buf = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(buf, value);
        ms.Write(buf);
    }

    private static void WriteInt32(Stream ms, int value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(buf, value);
        ms.Write(buf);
    }

    private static void WriteUInt32(Stream ms, uint value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buf, value);
        ms.Write(buf);
    }
}
