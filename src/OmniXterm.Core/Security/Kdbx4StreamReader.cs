using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;

namespace OmniXterm.Core.Security;

internal enum KdbxInnerStreamKind : uint
{
    None = 0,
    Salsa20 = 2,
    ChaCha20 = 3,
}

internal static class Kdbx4StreamReader
{
    private const int MaxBlockBytes = 16 * 1024 * 1024;

    public static ZeroingByteBufferWriter DecryptAndDecompress(
        Kdbx4Header header,
        ReadOnlySpan<byte> payload,
        ReadOnlySpan<byte> masterCipherKey,
        ReadOnlySpan<byte> hmacKey64,
        Kdbx4Limits limits)
    {
        using var ciphertextWriter = new ZeroingByteBufferWriter(Math.Max(1024, payload.Length));
        AuthenticateAndReadHmacBlocks(payload, hmacKey64, ciphertextWriter);

        var decrypted = DecryptStream(header, ciphertextWriter.WrittenSpan, masterCipherKey);
        if (header.Compression == KdbxCompressionKind.None)
        {
            return decrypted;
        }

        try
        {
            return DecompressGZip(decrypted.WrittenSpan, limits.MaxDecompressedPayloadBytes);
        }
        finally
        {
            decrypted.Dispose();
        }
    }

    public static int ParseInnerHeader(
        ReadOnlySpan<byte> decryptedStream,
        out KdbxInnerStreamKind streamKind,
        out byte[] streamKey)
    {
        streamKind = KdbxInnerStreamKind.None;
        streamKey = Array.Empty<byte>();
        var offset = 0;

        try
        {
            while (true)
            {
                var data = ReadInnerHeaderField(decryptedStream, ref offset, out var fieldId);
                if (fieldId == 0)
                {
                    return offset;
                }

                if (fieldId == 1)
                {
                    streamKind = ParseInnerStreamKind(data);
                }
                else if (fieldId == 2)
                {
                    CryptographicOperations.ZeroMemory(streamKey);
                    streamKey = data.ToArray();
                }
            }
        }
        catch
        {
            CryptographicOperations.ZeroMemory(streamKey);
            streamKey = Array.Empty<byte>();
            throw;
        }
    }

    private static ReadOnlySpan<byte> ReadInnerHeaderField(
        ReadOnlySpan<byte> decryptedStream,
        ref int offset,
        out byte fieldId)
    {
        if (5 > decryptedStream.Length - offset)
        {
            throw new InvalidDataException("Truncated KDBX inner header field.");
        }

        fieldId = decryptedStream[offset];
        var length = BinaryPrimitives.ReadInt32LittleEndian(decryptedStream.Slice(offset + 1, 4));
        offset += 5;
        if (length < 0 || length > MaxBlockBytes || length > decryptedStream.Length - offset)
        {
            throw new InvalidDataException("Invalid KDBX inner header field length.");
        }

        var data = decryptedStream.Slice(offset, length);
        offset += length;
        return data;
    }

    private static KdbxInnerStreamKind ParseInnerStreamKind(ReadOnlySpan<byte> data)
    {
        if (data.Length != 4)
        {
            throw new InvalidDataException("Invalid KDBX inner stream ID.");
        }

        var rawKind = BinaryPrimitives.ReadUInt32LittleEndian(data);
        return rawKind switch
        {
            0 => KdbxInnerStreamKind.None,
            2 => KdbxInnerStreamKind.Salsa20,
            3 => KdbxInnerStreamKind.ChaCha20,
            _ => throw new NotSupportedException($"Unsupported KDBX inner stream cipher: {rawKind}."),
        };
    }

    private static void AuthenticateAndReadHmacBlocks(
        ReadOnlySpan<byte> payload,
        ReadOnlySpan<byte> hmacKey64,
        ZeroingByteBufferWriter ciphertextWriter)
    {
        var offset = 0;
        ulong blockIndex = 0;

        while (true)
        {
            if (36 > payload.Length - offset)
            {
                throw new InvalidDataException("Truncated KDBX HMAC block.");
            }

            var expectedHmac = payload.Slice(offset, 32);
            var blockSize = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(offset + 32, 4));
            offset += 36;

            if (blockSize < 0 || blockSize > MaxBlockBytes || blockSize > payload.Length - offset)
            {
                throw new InvalidDataException("Invalid KDBX HMAC block size.");
            }

            var blockData = payload.Slice(offset, blockSize);
            offset += blockSize;

            if (!TryVerifyBlockHmac(hmacKey64, blockIndex, blockSize, blockData, expectedHmac))
            {
                throw new CryptographicException("KDBX payload block HMAC verification failed.");
            }

            if (blockSize == 0)
            {
                break;
            }

            ciphertextWriter.Write(blockData);
            blockIndex++;
        }
    }

    internal static bool TryVerifyFirstPayloadBlock(ReadOnlySpan<byte> payload, ReadOnlySpan<byte> hmacKey64)
    {
        if (payload.Length < 36)
        {
            return false;
        }

        var expectedHmac = payload[..32];
        var blockSize = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(32, 4));
        if (blockSize < 0 || blockSize > MaxBlockBytes || blockSize > payload.Length - 36)
        {
            return false;
        }

        return TryVerifyBlockHmac(hmacKey64, 0, blockSize, payload.Slice(36, blockSize), expectedHmac);
    }

    private static bool TryVerifyBlockHmac(
        ReadOnlySpan<byte> hmacKey64,
        ulong blockIndex,
        int blockSize,
        ReadOnlySpan<byte> blockData,
        ReadOnlySpan<byte> expectedHmac)
    {
        Span<byte> blockHmacKey = stackalloc byte[64];
        Span<byte> actualHmac = stackalloc byte[32];
        var keyArr = new byte[64];
        var macInput = new byte[12 + blockSize];
        try
        {
            Kdbx4KeyDerivator.ComputeBlockHmacKey(hmacKey64, blockIndex, blockHmacKey);
            blockHmacKey.CopyTo(keyArr);
            BinaryPrimitives.WriteUInt64LittleEndian(macInput.AsSpan(0, 8), blockIndex);
            BinaryPrimitives.WriteInt32LittleEndian(macInput.AsSpan(8, 4), blockSize);
            blockData.CopyTo(macInput.AsSpan(12));

            using var hmac = new HMACSHA256(keyArr);
            return hmac.TryComputeHash(macInput, actualHmac, out _) &&
                   CryptographicOperations.FixedTimeEquals(actualHmac, expectedHmac);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(blockHmacKey);
            CryptographicOperations.ZeroMemory(actualHmac);
            CryptographicOperations.ZeroMemory(keyArr);
            CryptographicOperations.ZeroMemory(macInput);
        }
    }

    private static ZeroingByteBufferWriter DecryptStream(
        Kdbx4Header header,
        ReadOnlySpan<byte> ciphertext,
        ReadOnlySpan<byte> masterCipherKey)
    {
        var output = new ZeroingByteBufferWriter(Math.Max(1024, ciphertext.Length));
        try
        {
            if (header.Cipher == KdbxCipherKind.Aes256Cbc)
            {
                using var aes = Aes.Create();
                aes.KeySize = 256;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                var keyArr = masterCipherKey.ToArray();
                try
                {
                    aes.Key = keyArr;
                    var dest = output.GetSpan(ciphertext.Length);
                    var written = aes.DecryptCbc(ciphertext, header.EncryptionIv, dest, PaddingMode.PKCS7);
                    output.Advance(written);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(keyArr);
                }
            }
            else
            {
                var dest = output.GetSpan(ciphertext.Length);
                ChaCha20StreamCipher.Transform(masterCipherKey, header.EncryptionIv, ciphertext, dest, initialCounter: 0);
                output.Advance(ciphertext.Length);
            }

            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }

    private static ZeroingByteBufferWriter DecompressGZip(ReadOnlySpan<byte> compressed, int maxDecompressedBytes)
    {
        var compressedCopy = compressed.ToArray();
        var initialCapacity = (int)Math.Min(maxDecompressedBytes, Math.Max(2048L, (long)compressed.Length * 2));
        var output = new ZeroingByteBufferWriter(initialCapacity);
        var chunk = new byte[8192];
        try
        {
            using var ms = new MemoryStream(compressedCopy, writable: false);
            using var gzip = new GZipStream(ms, CompressionMode.Decompress);
            var total = 0;
            while (true)
            {
                var remainingAllowance = (long)maxDecompressedBytes - total + 1;
                var toRead = (int)Math.Min(chunk.Length, remainingAllowance);
                var read = gzip.Read(chunk, 0, toRead);
                if (read <= 0)
                {
                    break;
                }

                total += read;
                if (total > maxDecompressedBytes)
                {
                    throw new InvalidDataException(
                        $"KDBX decompressed payload exceeds the maximum allowed size of {maxDecompressedBytes} bytes.");
                }

                output.Write(chunk.AsSpan(0, read));
            }

            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(compressedCopy);
            CryptographicOperations.ZeroMemory(chunk);
        }
    }
}
