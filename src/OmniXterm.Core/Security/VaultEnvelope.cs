using System.Buffers.Binary;
using System.Security.Cryptography;

namespace OmniXterm.Core.Security;

internal readonly record struct VaultHeader(
    ushort Version,
    ushort Flags,
    int MemoryKiB,
    int Iterations,
    int Parallelism,
    byte[] Salt,
    byte[] Nonce);

internal static class VaultEnvelope
{
    public const int MagicSize = 4;
    public const ushort CurrentVersion = 1;
    public const int SaltSize = 32;
    public const int NonceSize = 12;
    public const int TagSize = 16;
    public const int IntegrityDigestSize = 32;
    public const int KeySize = 32;
    public const int HeaderSize = 64;
    private const int MinimumFileSize = HeaderSize + TagSize + IntegrityDigestSize;

    private static ReadOnlySpan<byte> MagicBytes => "OXV1"u8;

    public static byte[] Encrypt(
        int memoryKiB,
        int iterations,
        int parallelism,
        ReadOnlySpan<byte> salt,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> plaintext,
        ushort flags = 0)
    {
        if (salt.Length != SaltSize)
        {
            throw new ArgumentException($"Salt must be {SaltSize} bytes.", nameof(salt));
        }

        if (key.Length != KeySize)
        {
            throw new ArgumentException($"Key must be {KeySize} bytes.", nameof(key));
        }

        var output = new byte[HeaderSize + plaintext.Length + TagSize + IntegrityDigestSize];
        var headerSpan = output.AsSpan(0, HeaderSize);
        WriteHeader(headerSpan, flags, memoryKiB, iterations, parallelism, salt);

        var nonceSpan = output.AsSpan(52, NonceSize);
        RandomNumberGenerator.Fill(nonceSpan);

        var ciphertextSpan = output.AsSpan(HeaderSize, plaintext.Length);
        var tagSpan = output.AsSpan(HeaderSize + plaintext.Length, TagSize);

        using var aesGcm = new AesGcm(key, TagSize);
        aesGcm.Encrypt(nonceSpan, plaintext, ciphertextSpan, tagSpan, headerSpan);

        var digestSpan = output.AsSpan(output.Length - IntegrityDigestSize, IntegrityDigestSize);
        SHA256.HashData(output.AsSpan(0, output.Length - IntegrityDigestSize), digestSpan);
        return output;
    }

    public static VaultHeader ParseAndVerifyIntegrity(ReadOnlySpan<byte> envelope)
    {
        if (envelope.Length < MinimumFileSize)
        {
            throw new CryptographicException("Vault file is truncated or invalid.");
        }

        Span<byte> computedDigest = stackalloc byte[IntegrityDigestSize];
        SHA256.HashData(envelope[..^IntegrityDigestSize], computedDigest);
        if (!CryptographicOperations.FixedTimeEquals(computedDigest, envelope[^IntegrityDigestSize..]))
        {
            throw new CryptographicException("Vault file integrity check failed.");
        }

        return ParseHeader(envelope);
    }

    public static VaultHeader ParseHeader(ReadOnlySpan<byte> envelope)
    {
        if (envelope.Length < MinimumFileSize)
        {
            throw new CryptographicException("Vault header is truncated or invalid.");
        }

        if (!envelope[..MagicSize].SequenceEqual(MagicBytes))
        {
            throw new CryptographicException("Vault magic header is invalid.");
        }

        var version = BinaryPrimitives.ReadUInt16LittleEndian(envelope.Slice(4, 2));
        if (version != CurrentVersion)
        {
            throw new CryptographicException("Unsupported vault format version.");
        }

        var flags = BinaryPrimitives.ReadUInt16LittleEndian(envelope.Slice(6, 2));
        var memoryKiB = BinaryPrimitives.ReadInt32LittleEndian(envelope.Slice(8, 4));
        var iterations = BinaryPrimitives.ReadInt32LittleEndian(envelope.Slice(12, 4));
        var parallelism = BinaryPrimitives.ReadInt32LittleEndian(envelope.Slice(16, 4));

        if (!Argon2Kdf.AreKdfParametersValid(memoryKiB, iterations, parallelism))
        {
            throw new CryptographicException("Vault KDF parameters are invalid.");
        }

        var salt = envelope.Slice(20, SaltSize).ToArray();
        var nonce = envelope.Slice(52, NonceSize).ToArray();
        return new VaultHeader(version, flags, memoryKiB, iterations, parallelism, salt, nonce);
    }

    public static byte[] DecryptAuthenticatedPayload(ReadOnlySpan<byte> envelope, ReadOnlySpan<byte> key)
    {
        if (key.Length != KeySize)
        {
            throw new ArgumentException($"Key must be {KeySize} bytes.", nameof(key));
        }

        if (envelope.Length < MinimumFileSize)
        {
            throw new CryptographicException("Vault envelope is truncated or invalid.");
        }

        var aad = envelope[..HeaderSize];
        var nonce = envelope.Slice(52, NonceSize);
        var ciphertextLength = envelope.Length - MinimumFileSize;
        var ciphertext = envelope.Slice(HeaderSize, ciphertextLength);
        var tag = envelope.Slice(HeaderSize + ciphertextLength, TagSize);

        var plaintext = new byte[ciphertextLength];
        try
        {
            using var aesGcm = new AesGcm(key, TagSize);
            aesGcm.Decrypt(nonce, ciphertext, tag, plaintext, aad);
            return plaintext;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw;
        }
    }

    private static void WriteHeader(
        Span<byte> header,
        ushort flags,
        int memoryKiB,
        int iterations,
        int parallelism,
        ReadOnlySpan<byte> salt)
    {
        MagicBytes.CopyTo(header[..MagicSize]);
        BinaryPrimitives.WriteUInt16LittleEndian(header.Slice(4, 2), CurrentVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(header.Slice(6, 2), flags);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(8, 4), memoryKiB);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(12, 4), iterations);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(16, 4), parallelism);
        salt.CopyTo(header.Slice(20, SaltSize));
    }
}
