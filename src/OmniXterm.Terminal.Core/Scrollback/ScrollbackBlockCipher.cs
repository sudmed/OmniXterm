using System.Buffers.Binary;
using System.Security.Cryptography;

namespace OmniXterm.Terminal.Core.Scrollback;

public sealed class ScrollbackBlockCipher : IDisposable
{
    public const int KeySize = 32;
    public const int NonceSize = 12;
    public const int TagSize = 16;
    public const int HeaderSize = 24;
    public const int BlockOverheadBytes = HeaderSize + NonceSize + TagSize;

    private const int NoncePrefixSize = 4;
    private const ushort FormatVersion = 1;
    private static ReadOnlySpan<byte> MagicBytes => "OXSB"u8;

    private readonly Lock _syncRoot = new();
    private readonly byte[] _key = new byte[KeySize];
    private readonly byte[] _noncePrefix = new byte[NoncePrefixSize];
    private ulong _nonceCounter;
    private bool _disposed;

    public ScrollbackBlockCipher()
    {
        RandomNumberGenerator.Fill(_key);
        RandomNumberGenerator.Fill(_noncePrefix);
    }

    public bool IsKeyWiped
    {
        get
        {
            lock (_syncRoot)
            {
                return _disposed && AreAllBytesZero(_key);
            }
        }
    }

    public byte[] EncryptBlock(long blockId, int rawLineCount, ReadOnlySpan<byte> plaintext)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(blockId);
        ArgumentOutOfRangeException.ThrowIfNegative(rawLineCount);

        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var output = new byte[BlockOverheadBytes + plaintext.Length];
            Span<byte> header = output.AsSpan(0, HeaderSize);
            WriteHeader(header, blockId, rawLineCount, plaintext.Length);

            Span<byte> nonce = output.AsSpan(HeaderSize, NonceSize);
            WriteNextNonce(nonce);

            Span<byte> ciphertext = output.AsSpan(HeaderSize + NonceSize, plaintext.Length);
            Span<byte> tag = output.AsSpan(HeaderSize + NonceSize + plaintext.Length, TagSize);

            using var aesGcm = new AesGcm(_key, TagSize);
            aesGcm.Encrypt(nonce, plaintext, ciphertext, tag, header);
            return output;
        }
    }

    public byte[] DecryptBlock(long expectedBlockId, int expectedRawLineCount, ReadOnlySpan<byte> encryptedBlock)
    {
        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (encryptedBlock.Length < BlockOverheadBytes)
            {
                throw new CryptographicException("Encrypted scrollback block is truncated.");
            }

            ReadOnlySpan<byte> header = encryptedBlock[..HeaderSize];
            int ciphertextLength = encryptedBlock.Length - BlockOverheadBytes;
            ValidateHeader(header, expectedBlockId, expectedRawLineCount, ciphertextLength);

            ReadOnlySpan<byte> nonce = encryptedBlock.Slice(HeaderSize, NonceSize);
            ReadOnlySpan<byte> ciphertext = encryptedBlock.Slice(HeaderSize + NonceSize, ciphertextLength);
            ReadOnlySpan<byte> tag = encryptedBlock.Slice(HeaderSize + NonceSize + ciphertextLength, TagSize);

            var plaintext = new byte[ciphertextLength];
            try
            {
                using var aesGcm = new AesGcm(_key, TagSize);
                aesGcm.Decrypt(nonce, ciphertext, tag, plaintext, header);
                return plaintext;
            }
            catch
            {
                CryptographicOperations.ZeroMemory(plaintext);
                throw;
            }
        }
    }

    public void Dispose()
    {
        lock (_syncRoot)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CryptographicOperations.ZeroMemory(_key);
            CryptographicOperations.ZeroMemory(_noncePrefix);
            _nonceCounter = 0;
        }
    }

    private void WriteNextNonce(Span<byte> nonce)
    {
        ulong nextCounter = unchecked(++_nonceCounter);
        if (nextCounter == 0)
        {
            throw new CryptographicException("Scrollback AES-GCM nonce counter exhausted.");
        }

        _noncePrefix.CopyTo(nonce[..NoncePrefixSize]);
        BinaryPrimitives.WriteUInt64LittleEndian(nonce[NoncePrefixSize..], nextCounter);
    }

    private static void WriteHeader(Span<byte> header, long blockId, int rawLineCount, int ciphertextLength)
    {
        MagicBytes.CopyTo(header[..4]);
        BinaryPrimitives.WriteUInt16LittleEndian(header.Slice(4, 2), FormatVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(header.Slice(6, 2), 0);
        BinaryPrimitives.WriteInt64LittleEndian(header.Slice(8, 8), blockId);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(16, 4), rawLineCount);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(20, 4), ciphertextLength);
    }

    private static void ValidateHeader(
        ReadOnlySpan<byte> header,
        long expectedBlockId,
        int expectedRawLineCount,
        int expectedCiphertextLength)
    {
        if (!header[..4].SequenceEqual(MagicBytes))
        {
            throw new CryptographicException("Scrollback block magic header is invalid.");
        }

        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(4, 2));
        ushort reserved = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(6, 2));
        long blockId = BinaryPrimitives.ReadInt64LittleEndian(header.Slice(8, 8));
        int rawLineCount = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(16, 4));
        int ciphertextLength = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(20, 4));

        if (version != FormatVersion ||
            reserved != 0 ||
            blockId != expectedBlockId ||
            rawLineCount != expectedRawLineCount ||
            ciphertextLength != expectedCiphertextLength)
        {
            throw new CryptographicException("Scrollback block header authentication metadata mismatch.");
        }
    }

    private static bool AreAllBytesZero(ReadOnlySpan<byte> buffer)
    {
        byte accumulator = 0;
        for (int i = 0; i < buffer.Length; i++)
        {
            accumulator |= buffer[i];
        }

        return accumulator == 0;
    }
}
