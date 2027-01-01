using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace OmniXterm.Core.Security;

internal static class Kdbx4KeyDerivator
{
    private static readonly byte[] Argon2dUuid =
        [0xEF, 0x63, 0x6D, 0xDF, 0x8C, 0x29, 0x44, 0x4B, 0x91, 0xF7, 0xA9, 0xA4, 0x03, 0xE3, 0x0A, 0x0C];

    private static readonly byte[] Argon2idUuid =
        [0x9E, 0x29, 0x8B, 0x19, 0x56, 0xDB, 0x47, 0x73, 0xB2, 0x3D, 0xFC, 0x3E, 0xC6, 0xF0, 0xA1, 0xE6];

    private static readonly byte[] AesKdfUuid =
        [0xC9, 0xD9, 0xF3, 0x9A, 0x62, 0x8A, 0x44, 0x60, 0xBF, 0x74, 0x0D, 0x08, 0xC1, 0x8A, 0x4F, 0xEA];

    public static bool TryDeriveAndVerifyKeys(
        Kdbx4Header header,
        ReadOnlySpan<byte> fileBytes,
        ReadOnlySpan<char> masterPassword,
        string? keyFilePath,
        Span<byte> masterCipherKey,
        Span<byte> hmacKey64,
        Kdbx4Limits limits,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Span<byte> compositeKey = stackalloc byte[32];
        Span<byte> transformedKey = stackalloc byte[32];
        Span<byte> headerHmacKey = stackalloc byte[64];
        Span<byte> computedHeaderHmac = stackalloc byte[32];

        try
        {
            ComputeCompositeKey(masterPassword, keyFilePath, compositeKey);
            DeriveTransformedKey(header.KdfParameters, compositeKey, transformedKey, limits, ct);
            DeriveSessionKeys(header.MasterSeed, transformedKey, masterCipherKey, hmacKey64);

            ComputeBlockHmacKey(hmacKey64, ulong.MaxValue, headerHmacKey);
            HMACSHA256.HashData(headerHmacKey, fileBytes[..header.RawHeaderLength], computedHeaderHmac);

            var expectedHeaderHmac = fileBytes.Slice(header.RawHeaderLength + 32, 32);
            if (CryptographicOperations.FixedTimeEquals(computedHeaderHmac, expectedHeaderHmac))
            {
                return true;
            }

            if (Kdbx4StreamReader.TryVerifyFirstPayloadBlock(fileBytes[header.PayloadOffset..], hmacKey64))
            {
                throw new CryptographicException("KDBX header HMAC-SHA256 verification failed.");
            }

            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(compositeKey);
            CryptographicOperations.ZeroMemory(transformedKey);
            CryptographicOperations.ZeroMemory(headerHmacKey);
            CryptographicOperations.ZeroMemory(computedHeaderHmac);
        }
    }

    public static void ComputeBlockHmacKey(ReadOnlySpan<byte> hmacKey64, ulong blockIndex, Span<byte> destination64)
    {
        Span<byte> indexBytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(indexBytes, blockIndex);
        using var sha512 = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        sha512.AppendData(indexBytes);
        sha512.AppendData(hmacKey64);
        sha512.GetHashAndReset(destination64);
    }

    private static void ComputeCompositeKey(
        ReadOnlySpan<char> masterPassword,
        string? keyFilePath,
        Span<byte> compositeKey)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var hasKeyFile = !string.IsNullOrWhiteSpace(keyFilePath);

        if (!masterPassword.IsEmpty || !hasKeyFile)
        {
            Span<byte> passwordHash = stackalloc byte[32];
            HashPasswordUtf8(masterPassword, passwordHash);
            hasher.AppendData(passwordHash);
            CryptographicOperations.ZeroMemory(passwordHash);
        }

        if (hasKeyFile)
        {
            Span<byte> keyFileHash = stackalloc byte[32];
            Kdbx4KeyFileReader.ReadKeyFileHash(keyFilePath!, keyFileHash);
            hasher.AppendData(keyFileHash);
            CryptographicOperations.ZeroMemory(keyFileHash);
        }

        hasher.GetHashAndReset(compositeKey);
    }

    private static void HashPasswordUtf8(ReadOnlySpan<char> password, Span<byte> destination32)
    {
        var maxBytes = Encoding.UTF8.GetMaxByteCount(password.Length);
        var utf8 = maxBytes <= 512 ? stackalloc byte[512] : new byte[maxBytes];
        try
        {
            var written = Encoding.UTF8.GetBytes(password, utf8);
            SHA256.HashData(utf8[..written], destination32);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(utf8);
        }
    }

    private static void DeriveTransformedKey(
        IReadOnlyDictionary<string, object> kdfParams,
        ReadOnlySpan<byte> compositeKey,
        Span<byte> transformedKey,
        Kdbx4Limits limits,
        CancellationToken ct)
    {
        if (!kdfParams.TryGetValue("$UUID", out var uuidObj) || uuidObj is not byte[] uuid)
        {
            throw new InvalidDataException("Missing KDF UUID in KDBX header.");
        }

        if (uuid.AsSpan().SequenceEqual(Argon2idUuid))
        {
            DeriveArgon2(Argon2Kind.Argon2id, kdfParams, compositeKey, transformedKey, limits, ct);
            return;
        }

        if (uuid.AsSpan().SequenceEqual(Argon2dUuid))
        {
            DeriveArgon2(Argon2Kind.Argon2d, kdfParams, compositeKey, transformedKey, limits, ct);
            return;
        }

        if (uuid.AsSpan().SequenceEqual(AesKdfUuid))
        {
            DeriveAesKdf(kdfParams, compositeKey, transformedKey, limits, ct);
            return;
        }

        throw new NotSupportedException("Unsupported KDBX KDF algorithm.");
    }

    private static void DeriveArgon2(
        Argon2Kind kind,
        IReadOnlyDictionary<string, object> kdfParams,
        ReadOnlySpan<byte> compositeKey,
        Span<byte> transformedKey,
        Kdbx4Limits limits,
        CancellationToken ct)
    {
        var version = GetParam<uint>(kdfParams, "V");
        var parallelism = GetParam<uint>(kdfParams, "P");
        var memoryBytes = GetParam<ulong>(kdfParams, "M");
        var iterations = GetParam<ulong>(kdfParams, "I");
        var salt = GetParam<byte[]>(kdfParams, "S");
        var secret = kdfParams.TryGetValue("K", out var kObj) && kObj is byte[] k ? k : ReadOnlySpan<byte>.Empty;
        var assoc = kdfParams.TryGetValue("A", out var aObj) && aObj is byte[] a ? a : ReadOnlySpan<byte>.Empty;

        ValidateArgon2PreFlight(version, salt.Length, memoryBytes, iterations, parallelism, limits);
        ct.ThrowIfCancellationRequested();

        Argon2Kdf.DeriveKey(
            kind,
            compositeKey,
            salt,
            (int)(memoryBytes / 1024UL),
            (int)iterations,
            (int)parallelism,
            transformedKey,
            secret,
            assoc,
            limits.MaxArgon2MemoryKiB,
            limits.MaxArgon2Iterations,
            limits.MaxArgon2Parallelism,
            limits.MaxArgon2WorkFactorKiB);
    }

    private static void ValidateArgon2PreFlight(
        uint version,
        int saltLength,
        ulong memoryBytes,
        ulong iterations,
        uint parallelism,
        Kdbx4Limits limits)
    {
        if (version != 0x13 || saltLength is < 8 or > 1024)
        {
            throw new InvalidDataException("Invalid KDBX Argon2 version or salt.");
        }

        if (parallelism < 1 || parallelism > (uint)limits.MaxArgon2Parallelism)
        {
            throw new InvalidDataException("KDBX Argon2 parallelism parameter exceeds security bounds.");
        }

        if (iterations < 1 || iterations > (ulong)limits.MaxArgon2Iterations)
        {
            throw new InvalidDataException("KDBX Argon2 iterations parameter exceeds security bounds.");
        }

        if (memoryBytes == 0 || memoryBytes % 1024UL != 0)
        {
            throw new InvalidDataException("KDBX Argon2 memory parameter must be a positive multiple of 1 KiB.");
        }

        var memoryKiB = memoryBytes / 1024UL;
        if (memoryKiB < 8UL || memoryKiB < 8UL * parallelism || memoryKiB > (ulong)limits.MaxArgon2MemoryKiB)
        {
            throw new InvalidDataException("KDBX Argon2 memory parameter exceeds security bounds.");
        }

        var workFactor = (UInt128)memoryKiB * (UInt128)iterations;
        if (workFactor > (UInt128)limits.MaxArgon2WorkFactorKiB)
        {
            throw new InvalidDataException("KDBX Argon2 combined work factor exceeds security bounds.");
        }
    }

    private static void DeriveAesKdf(
        IReadOnlyDictionary<string, object> kdfParams,
        ReadOnlySpan<byte> compositeKey,
        Span<byte> transformedKey,
        Kdbx4Limits limits,
        CancellationToken ct)
    {
        var seed = GetParam<byte[]>(kdfParams, "S");
        var rounds = GetParam<ulong>(kdfParams, "R");
        if (seed.Length != 32 || rounds == 0 || rounds > limits.MaxAesKdfRounds)
        {
            throw new InvalidDataException("KDBX AES-KDF parameters exceed security bounds.");
        }

        Span<byte> work = stackalloc byte[32];
        var left = new byte[16];
        var right = new byte[16];
        try
        {
            compositeKey[..16].CopyTo(left);
            compositeKey.Slice(16, 16).CopyTo(right);

            using var aes = Aes.Create();
            aes.KeySize = 256;
            aes.Key = seed;

            RunAesKdfRounds(aes, left, right, rounds, limits, ct);
            left.CopyTo(work);
            right.CopyTo(work[16..]);
            SHA256.HashData(work, transformedKey);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(work);
            CryptographicOperations.ZeroMemory(left);
            CryptographicOperations.ZeroMemory(right);
        }
    }

    private static void RunAesKdfRounds(
        Aes aes,
        byte[] left,
        byte[] right,
        ulong rounds,
        Kdbx4Limits limits,
        CancellationToken ct)
    {
        var maxDuration = limits.EffectiveMaxAesKdfDuration;
        var checkInterval = limits.AesKdfCheckInterval;
        var stopwatch = Stopwatch.StartNew();

        for (ulong r = 0; r < rounds; r++)
        {
            if (r % checkInterval == 0)
            {
                ct.ThrowIfCancellationRequested();
                if (stopwatch.Elapsed > maxDuration)
                {
                    throw new TimeoutException(
                        $"KDBX AES-KDF exceeded the maximum allowed duration of {maxDuration.TotalSeconds:0.##} seconds.");
                }
            }

            aes.EncryptEcb(left, left, PaddingMode.None);
            aes.EncryptEcb(right, right, PaddingMode.None);
        }

        ct.ThrowIfCancellationRequested();
    }

    private static T GetParam<T>(IReadOnlyDictionary<string, object> dict, string key)
    {
        if (!dict.TryGetValue(key, out var val) || val is not T typed)
        {
            throw new InvalidDataException($"Missing or invalid KDF parameter '{key}'.");
        }

        return typed;
    }

    private static void DeriveSessionKeys(
        ReadOnlySpan<byte> masterSeed,
        ReadOnlySpan<byte> transformedKey,
        Span<byte> masterCipherKey,
        Span<byte> hmacKey64)
    {
        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha256.AppendData(masterSeed);
        sha256.AppendData(transformedKey);
        sha256.GetHashAndReset(masterCipherKey);

        Span<byte> one = [0x01];
        using var sha512 = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        sha512.AppendData(masterSeed);
        sha512.AppendData(transformedKey);
        sha512.AppendData(one);
        sha512.GetHashAndReset(hmacKey64);
    }
}
